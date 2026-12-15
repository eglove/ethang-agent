import * as Bytes from "../Bytes.js";
import * as Cause from "../Cause.js";
import * as Context from "../Context.js";
import * as Deferred from "../Deferred.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import * as Fiber from "../Fiber.js";
import { constant, constTrue, constVoid, identity } from "../Function.js";
import * as Headers from "../http/Headers.js";
import * as HttpRouter from "../http/HttpRouter.js";
import * as HttpServerRequest from "../http/HttpServerRequest.js";
import * as HttpServerResponse from "../http/HttpServerResponse.js";
import { reportCauseUnsafe } from "../internal/effect.js";
import * as Latch from "../Latch.js";
import * as Layer from "../Layer.js";
import * as Option from "../Option.js";
import * as Predicate from "../Predicate.js";
import * as Pull from "../Pull.js";
import * as Queue from "../Queue.js";
import * as Runtime from "../Runtime.js";
import * as Schedule from "../Schedule.js";
import * as Schema from "../Schema.js";
import * as SchemaIssue from "../SchemaIssue.js";
import * as Scope from "../Scope.js";
import * as Semaphore from "../Semaphore.js";
import * as Socket from "../socket/Socket.js";
import * as SocketServer from "../socket/SocketServer.js";
import { Stdio } from "../Stdio.js";
import * as Stream from "../Stream.js";
import * as Tracer from "../Tracer.js";
import * as Transferable from "../workers/Transferable.js";
import * as WorkerRunner from "../workers/WorkerRunner.js";
import * as RpcTracing from "./internal/tracing.js";
import * as Rpc from "./Rpc.js";
import { constEof, constPong, RequestId, ResponseDefectEncoded } from "./RpcMessage.js";
import * as RpcSchema from "./RpcSchema.js";
import * as RpcSerialization from "./RpcSerialization.js";
import { withRun } from "./Utils.js";
/**
 * Creates an RPC server for an already-decoded message channel, running
 * handlers for a group and sending decoded server responses through
 * `onFromServer`.
 *
 * **Details**
 *
 * If writing a stream `Chunk` fails with anything other than an interruption,
 * the request fails with that cause. `onFromServer` is assumed to have already
 * answered the client and reported it, so nothing else is sent or reported.
 *
 * A request with `isNotification` set runs like any other, but no `Exit`,
 * `Chunk` or `Defect` is sent for it. Its failures are still reported.
 *
 * A request with `discard` set is acknowledged with a successful `Exit` once
 * its handler starts, after the concurrency permit is taken and the
 * middleware has run. Nothing else is sent for it after that, and its
 * failures are only reported. A failure before the acknowledgement is sent as
 * a failed `Exit` for that request.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const makeNoSerialization = /*#__PURE__*/Effect.fnUntraced(function* (group, options) {
  const enableTracing = options.disableTracing !== true;
  const enableSpanPropagation = options.disableSpanPropagation !== true;
  const supportsAck = options.disableClientAcks !== true;
  const spanPrefix = options.spanPrefix;
  const groupTracing = Context.get(group.annotations, RpcTracing.GroupTracing);
  const concurrency = options.concurrency ?? "unbounded";
  const disableFatalDefects = options.disableFatalDefects ?? false;
  const services = yield* Effect.context();
  const scope = Context.get(services, Scope.Scope);
  const trackFiber = Fiber.runIn(Scope.forkUnsafe(scope, "parallel"));
  const concurrencySemaphore = concurrency === "unbounded" ? undefined : yield* Semaphore.make(concurrency);
  const clients = new Map();
  let isShutdown = false;
  const shutdownLatch = Latch.makeUnsafe(false);
  yield* Scope.addFinalizer(scope, Effect.withFiber(parent => {
    isShutdown = true;
    for (const client of clients.values()) {
      client.ended = true;
      if (client.fibers.size === 0) {
        trackFiber(Effect.runForkWith(services)(endClient(client)));
        continue;
      }
      for (const fiber of client.fibers.values()) {
        fiber.interruptUnsafe(parent.id);
      }
    }
    if (clients.size === 0) {
      return Effect.void;
    }
    return shutdownLatch.await;
  }));
  const disconnect = clientId => Effect.withFiber(parent => {
    const client = clients.get(clientId);
    if (!client) return Effect.void;
    for (const fiber of client.fibers.values()) {
      fiber.interruptUnsafe(parent.id);
    }
    clients.delete(clientId);
    return Effect.void;
  });
  const write = (clientId, message, opts) => Effect.catchDefect(Effect.withFiber(requestFiber => {
    if (isShutdown) return Effect.interrupt;
    let client = clients.get(clientId);
    if (!client) {
      client = {
        id: clientId,
        latches: undefined,
        fibers: new Map(),
        ended: false,
        serverClient: new Rpc.ServerClient(clientId)
      };
      clients.set(clientId, client);
    } else if (client.ended && (message._tag !== "Interrupt" && message._tag !== "Ack" || !client.fibers.has(message.requestId))) {
      return Effect.interrupt;
    }
    switch (message._tag) {
      case "Request":
        {
          return handleRequest(requestFiber, client, message, opts);
        }
      case "Ack":
        {
          const latch = client.latches?.get(message.requestId);
          return latch ? Effect.asVoid(latch.open) : Effect.void;
        }
      case "Interrupt":
        {
          const fiber = client.fibers.get(message.requestId);
          if (fiber) {
            fiber.interruptUnsafe(requestFiber.id, RpcSchema.ClientAbort.annotation);
            return Effect.void;
          }
          return options.onFromServer({
            _tag: "Exit",
            clientId,
            requestId: message.requestId,
            exit: Exit.interrupt()
          });
        }
      case "Eof":
        {
          client.ended = true;
          if (client.fibers.size > 0) return Effect.void;
          return endClient(client);
        }
      default:
        {
          return sendDefect(client, `Unknown request tag: ${message._tag}`);
        }
    }
  }), defect => sendDefect(clients.get(clientId), defect));
  const endClient = client => {
    clients.delete(client.id);
    const write = options.onFromServer({
      _tag: "ClientEnd",
      clientId: client.id
    });
    if (isShutdown && clients.size === 0) {
      return Effect.andThen(write, shutdownLatch.open);
    }
    return write;
  };
  const handleRequest = (requestFiber, client, request, opts) => {
    if (client.fibers.has(request.id)) {
      return Effect.interrupt;
    }
    const isNotification = request.isNotification === true;
    const isDiscard = !isNotification && request.discard === true;
    let acknowledged = false;
    // a notification, or a discarded call once it has been acknowledged, gets
    // no reply of any kind
    const respond = exit => isNotification || acknowledged ? Effect.void : options.onFromServer({
      _tag: "Exit",
      clientId: client.id,
      requestId: request.id,
      exit
    });
    const rpc = group.requests.get(request.tag);
    const entry = Context.getOrUndefinedUnsafe(services, rpc?.key);
    if (!rpc || !entry) {
      const write = Effect.catchDefect(respond(Exit.die(`Unknown request tag: ${request.tag}`)), defect => sendDefect(client, defect));
      if (!client.ended || client.fibers.size > 0) return write;
      return Effect.ensuring(write, endClient(client));
    }
    const isStream = RpcSchema.isStreamSchema(rpc.successSchema);
    const metadata = {
      rpc,
      client: client.serverClient,
      requestId: request.id,
      remoteParentSpan: enableSpanPropagation && request.traceId && request.spanId ? Tracer.externalSpan({
        traceId: request.traceId,
        spanId: request.spanId,
        sampled: request.sampled
      }) : undefined,
      headers: request.headers,
      payload: request.payload
    };
    let handlerResult;
    // a handler that throws while being constructed never starts, so it is
    // neither streamed nor acknowledged
    let constructionFailed = false;
    try {
      handlerResult = entry.handler(request.payload, metadata);
    } catch (defect) {
      handlerResult = Effect.die(defect);
      constructionFailed = true;
    }
    // a const, so that the narrowing below can be aliased
    const result = handlerResult;
    // if the handler requested forking, then we skip the concurrency control
    const isWrapper = Rpc.isWrapper(result);
    const isFork = isWrapper && result.fork;
    const isUninterruptible = isWrapper && result.uninterruptible;
    // unwrap the fork data type
    const streamOrEffect = isWrapper ? result.value : result;
    // set when a chunk could not be written; the writer has already responded
    let writeFailure;
    let handler = isStream && !constructionFailed ? streamEffect(client, request, streamOrEffect, cause => {
      writeFailure = cause;
    }) : streamOrEffect;
    if (isDiscard && !constructionFailed) {
      // the acknowledgement runs inside the middleware, so it is only sent
      // once the permit is held and the middleware has started the handler
      handler = Effect.andThen(Effect.suspend(() => {
        const ack = respond(Exit.void);
        acknowledged = true;
        return ack;
      }), handler);
    }
    const withMiddleware = rpc.middlewares.size === 0 ? handler : isStream
    // middleware may rewrite or swallow a chunk write failure, so restore it
    ? Effect.flatMap(Effect.exit(applyMiddleware(services, handler, metadata)), exit => writeFailure ? Effect.failCause(writeFailure) : exit) : applyMiddleware(services, handler, metadata);
    let responded = false;
    const scope = Scope.makeUnsafe();
    let deferred = undefined;
    let effect = Effect.onExit(withMiddleware, exit => {
      responded = true;
      let write;
      if (exit._tag === "Success") {
        if (Deferred.isDeferred(exit.value)) {
          deferred = exit.value;
          write = Effect.void;
        } else {
          write = respond(exit);
        }
      } else if (writeFailure) {
        // onFromServer has already answered the client and reported the failure
        return Scope.closeUnsafe(scope, exit) ?? Effect.void;
      } else if (!disableFatalDefects &&
      // a notification or a discarded call only ever fails itself
      !isNotification && !isDiscard && Cause.hasDies(exit.cause) && !Cause.hasInterrupts(exit.cause)) {
        write = sendDefect(client, Cause.squash(exit.cause));
      } else {
        write = respond(exit);
      }
      const close = Scope.closeUnsafe(scope, exit);
      if (exit._tag === "Failure") {
        reportCauseUnsafe(Fiber.getCurrent(), exit.cause);
      }
      return close ? Effect.ensuring(write, close) : write;
    });
    if (opts?.onRequest) {
      effect = opts.onRequest(effect, request);
    }
    const tracing = Context.get(rpc.annotations, Rpc.TracingEnabled);
    if (enableTracing && (tracing === "both" || tracing === "server")) {
      const method = RpcTracing.methodName(groupTracing, request.tag);
      const parentSpan = Context.getOrUndefined(requestFiber.context, Tracer.ParentSpan);
      effect = Effect.withSpan(effect, RpcTracing.spanName(spanPrefix, method), {
        captureStackTrace: false,
        kind: "server",
        attributes: RpcTracing.spanAttributes(groupTracing, method, options.spanAttributes),
        parent: metadata.remoteParentSpan,
        links: enableSpanPropagation && parentSpan ? [{
          span: parentSpan,
          attributes: {}
        }] : undefined
      });
    }
    if (!isFork && concurrencySemaphore) {
      effect = concurrencySemaphore.withPermit(effect);
    }
    const runFork = Effect.runForkWith(Context.add(handlerContext(entry, requestFiber.context), Scope.Scope, scope));
    const fiber = trackFiber(runFork(
    // Register before the handler runs to catch synchronous cancellation.
    Effect.withFiber(fiber => {
      client.fibers.set(request.id, fiber);
      return effect;
    }), isUninterruptible ? {
      uninterruptible: true
    } : undefined));
    fiber.addObserver(function onExit(exit) {
      if (deferred) {
        const fiber = trackFiber(runFork(Effect.onExit(Deferred.await(deferred), exit => {
          // a failure with no reply to carry it is only reported
          if (exit._tag === "Failure" && (isNotification || acknowledged)) {
            reportCauseUnsafe(Fiber.getCurrent(), exit.cause);
          }
          return respond(exit);
        })));
        client.fibers.set(request.id, fiber);
        deferred = undefined;
        fiber.addObserver(onExit);
        return;
      }
      if (!responded && !isNotification && !acknowledged && exit._tag === "Failure") {
        trackFiber(runFork(respond(Exit.interrupt())));
      }
      client.fibers.delete(request.id);
      client.latches?.delete(request.id);
      if (client.ended && client.fibers.size === 0) {
        trackFiber(runFork(endClient(client)));
      }
    });
    return Effect.void;
  };
  const streamEffect = (client, request, stream, onWriteFailure) => {
    // the chunks of a notification or a discarded call have no reader, so they
    // are neither sent nor acknowledged
    const silent = request.isNotification === true || request.discard === true;
    const writeChunk = values => silent ? Effect.void : Effect.onError(options.onFromServer({
      _tag: "Chunk",
      clientId: client.id,
      requestId: request.id,
      values
    }), cause => {
      if (!Cause.hasInterruptsOnly(cause)) onWriteFailure(cause);
      return Effect.void;
    });
    let latch;
    if (supportsAck && !silent) {
      client.latches ??= new Map();
      latch = client.latches.get(request.id);
      if (!latch) {
        latch = Latch.makeUnsafe(false);
        client.latches.set(request.id, latch);
      }
    }
    if (Effect.isEffect(stream)) {
      return stream.pipe(Effect.flatMap(queue => Effect.whileLoop({
        while: constTrue,
        body: constant(Effect.flatMap(Queue.takeAll(queue), values => {
          const write = writeChunk(values);
          if (!latch) return write;
          latch.closeUnsafe();
          return Effect.flatMap(write, () => latch.await);
        })),
        step: constVoid
      })), Pull.catchDone(() => Effect.void), Effect.scoped);
    }
    return Stream.runForEachArray(stream, values => {
      const write = writeChunk(values);
      if (!latch) return write;
      latch.closeUnsafe();
      return Effect.andThen(write, latch.await);
    });
  };
  const sendDefect = (client, defect) => Effect.suspend(() => {
    const shouldEnd = client.ended && client.fibers.size === 0;
    const write = options.onFromServer({
      _tag: "Defect",
      clientId: client.id,
      defect
    });
    if (!shouldEnd) return write;
    return Effect.andThen(write, endClient(client));
  });
  return identity({
    write,
    disconnect
  });
});
// Built-in JSON codecs depend only on the RPC schemas and can be shared.
// Other factories may capture state at construction, so keep them per server.
const isSharedCodecFor = codecFor => codecFor === RpcSerialization.json.codecFor;
const sharedRpcCodecs = /*#__PURE__*/new WeakMap();
const rpcCodecs = (codecFor, rpc) => {
  const shared = isSharedCodecFor(codecFor);
  let codecs = shared ? sharedRpcCodecs.get(rpc) : undefined;
  if (codecs === undefined) {
    const streamSchemas = RpcSchema.getStreamSchemas(rpc.successSchema);
    const parseOptions = Context.get(rpc.annotations, Rpc.ParseOptions);
    codecs = {
      decode: Schema.decodeUnknownEffect(codecFor(rpc.payloadSchema), parseOptions),
      encodeChunk: Schema.encodeUnknownEffect(codecFor(Schema.NonEmptyArray(Option.isSome(streamSchemas) ? streamSchemas.value.success : Schema.Any)), parseOptions),
      encodeExit: Schema.encodeUnknownEffect(codecFor(Rpc.exitSchema(rpc)), parseOptions)
    };
    if (shared) sharedRpcCodecs.set(rpc, codecs);
  }
  return codecs;
};
let sharedDefectCodecs;
const makeDefectCodecs = codecFor => ({
  encodeDefectUnsafe: Schema.encodeSync(codecFor(Schema.Defect())),
  // Unknown tags have no RPC schema, so use a defect-only exit schema.
  encodeUnknownRequestExit: Schema.encodeUnknownEffect(codecFor(Schema.Exit(Schema.Never, Schema.Never, Schema.Defect())))
});
const defectCodecs = codecFor => isSharedCodecFor(codecFor) ? sharedDefectCodecs ??= makeDefectCodecs(codecFor) : makeDefectCodecs(codecFor);
// Merging the handler entry services with the request fiber services costs
// O(services), so the merged context is cached per (entry, fiber context)
// pair. Request fibers on persistent connections keep one context across
// requests, leaving a single O(1) overlay per request for the request scope.
const handlerContextCache = /*#__PURE__*/new WeakMap();
const handlerContext = (entry, fiberContext) => {
  let cache = handlerContextCache.get(entry);
  if (cache === undefined) {
    cache = new WeakMap();
    handlerContextCache.set(entry, cache);
  }
  let merged = cache.get(fiberContext);
  if (merged === undefined) {
    merged = Context.merge(entry.context, fiberContext);
    cache.set(fiberContext, merged);
  }
  return merged;
};
const applyMiddleware = (context, handler, options) => {
  for (const service of options.rpc.middlewares) {
    try {
      const middleware = Context.getUnsafe(context, service);
      handler = middleware(handler, options);
    } catch (defect) {
      handler = Effect.die(defect);
    }
  }
  return handler;
};
/**
 * Runs an RPC server for a group using the current server `Protocol`, decoding
 * requests, invoking handlers, encoding responses, and managing in-flight
 * request lifetime.
 *
 * **Details**
 *
 * The server consumes `Protocol.disconnects` to interrupt a disconnected
 * client's requests, so use the `onDisconnect` option to observe disconnects
 * instead of taking from that queue.
 *
 * `onRequest` wraps the effect that runs one decoded request: its middleware
 * and handler and, when the handler returns its result directly, the response
 * write. The wrapped effect is interrupted when the request is cancelled, its
 * client disconnects or the server stops. It runs inside the request's tracing
 * span unless tracing is disabled.
 *
 * `onDisconnect` is called for each disconnect reported by the `Protocol`,
 * after the server has requested interruption of that client's in-flight
 * requests. It does not wait for those requests to finish. It is not called
 * when a client ends its input normally, or for clients still connected when
 * the server stops.
 *
 * Each callback runs in its own fiber, so a slow callback does not delay
 * cleanup for other clients, and callbacks may run concurrently. Pending
 * callbacks are interrupted when the server stops. Failures are ignored and
 * logged at `References.UnhandledLogLevel`.
 *
 * `onInvalidRequest` observes unknown tags and invalid payloads, headers or ids
 * that never reach `onRequest` or middleware. It runs on the delivering
 * fiber before the rejection is sent or the notification is logged and dropped.
 * A slow callback delays subsequent messages on that fiber. Callback failures
 * and defects are ignored and logged at `References.UnhandledLogLevel`;
 * rejection responses and notification handling are unchanged.
 *
 * **Gotchas**
 *
 * When a handler succeeds with a `Deferred`, the effect wrapped by
 * `onRequest` ends at that point. The reply is sent once the `Deferred`
 * completes, outside the wrapped effect.
 *
 * @stability unstable
 * @category running
 * @since 4.0.0
 */
export const make = /*#__PURE__*/Effect.fnUntraced(function* (group, options) {
  const {
    codecFor,
    disconnects,
    end,
    run,
    send,
    supportsAck,
    supportsSpanPropagation,
    supportsTransferables
  } = yield* Protocol;
  const {
    encodeDefectUnsafe,
    encodeUnknownRequestExit
  } = defectCodecs(codecFor);
  const services = yield* Effect.context();
  const scope = yield* Scope.make();
  const writeOptions = options?.onRequest ? {
    onRequest: options.onRequest
  } : undefined;
  const server = yield* makeNoSerialization(group, {
    ...options,
    disableClientAcks: !supportsAck,
    disableSpanPropagation: !supportsSpanPropagation,
    onFromServer(response) {
      const client = clients.get(response.clientId);
      if (!client) return Effect.void;
      switch (response._tag) {
        case "Chunk":
          {
            const schemas = client.schemas.get(response.requestId);
            if (!schemas) return Effect.void;
            return handleEncode(client, response.requestId, schemas, schemas.encodeChunk(response.values), "Chunk");
          }
        case "Exit":
          {
            const schemas = client.schemas.get(response.requestId);
            if (!schemas) return Effect.void;
            client.schemas.delete(response.requestId);
            return handleEncode(client, response.requestId, schemas, schemas.encodeExit(response.exit), "Exit");
          }
        case "Defect":
          {
            return sendDefect(client, response.defect);
          }
        case "ClientEnd":
          {
            clients.delete(response.clientId);
            return end(response.clientId);
          }
      }
    }
  }).pipe(Scope.provide(scope));
  // handle disconnects
  const onDisconnect = options?.onDisconnect;
  const handleDisconnect = onDisconnect ? clientId => Effect.andThen(server.disconnect(clientId), Effect.ignoreCause(Effect.suspend(() => onDisconnect(clientId)), {
    log: "Unhandled",
    message: "RpcServer onDisconnect hook failed"
  }).pipe(Effect.forkIn(scope))) : server.disconnect;
  yield* Effect.forkChild(Effect.whileLoop({
    while: constTrue,
    body: constant(Effect.flatMap(Queue.take(disconnects), clientId => {
      clients.delete(clientId);
      return handleDisconnect(clientId);
    })),
    step: constVoid
  }));
  const schemasCache = new WeakMap();
  const getSchemas = rpc => {
    let schemas = schemasCache.get(rpc);
    if (!schemas) {
      const entry = Context.getOrUndefinedUnsafe(services, rpc.key);
      schemas = {
        tag: rpc._tag,
        ...rpcCodecs(codecFor, rpc),
        context: entry.context
      };
      schemasCache.set(rpc, schemas);
    }
    return schemas;
  };
  // The only successful Exit sent for a discarded call is its acknowledgement,
  // which carries no value, so its Exits are encoded with a void success.
  const discardSchemasCache = new WeakMap();
  const getDiscardSchemas = (rpc, schemas) => {
    let discardSchemas = discardSchemasCache.get(rpc);
    if (!discardSchemas) {
      const exitSchema = Rpc.exitSchema(rpc);
      discardSchemas = {
        ...schemas,
        encodeExit: Schema.encodeUnknownEffect(codecFor(Schema.Exit(Schema.Void, exitSchema.error, exitSchema.defect)), Context.get(rpc.annotations, Rpc.ParseOptions))
      };
      discardSchemasCache.set(rpc, discardSchemas);
    }
    return discardSchemas;
  };
  const clients = new Map();
  const responseEnvelope = (requestId, tag, value) => tag === "Chunk" ? {
    _tag: "Chunk",
    requestId,
    values: value
  } : {
    _tag: "Exit",
    requestId,
    exit: value
  };
  const handleEncode = (client, requestId, schemas, effect, tag) => {
    const collector = schemas.collector;
    let encodeFailed = false;
    // The schema encoders evaluate eagerly, so an encode that needs no
    // services is already a resolved success and can skip the effect wrappers.
    const write = Exit.isExit(effect) && Exit.isSuccess(effect) ? send(client.id, responseEnvelope(requestId, tag, effect.value), collector && collector.clearUnsafe()) : Effect.flatMap(Effect.catch(Effect.provideContext(collector ? Effect.provideService(effect, Transferable.Collector, collector) : effect, schemas.context), error => Effect.withFiber(fiber => {
      const defect = Cause.die(`Failed to encode response for RPC "${schemas.tag}": ${SchemaIssue.defaultFormatter(error.issue)}`);
      reportCauseUnsafe(fiber, defect);
      encodeFailed = true;
      return Effect.failCause(defect);
    })), value => send(client.id, responseEnvelope(requestId, tag, value), collector && collector.clearUnsafe()));
    return Effect.catchCause(write, cause => {
      client.schemas.delete(requestId);
      // An encode failure ends the request with the defect, so the request
      // span records it. Other failures stop the request as a cancellation.
      return Effect.andThen(sendRequestDefect(client, requestId, schemas.encodeExit, Cause.squash(cause)), encodeFailed ? Effect.failCause(cause) : server.write(client.id, {
        _tag: "Interrupt",
        requestId,
        interruptors: []
      }));
    });
  };
  const sendRequestDefect = (client, requestId, encodeExit, defect) => Effect.catchCause(Effect.flatMap(encodeExit(Exit.die(defect)), exit => send(client.id, responseEnvelope(requestId, "Exit", exit))), cause => sendDefect(client, Cause.squash(cause)));
  const sendDefect = (client, defect) => Effect.catchCause(send(client.id, ResponseDefectEncoded(encodeDefectUnsafe(defect))), cause => Effect.annotateLogs(Effect.logDebug(cause), {
    module: "RpcServer",
    method: "sendDefect"
  }));
  // a notification has no reply to carry the error, so it is only logged
  const dropNotification = reason => Effect.annotateLogs(Effect.logDebug(`Dropped RPC notification: ${reason}`), {
    module: "RpcServer",
    method: "dropNotification"
  });
  const onInvalidRequest = options?.onInvalidRequest;
  // An invalid id requires a connection-level defect.
  const rejectRequest = (client, request, reason, message, requestId, encodeExit = encodeUnknownRequestExit) => {
    // Preserve the reply decision if the hook mutates the envelope.
    const isNotification = request.isNotification === true;
    // Defer sending until after the hook: `Protocol.send` may write eagerly.
    const reply = () => isNotification ? dropNotification(message) : requestId === undefined ? sendDefect(client, message) : sendRequestDefect(client, requestId, encodeExit, message);
    return onInvalidRequest ? Effect.andThen(Effect.ignoreCause(Effect.suspend(() => onInvalidRequest({
      reason,
      message,
      clientId: client.id,
      request
    })), {
      log: "Unhandled",
      message: "RpcServer onInvalidRequest hook failed"
    }), reply) : reply();
  };
  const writeDecodedRequest = (client, requestId, schemas, request, payload) => {
    // the headers come from the wire unvalidated, and malformed input makes
    // `Headers.fromInput` throw
    let headers;
    try {
      headers = Headers.fromInput(request.headers);
    } catch {
      return rejectRequest(client, request, "InvalidHeaders", "Invalid request headers", requestId, schemas.encodeExit);
    }
    // nothing is encoded for a notification, and only a reply would remove its schemas
    if (request.isNotification !== true) {
      client.schemas.set(requestId, supportsTransferables ? {
        ...schemas,
        collector: Transferable.makeCollectorUnsafe()
      } : schemas);
    }
    // the envelope is owned by this protocol loop, so it is decoded in place
    // instead of copied for every request
    const decoded = request;
    decoded.id = requestId;
    decoded.payload = payload;
    decoded.headers = headers;
    return server.write(client.id, decoded, writeOptions);
  };
  let notificationCount = 0;
  // main server loop
  return yield* run((clientId, request) => {
    let client = clients.get(clientId);
    if (!client) {
      client = {
        id: clientId,
        schemas: new Map()
      };
      clients.set(clientId, client);
    }
    switch (request._tag) {
      case "Request":
        {
          const tag = Object.hasOwn(request, "tag") ? request.tag : "";
          const isNotification = request.isNotification === true;
          let requestId;
          if (isNotification) {
            // JSON-RPC notifications share an empty id, and no reply ever names one
            requestId = RequestId(`@effect/rpc/notification/${notificationCount++}`);
          } else {
            switch (typeof request.id) {
              case "number":
              case "string":
                {
                  requestId = RequestId(request.id);
                  break;
                }
              default:
                {
                  return rejectRequest(client, request, "InvalidId", `Invalid request id: ${request.id}`);
                }
            }
          }
          const rpc = group.requests.get(tag);
          if (!rpc) {
            return rejectRequest(client, request, "UnknownTag", `Unknown request tag: ${tag}`, requestId);
          }
          const schemas = getSchemas(rpc);
          const replySchemas = !isNotification && request.discard === true ? getDiscardSchemas(rpc, schemas) : schemas;
          const decoded = schemas.decode(request.payload);
          // The schema decoders evaluate eagerly, so a decode that needs no
          // services is already a resolved success and can skip the effect
          // wrappers.
          if (Exit.isExit(decoded) && Exit.isSuccess(decoded)) {
            return writeDecodedRequest(client, requestId, replySchemas, request, decoded.value);
          }
          return Effect.matchEffect(Effect.provideContext(decoded, schemas.context), {
            onFailure: error => rejectRequest(client, request, "InvalidPayload", SchemaIssue.defaultFormatter(error.issue), requestId, replySchemas.encodeExit),
            onSuccess: payload => writeDecodedRequest(client, requestId, replySchemas, request, payload)
          });
        }
      case "Ping":
        {
          return Effect.catchCause(send(client.id, constPong), cause => sendDefect(client, Cause.squash(cause)));
        }
      case "Eof":
        {
          return server.write(clientId, request);
        }
      case "Ack":
        {
          // the branded `RequestId` shares the runtime representation of the
          // encoded id, so the message can be forwarded as-is
          return server.write(clientId, request);
        }
      case "Interrupt":
        {
          return server.write(clientId, {
            ...request,
            requestId: RequestId(request.requestId),
            interruptors: []
          });
        }
      default:
        {
          return sendDefect(client, `Unknown request tag: ${request._tag}`);
        }
    }
  }).pipe(Effect.tapCause(cause => Effect.logFatal("BUG: RpcServer protocol crashed", cause)), Effect.onExit(exit => Scope.close(scope, exit)));
});
/**
 * Provides a scoped layer that starts an RPC server for a group using the
 * current server `Protocol`.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layer = (group, options) => Layer.effectDiscard(Effect.forkScoped(make(group, options)));
/**
 * Creates a RPC server that registers a HTTP route with a `HttpRouter`.
 *
 * **Details**
 *
 * Defaults to using websockets for communication, but can be configured to use
 * HTTP.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerHttp = options => layer(options.group, options).pipe(Layer.provide(options.protocol === "http" ? layerProtocolHttp(options) : layerProtocolWebsocket(options)));
/**
 * Defines the service interface for an RPC server transport, responsible for receiving
 * encoded client messages, sending encoded responses, tracking clients, and
 * declaring transport capabilities.
 *
 * **When to use**
 *
 * Use to provide the transport boundary for RPC servers over HTTP, WebSocket,
 * workers, sockets, or custom protocols.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class Protocol extends /*#__PURE__*/Context.Service()("effect/rpc/RpcServer/Protocol") {
  /**
   * Creates a server protocol service from the supplied RPC implementation.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static make = /*#__PURE__*/withRun();
}
/**
 * Creates a server `Protocol` backed by the current `SocketServer`, accepting
 * socket connections and routing decoded RPC messages.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolSocketServer = /*#__PURE__*/Effect.gen(function* () {
  const server = yield* SocketServer.SocketServer;
  const {
    onSocket,
    protocol
  } = yield* makeSocketProtocol;
  yield* Effect.forkScoped(server.run(socket => Effect.scoped(onSocket(socket))));
  return protocol;
});
/**
 * RPC protocol that uses `SocketServer` for communication.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtocolSocketServer = /*#__PURE__*/Layer.effect(Protocol)(makeProtocolSocketServer);
/**
 * Creates a websocket server `Protocol` together with an HTTP effect that
 * upgrades the current request to a websocket and attaches it to the protocol.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolWithHttpEffectWebsocket = /*#__PURE__*/Effect.gen(function* () {
  const {
    onSocket,
    protocol
  } = yield* makeSocketProtocol;
  const httpEffect = Effect.gen(function* () {
    const request = yield* HttpServerRequest.HttpServerRequest;
    const socket = yield* Effect.orDie(request.upgrade);
    yield* onSocket(socket, Object.entries(request.headers));
    return HttpServerResponse.empty();
  });
  return {
    protocol,
    httpEffect
  };
});
/**
 * Creates a websocket server `Protocol` and registers its upgrade handler as a
 * GET route on the current `HttpRouter`.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolWebsocket = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const {
    httpEffect,
    protocol
  } = yield* makeProtocolWithHttpEffectWebsocket;
  const router = yield* HttpRouter.HttpRouter;
  yield* router.add("GET", options.path, httpEffect);
  return protocol;
});
/**
 * RPC protocol that uses WebSockets for communication.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtocolWebsocket = options => {
  return Layer.effect(Protocol)(makeProtocolWebsocket(options));
};
/**
 * Creates an HTTP request/response server `Protocol` together with an HTTP
 * effect that decodes the current request and streams or returns encoded RPC
 * responses.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolWithHttpEffect = /*#__PURE__*/Effect.fnUntraced(function* (options = {}) {
  const serialization = yield* RpcSerialization.RpcSerialization;
  const {
    encodeDefectUnsafe
  } = defectCodecs(serialization.codecFor);
  const includesFraming = serialization.includesFraming;
  const isBinary = !serialization.contentType.includes("json");
  const disconnects = yield* Queue.make();
  let writeRequest;
  let clientId = 0;
  const clients = new Map();
  const clientIds = new Set();
  const encoder = new TextEncoder();
  const httpEffect = Effect.gen(function* () {
    const fiber = Fiber.getCurrent();
    const request = Context.getUnsafe(fiber.context, HttpServerRequest.HttpServerRequest);
    const scope = Context.getUnsafe(fiber.context, Scope.Scope);
    const requestHeaders = Object.entries(request.headers);
    const data = yield* Effect.orDie(isBinary ? Effect.map(request.arrayBuffer, buf => new Uint8Array(buf)) : request.text);
    const id = clientId++;
    const queue = yield* Queue.make({
      capacity: includesFraming && options.streamBufferSize !== "unbounded" ? options.streamBufferSize ?? 16 : undefined
    });
    const parser = serialization.makeUnsafe();
    const requestIds = [];
    const offer = data => typeof data === "string" ? Queue.offer(queue, encoder.encode(data)) : Queue.offer(queue, data);
    const client = {
      write: !includesFraming ? response =>
      // buffered responses cannot carry notifications, so they are dropped
      response._tag === "Request" && response.isNotification === true ? Effect.void : Queue.offer(queue, response) : response => {
        try {
          const encoded = parser.encode(response);
          if (encoded === undefined) return Effect.void;
          return offer(encoded);
        } catch (cause) {
          return offer(parser.encode(ResponseDefectEncoded(encodeDefectUnsafe(cause))));
        }
      },
      end: Effect.andThen(Queue.end(queue), Queue.flush(queue))
    };
    // Ends an unfinished response, failing it with `cause` when given, and interrupts its requests.
    const terminate = cause => Effect.suspend(() => {
      if (queue.state._tag === "Done") return Effect.void;
      if (cause) Queue.failCauseUnsafe(queue, cause);
      Queue.shutdownUnsafe(queue);
      return Effect.forEach(requestIds, requestId => writeRequest(id, {
        _tag: "Interrupt",
        requestId
      }), {
        discard: true
      });
    });
    yield* Scope.addFinalizerExit(scope, () => {
      clients.delete(id);
      clientIds.delete(id);
      Queue.offerUnsafe(disconnects, id);
      return terminate();
    });
    clients.set(id, client);
    clientIds.add(id);
    const dispatch = Effect.gen(function* () {
      // @effect-diagnostics-next-line tryCatchInEffectGen:off
      try {
        const decoded = parser.decode(data);
        for (let i = 0; i < decoded.length; i++) {
          const message = decoded[i];
          if (message._tag === "Request") {
            requestIds.push(RequestId(message.id));
            message.headers = requestHeaders.concat(message.headers);
          }
          yield* writeRequest(id, message);
        }
      } catch (cause) {
        yield* client.write(ResponseDefectEncoded(encodeDefectUnsafe(cause)));
      }
      yield* writeRequest(id, constEof);
    });
    if (!includesFraming) {
      yield* dispatch;
      // Allow request aborts during response waits without unmasking response construction.
      const responses = yield* Effect.interruptible(Queue.collect(queue));
      // Notification-only batches encode without a response body.
      const encoded = parser.encode(responses);
      return HttpServerResponse.text(encoded === undefined ? "" : encoded, {
        contentType: serialization.contentType
      });
    }
    // Dispatch concurrently so the bounded queue can drain; a failed dispatch fails the response.
    yield* Effect.forkIn(Effect.onError(dispatch, terminate), scope, {
      startImmediately: true
    });
    const initialChunk = yield* Effect.interruptible(Pull.catchDone(Queue.takeAll(queue), () => Effect.succeed([])));
    if (queue.state._tag === "Done") {
      // A failed dispatch may have completed the queue after the initial chunk was taken.
      yield* Pull.doneExitFromCause(queue.state.exit.cause);
      return HttpServerResponse.uint8Array(initialChunk.length === 1 ? initialChunk[0] : Bytes.concat(initialChunk), {
        contentType: serialization.contentType
      });
    }
    return HttpServerResponse.stream(Stream.fromArray(initialChunk).pipe(Stream.concat(Stream.fromQueue(queue))), {
      contentType: serialization.contentType
    });
  });
  const protocol = yield* Protocol.make(writeRequest_ => {
    writeRequest = writeRequest_;
    return Effect.succeed({
      disconnects,
      send(clientId, response) {
        const client = clients.get(clientId);
        if (!client) return Effect.void;
        return client.write(response);
      },
      end(clientId) {
        const client = clients.get(clientId);
        if (!client) return Effect.void;
        return client.end;
      },
      clientIds: Effect.sync(() => clientIds),
      initialMessage: Effect.succeedNone,
      supportsAck: false,
      supportsTransferables: false,
      supportsSpanPropagation: false,
      supportsNotifications: includesFraming,
      codecFor: serialization.codecFor
    });
  });
  return {
    protocol,
    httpEffect
  };
});
/**
 * Creates an HTTP server `Protocol` and registers its request handler as a POST
 * route on the current `HttpRouter`.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolHttp = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const {
    httpEffect,
    protocol
  } = yield* makeProtocolWithHttpEffect(options);
  const router = yield* HttpRouter.HttpRouter;
  yield* router.add("POST", options.path, httpEffect);
  return protocol;
});
/**
 * Provides a server `Protocol` that uses HTTP POST requests for RPC
 * communication.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtocolHttp = options => {
  return Layer.effect(Protocol)(makeProtocolHttp(options));
};
/**
 * Starts an RPC server for a group and returns the HTTP request/response effect
 * that serves the non-websocket HTTP RPC protocol.
 *
 * @stability unstable
 * @category running
 * @since 4.0.0
 */
export const toHttpEffect = /*#__PURE__*/Effect.fnUntraced(function* (group, options) {
  const {
    httpEffect,
    protocol
  } = yield* makeProtocolWithHttpEffect(options);
  yield* make(group, options).pipe(Effect.provideService(Protocol, protocol), Effect.forkScoped);
  // @effect-diagnostics-next-line returnEffectInGen:off
  return httpEffect;
});
/**
 * Starts an RPC server for a group and returns the HTTP effect that upgrades
 * requests to the websocket RPC protocol.
 *
 * @stability unstable
 * @category running
 * @since 4.0.0
 */
export const toHttpEffectWebsocket = /*#__PURE__*/Effect.fnUntraced(function* (group, options) {
  const {
    httpEffect,
    protocol
  } = yield* makeProtocolWithHttpEffectWebsocket;
  yield* make(group, options).pipe(Effect.provideService(Protocol, protocol), Effect.forkScoped);
  // @effect-diagnostics-next-line returnEffectInGen:off
  return httpEffect;
});
/**
 * Creates a server `Protocol` that reads RPC messages from `Stdio.stdin` and
 * writes encoded responses to `Stdio.stdout`.
 *
 * **Details**
 *
 * The protocol serves a single client with id `0`. When stdout ends, the
 * fiber that created the protocol is interrupted.
 *
 * `onStdinEnd` controls what happens when stdin ends. With `"drain"`, the
 * default, in-flight requests run to completion and their responses are
 * written before stdout ends. With `"interrupt"`, queued output is flushed
 * and stdout ends, stopping the server and interrupting in-flight requests.
 * Shutdown waits for their finalizers without sending further responses or
 * remote cancellation notifications. This stops the server rather than
 * reporting a client disconnect, so `onDisconnect` is not called.
 *
 * **Gotchas**
 *
 * With `"drain"`, a request that never completes, such as a long-running
 * tool call, keeps stdout open and the process alive after stdin ends.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolStdio = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const stdio = yield* Stdio;
  const fiber = Fiber.getCurrent();
  const serialization = yield* RpcSerialization.RpcSerialization;
  const {
    encodeDefectUnsafe
  } = defectCodecs(serialization.codecFor);
  return yield* Protocol.make(Effect.fnUntraced(function* (writeRequest) {
    const queue = yield* Queue.bounded(8);
    const errors = [];
    const parser = serialization.makeUnsafe({
      onDecodeError: error => errors.push(error)
    });
    const write = response => {
      const encoded = parser.encode(response);
      return encoded === undefined ? Effect.void : Queue.offer(queue, encoded);
    };
    yield* stdio.stdin.pipe(Stream.runForEach(data => {
      let decoded = [];
      try {
        decoded = parser.decode(data);
      } catch (cause) {
        errors.push(cause);
      }
      let i = 0;
      const requests = decoded.length === 0 ? Effect.void : Effect.whileLoop({
        while: () => i < decoded.length,
        body: () => writeRequest(0, decoded[i++]),
        step: constVoid
      });
      if (errors.length === 0) return requests;
      // Answer decode failures instead of failing, which would resubscribe to stdin and lose input.
      return Effect.andThen(Effect.forEach(errors.splice(0), error => write(ResponseDefectEncoded(encodeDefectUnsafe(error))), {
        discard: true
      }), requests);
    }), Effect.sandbox, Effect.tapError(Effect.logError), Effect.retry(Schedule.spaced(500)), Effect.andThen(() => options?.onStdinEnd === "interrupt" ? Queue.end(queue) : writeRequest(0, constEof)), Effect.forkScoped);
    yield* Stream.fromQueue(queue).pipe(Stream.run(stdio.stdout()), Effect.retry(Schedule.spaced(500)), Effect.onExit(exit => {
      if (Exit.isFailure(exit) && Cause.hasInterruptsOnly(exit.cause)) return Effect.void;
      return Effect.forkDetach(Exit.isSuccess(exit) ? Fiber.interruptAs(fiber, undefined, Context.make(Runtime.InterruptExitCode, 0)) : Fiber.interrupt(fiber), {
        startImmediately: true
      });
    }), Effect.forkScoped);
    return {
      disconnects: yield* Queue.make(),
      send: (_clientId, response) => write(response),
      end(_clientId) {
        return Queue.end(queue);
      },
      clientIds: Effect.succeed(new Set([0])),
      initialMessage: Effect.succeedNone,
      supportsAck: serialization.supportsControlMessages !== false,
      supportsTransferables: false,
      supportsSpanPropagation: true,
      supportsNotifications: true,
      codecFor: serialization.codecFor
    };
  }));
});
/**
 * Provides a server `Protocol` that reads RPC messages from `Stdio.stdin` and
 * writes encoded responses to `Stdio.stdout`.
 *
 * **Details**
 *
 * `onStdinEnd` selects whether in-flight requests are drained (the default)
 * or interrupted when stdin ends. See {@link makeProtocolStdio} for the
 * shutdown sequence of each mode.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtocolStdio = options => Layer.effect(Protocol, makeProtocolStdio(options));
/**
 * Creates a server `Protocol` backed by `WorkerRunnerPlatform`, routing worker
 * messages to the RPC server and server responses back to workers.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolWorkerRunner = /*#__PURE__*/Protocol.make(/*#__PURE__*/Effect.fnUntraced(function* (writeRequest) {
  const fiber = Fiber.getCurrent();
  const runner = yield* WorkerRunner.WorkerRunnerPlatform;
  const backing = yield* runner.start();
  const initialMessage = yield* Deferred.make();
  const clientIds = new Set();
  const disconnects = yield* Queue.make();
  yield* backing.run((clientId, message) => {
    clientIds.add(clientId);
    if (message._tag === "InitialMessage") {
      return Deferred.succeed(initialMessage, message.value);
    }
    return writeRequest(clientId, message);
  }).pipe(Effect.tapCause(Effect.logError), Effect.onExit(() => Effect.sync(() => {
    fiber.currentDispatcher.scheduleTask(() => fiber.interruptUnsafe(fiber.id), 0);
  })), Effect.forkScoped);
  if (backing.disconnects) {
    yield* Queue.take(backing.disconnects).pipe(Effect.tap(clientId => {
      clientIds.delete(clientId);
      return Queue.offer(disconnects, clientId);
    }), Effect.forever, Effect.forkScoped);
  }
  return {
    disconnects,
    send: backing.send,
    end(_clientId) {
      return Effect.void;
    },
    clientIds: Effect.sync(() => clientIds),
    initialMessage: Effect.asSome(Deferred.await(initialMessage)),
    supportsAck: true,
    supportsTransferables: true,
    supportsSpanPropagation: true,
    supportsNotifications: true,
    // Worker protocols use structured clone, so they do not depend on
    // `RpcSerialization`. A binary worker protocol is a separate protocol.
    codecFor: Schema.toCodecJson
  };
}));
/**
 * Provides a server `Protocol` backed by the current `WorkerRunnerPlatform`.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtocolWorkerRunner = /*#__PURE__*/Layer.effect(Protocol)(makeProtocolWorkerRunner);
// internal
const makeSocketProtocol = /*#__PURE__*/Effect.gen(function* () {
  const serialization = yield* RpcSerialization.RpcSerialization;
  const {
    encodeDefectUnsafe
  } = defectCodecs(serialization.codecFor);
  const disconnects = yield* Queue.make();
  let clientId = 0;
  const clients = new Map();
  const clientIds = new Set();
  let writeRequest;
  const onSocket = Effect.fnUntraced(function* (socket, headers) {
    const scope = yield* Effect.scope;
    const parser = serialization.makeUnsafe();
    const id = clientId++;
    yield* Scope.addFinalizerExit(scope, () => {
      clients.delete(id);
      clientIds.delete(id);
      return Queue.offer(disconnects, id);
    });
    const writer = yield* socket.writer;
    const write = response => {
      try {
        const encoded = parser.encode(response);
        if (encoded === undefined) {
          return Effect.void;
        }
        return Effect.orDie(writer.write(encoded));
      } catch (cause) {
        return Effect.orDie(writer.write(parser.encode(ResponseDefectEncoded(encodeDefectUnsafe(cause)))));
      }
    };
    clients.set(id, {
      write
    });
    clientIds.add(id);
    const processData = data => {
      try {
        const decoded = parser.decode(data);
        if (decoded.length === 0) return Effect.void;
        let i = 0;
        return Effect.whileLoop({
          while: () => i < decoded.length,
          body() {
            const message = decoded[i++];
            if (message._tag === "Request" && headers) {
              ;
              message.headers = headers.concat(message.headers);
            }
            return writeRequest(id, message);
          },
          step: constVoid
        });
      } catch (cause) {
        if (Predicate.isTagged(cause, "MaxBufferSizeExceeded")) {
          return writer.write(new Socket.CloseEvent(1009, String(cause)));
        }
        return writer.write(parser.encode(ResponseDefectEncoded(encodeDefectUnsafe(cause))));
      }
    };
    yield* Effect.gen(function* () {
      const {
        pull
      } = yield* socket.reader;
      while (true) {
        const frames = yield* pull;
        for (let i = 0; i < frames.length; i++) {
          yield* processData(frames[i]);
        }
      }
    }).pipe(Effect.catchReason("SocketError", "SocketCloseError", _ => Effect.void), Effect.orDie);
  });
  const protocol = yield* Protocol.make(writeRequest_ => {
    writeRequest = writeRequest_;
    return Effect.succeed({
      disconnects,
      send: (clientId, response) => {
        const client = clients.get(clientId);
        if (!client) return Effect.void;
        return Effect.orDie(client.write(response));
      },
      end(_clientId) {
        return Effect.void;
      },
      clientIds: Effect.sync(() => clientIds),
      initialMessage: Effect.succeedNone,
      supportsAck: serialization.supportsControlMessages !== false,
      supportsTransferables: false,
      supportsSpanPropagation: true,
      supportsNotifications: true,
      codecFor: serialization.codecFor
    });
  });
  return {
    protocol,
    onSocket
  };
});
//# sourceMappingURL=RpcServer.js.map