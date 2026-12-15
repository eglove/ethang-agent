import * as Cause from "../Cause.js";
import * as Clock from "../Clock.js";
import * as Context from "../Context.js";
import * as Deferred from "../Deferred.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import * as Fiber from "../Fiber.js";
import { constVoid, dual, flow, identity } from "../Function.js";
import * as Headers from "../http/Headers.js";
import * as HttpBody from "../http/HttpBody.js";
import * as HttpClient from "../http/HttpClient.js";
import { HttpClientErrorSchema } from "../http/HttpClientError.js";
import * as HttpClientRequest from "../http/HttpClientRequest.js";
import * as HttpClientResponse from "../http/HttpClientResponse.js";
import * as InternalRecord from "../internal/record.js";
import * as Latch from "../Latch.js";
import * as Layer from "../Layer.js";
import * as Option from "../Option.js";
import * as Pool from "../Pool.js";
import * as Predicate from "../Predicate.js";
import * as Queue from "../Queue.js";
import * as Result from "../Result.js";
import * as Schedule from "../Schedule.js";
import * as Schema from "../Schema.js";
import * as Scope from "../Scope.js";
import * as Socket from "../socket/Socket.js";
import * as Stream from "../Stream.js";
import * as Tracer from "../Tracer.js";
import * as Transferable from "../workers/Transferable.js";
import * as Worker from "../workers/Worker.js";
import * as RpcTracing from "./internal/tracing.js";
import * as Rpc from "./Rpc.js";
import { RpcClientDefect, RpcClientError } from "./RpcClientError.js";
import { constPing, isTerminalResponse, RequestId } from "./RpcMessage.js";
import * as RpcSchema from "./RpcSchema.js";
import * as RpcSerialization from "./RpcSerialization.js";
import * as RpcWorker from "./RpcWorker.js";
import { withRunClient } from "./Utils.js";
const isRpcClientError = u => Predicate.isTagged(u, "RpcClientError");
let requestIdCounter = 0;
/**
 * Creates an RPC client for an already-decoded message channel, returning the
 * client API together with a `write` function for delivering server messages
 * back to the client.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const makeNoSerialization = /*#__PURE__*/Effect.fnUntraced(function* (group, options) {
  const spanPrefix = options.spanPrefix;
  const groupTracing = Context.get(group.annotations, RpcTracing.GroupTracing);
  const supportsAck = options?.supportsAck ?? true;
  const disableTracing = options?.disableTracing ?? false;
  const generateRequestId = options?.generateRequestId ?? (() => requestIdCounter++);
  const services = yield* Effect.context();
  const scope = Context.get(services, Scope.Scope);
  const entries = new Map();
  let isShutdown = false;
  yield* Scope.addFinalizer(scope, Effect.withFiber(parent => {
    isShutdown = true;
    return clearEntries(Exit.interrupt(parent.id));
  }));
  const clearEntries = Effect.fnUntraced(function* (exit) {
    // Resuming callers can synchronously start new requests.
    const pending = Array.from(entries.values());
    entries.clear();
    // Once detached, every entry must complete even if delivery is interrupted.
    for (const entry of pending) {
      if (entry._tag === "Queue") {
        yield* exit._tag === "Success" ? Queue.end(entry.queue) : Queue.failCause(entry.queue, exit.cause);
      } else {
        entry.resume(exit);
      }
    }
  }, Effect.uninterruptible);
  const traceFields = (fiber, clientSpan) => {
    if (disableTracing || !fiber.cache.tracerEnabled || fiber.getRef(Tracer.DisablePropagation)) return undefined;
    const span = clientSpan ?? fiber.cache.span;
    if (!span || Context.get(span.annotations, Tracer.DisablePropagation)) return undefined;
    return {
      traceId: span.traceId,
      spanId: span.spanId,
      sampled: span.sampled
    };
  };
  const onRequest = rpc => {
    const isStream = RpcSchema.isStreamSchema(rpc.successSchema);
    const middleware = getRpcClientMiddleware(rpc);
    const tracing = Context.get(rpc.annotations, Rpc.TracingEnabled);
    const createSpan = !disableTracing && (tracing === "both" || tracing === "client");
    return (payload, opts) => {
      const headers = opts?.headers ? Headers.fromInput(opts.headers) : Headers.empty;
      const context = opts?.context ?? Context.empty();
      if (!isStream) {
        const onRequest = span => onEffectRequest(rpc, middleware, span, rpc.payloadSchema.make(payload), headers, context, opts?.discard ?? false);
        if (!createSpan) return onRequest(undefined);
        const method = RpcTracing.methodName(groupTracing, rpc._tag);
        return Effect.useSpan(RpcTracing.spanName(spanPrefix, method), {
          kind: "client",
          attributes: RpcTracing.spanAttributes(groupTracing, method, options.spanAttributes)
        }, onRequest);
      }
      const queue = onStreamRequest(rpc, createSpan, middleware, rpc.payloadSchema.make(payload), headers, opts?.streamBufferSize ?? 16, context);
      if (opts?.asQueue) return queue;
      return Stream.unwrap(Effect.map(queue, Stream.fromQueue));
    };
  };
  const onEffectRequest = (rpc, middleware, span, payload, headers, context, discard) => Effect.withFiber(parentFiber => {
    if (isShutdown) {
      return Effect.interrupt;
    }
    const id = generateRequestId();
    const send = middleware(message => options.onFromClient({
      message,
      context
    }), {
      _tag: "Request",
      id,
      tag: rpc._tag,
      payload,
      ...traceFields(parentFiber, span),
      headers: Headers.merge(parentFiber.getRef(CurrentHeaders), headers),
      ...(discard ? {
        discard: true
      } : {})
    });
    let fiber;
    return Effect.onInterrupt(Effect.callback(resume => {
      let acked = false;
      const entry = {
        _tag: "Effect",
        rpc,
        context,
        resume(exit) {
          if (discard && exit._tag === "Success") {
            // A successful acknowledgement waits for the send to finish, as
            // interrupting the send could cancel the call: an HTTP handler
            // is scoped to its request. Failures complete the call at once.
            acked = true;
            if (fiber?.pollUnsafe()) resume(Exit.void);
            return;
          }
          resume(exit);
          if (fiber && !fiber.pollUnsafe()) {
            parentFiber.currentDispatcher.scheduleTask(() => {
              fiber.interruptUnsafe(parentFiber.id);
            }, 0);
          }
        }
      };
      entries.set(id, entry);
      fiber = send.pipe(span ? Effect.withParentSpan(span, {
        captureStackTrace: false
      }) : identity, Effect.runForkWith(parentFiber.context));
      fiber.addObserver(exit => {
        if (exit._tag === "Failure") {
          entries.delete(id);
          return resume(exit);
        } else if (acked) {
          return resume(Exit.void);
        }
      });
    }), interruptors => {
      entries.delete(id);
      return Effect.andThen(Fiber.interrupt(fiber), sendInterrupt(id, Array.from(interruptors), context));
    });
  });
  const onStreamRequest = Effect.fnUntraced(function* (rpc, createSpan, middleware, payload, headers, streamBufferSize, context) {
    if (isShutdown) {
      return yield* Effect.interrupt;
    }
    let span;
    if (createSpan) {
      const method = RpcTracing.methodName(groupTracing, rpc._tag);
      span = yield* Effect.makeSpanScoped(RpcTracing.spanName(spanPrefix, method), {
        kind: "client",
        attributes: RpcTracing.spanAttributes(groupTracing, method, options.spanAttributes)
      });
    }
    const fiber = Fiber.getCurrent();
    const id = generateRequestId();
    const scope = Context.getUnsafe(fiber.context, Scope.Scope);
    const queue = yield* Queue.bounded(streamBufferSize);
    yield* Scope.addFinalizerExit(scope, exit => {
      Queue.shutdownUnsafe(queue);
      if (!entries.has(id)) return Effect.void;
      entries.delete(id);
      return sendInterrupt(id, Exit.isFailure(exit) ? Array.from(Cause.interruptors(exit.cause)) : [], context);
    });
    entries.set(id, {
      _tag: "Queue",
      rpc,
      queue,
      scope,
      context
    });
    yield* middleware(message => options.onFromClient({
      message,
      context
    }), {
      _tag: "Request",
      id,
      tag: rpc._tag,
      payload,
      ...traceFields(fiber, span),
      headers: Headers.merge(fiber.getRef(CurrentHeaders), headers)
    }).pipe(span ? Effect.withParentSpan(span, {
      captureStackTrace: false
    }) : identity, Effect.onError(cause => {
      if (!Cause.hasInterruptsOnly(cause)) entries.delete(id);
      return Queue.failCause(queue, cause);
    }), Effect.interruptible, Effect.forkIn(scope, {
      startImmediately: true
    }));
    return queue;
  });
  const getRpcClientMiddleware = rpc => {
    const middlewares = [];
    for (const tag of rpc.middlewares.values()) {
      const middleware = Context.getOrUndefinedUnsafe(services, `${tag.key}/Client`);
      if (!middleware) continue;
      middlewares.push(middleware);
    }
    if (middlewares.length === 0) {
      return (send, request) => send(request);
    }
    return function loop(send, request, index = middlewares.length - 1) {
      if (index === -1) {
        return send(request);
      }
      return middlewares[index]({
        rpc,
        request,
        next(request) {
          return loop(send, request, index - 1);
        }
      });
    };
  };
  const sendInterrupt = (requestId, interruptors, context) => Effect.callback(resume => {
    const parentFiber = Fiber.getCurrent();
    const fiber = options.onFromClient({
      message: {
        _tag: "Interrupt",
        requestId,
        interruptors
      },
      context
    }).pipe(Effect.timeout(1000), Effect.runForkWith(parentFiber.context));
    fiber.addObserver(() => {
      resume(Effect.void);
    });
  });
  const write = message => {
    switch (message._tag) {
      case "Chunk":
        {
          const requestId = message.requestId;
          const entry = entries.get(requestId);
          if (!entry || entry._tag !== "Queue") return Effect.void;
          return Queue.offerAll(entry.queue, message.values).pipe(supportsAck ? Effect.flatMap(dropped =>
          // values are dropped when the queue was shutdown by an interrupted
          // consumer, so the server should not be asked for more
          dropped.length > 0 ? Effect.void : options.onFromClient({
            message: {
              _tag: "Ack",
              requestId: message.requestId
            },
            context: entry.context
          })) : identity, Effect.catchCause(cause => Queue.failCause(entry.queue, cause)));
        }
      case "Exit":
        {
          const requestId = message.requestId;
          const entry = entries.get(requestId);
          if (!entry) return Effect.void;
          entries.delete(requestId);
          if (entry._tag === "Effect") {
            entry.resume(message.exit);
            return Effect.void;
          }
          return message.exit._tag === "Success" ? Queue.end(entry.queue) : Queue.failCause(entry.queue, message.exit.cause);
        }
      case "Defect":
        {
          return clearEntries(Exit.die(message.defect));
        }
      case "ClientEnd":
        {
          return Effect.void;
        }
    }
  };
  let client;
  if (options.flatten) {
    const fns = new Map();
    client = function client(tag, payload, options) {
      let fn = fns.get(tag);
      if (!fn) {
        fn = onRequest(group.requests.get(tag));
        fns.set(tag, fn);
      }
      return fn(payload, options);
    };
  } else {
    client = {};
    group.requests.forEach(rpc => {
      InternalRecord.assignProperty(client, rpc._tag, onRequest(rpc));
    });
  }
  return {
    client,
    write
  };
});
let clientIdCounter = 0;
/**
 * Creates a schema-aware RPC client for a group using the current client
 * `Protocol`, encoding requests and decoding server responses.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = /*#__PURE__*/Effect.fnUntraced(function* (group, options) {
  const scope = yield* Effect.scope;
  const clientId = clientIdCounter++;
  const {
    codecFor,
    run,
    send,
    supportsAck,
    supportsTransferables
  } = yield* Protocol;
  const rpcSchemas = makeRpcSchemas(codecFor);
  const decodeDefect = Schema.decodeSync(codecFor(Schema.Defect()));
  const entries = new Map();
  // Completed before the protocol stops running this client, so requests made
  // while it shuts down are not handed to a transport that is being torn down.
  const closing = Deferred.makeUnsafe();
  const interruptRequest = requestId => {
    if (!entries.has(requestId)) return Effect.void;
    entries.delete(requestId);
    return send(clientId, {
      _tag: "Interrupt",
      requestId
    });
  };
  const {
    client,
    write
  } = yield* makeNoSerialization(group, {
    ...options,
    supportsAck,
    onFromClient({
      message
    }) {
      switch (message._tag) {
        case "Request":
          {
            const rpc = group.requests.get(message.tag);
            const collector = supportsTransferables ? Transferable.makeCollectorUnsafe() : undefined;
            const fiber = Fiber.getCurrent();
            const entry = {
              rpc,
              context: collector ? Context.add(fiber.context, Transferable.Collector, collector) : fiber.context,
              schemas: rpcSchemas(rpc),
              discard: message.discard === true
            };
            entries.set(message.id, entry);
            return entry.schemas.encodePayload(message.payload).pipe(Effect.provideContext(entry.context), Effect.orDie, Effect.flatMap(payload => {
              // Checked after encoding, which can suspend while the client
              // starts shutting down.
              if (Deferred.isDoneUnsafe(closing)) {
                entries.delete(message.id);
                return Effect.interrupt;
              }
              return send(clientId, {
                ...message,
                id: message.id,
                payload,
                headers: Object.entries(message.headers)
              }, collector && collector.readUnsafe());
            }),
            // An interrupted request keeps its entry until the interrupt is sent.
            Effect.onError(cause => Cause.hasInterruptsOnly(cause) ? Effect.void : Effect.sync(() => entries.delete(message.id))));
          }
        case "Ack":
          {
            const entry = entries.get(message.requestId);
            if (!entry) return Effect.void;
            return send(clientId, {
              _tag: "Ack",
              requestId: message.requestId
            });
          }
        case "Interrupt":
          {
            return interruptRequest(message.requestId);
          }
        case "Eof":
          {
            return Effect.void;
          }
      }
    }
  });
  yield* run(clientId, message => {
    switch (message._tag) {
      case "Chunk":
        {
          const requestId = RequestId(message.requestId);
          const entry = entries.get(requestId);
          if (!entry || Option.isNone(entry.schemas.decodeChunk)) return Effect.void;
          const decodeChunk = entry.schemas.decodeChunk.value;
          return Effect.uninterruptibleMask(restore => restore(decodeChunk(message.values).pipe(Effect.provideContext(entry.context), Effect.orDie, Effect.flatMap(chunk => {
            const deliver = write({
              _tag: "Chunk",
              clientId: 0,
              requestId,
              values: chunk
            });
            // The server waits for each chunk's Ack, so a chunk waiting for
            // buffer space must not block other responses on this
            // connection. Starting immediately keeps it ahead of the Exit.
            return supportsAck ? Effect.forkIn(deliver, scope, {
              startImmediately: true
            }) : deliver;
          }))).pipe(Effect.onError(cause => write({
            _tag: "Exit",
            clientId: 0,
            requestId,
            exit: Exit.failCause(cause)
          }).pipe(Effect.andThen(Cause.hasInterrupts(cause) ? Effect.void : Effect.raceFirst(Effect.ignore(interruptRequest(requestId)),
          // Best-effort once the client closes: a disconnected transport
          // can wait for a reconnect that never comes.
          Deferred.await(closing))))),
          // a decode failure only ends its own request; interruption still propagates
          Effect.catchCauseIf(cause => !Cause.hasInterrupts(cause), () => Effect.void)));
        }
      case "Exit":
        {
          const requestId = RequestId(message.requestId);
          const entry = entries.get(requestId);
          if (!entry) return Effect.void;
          entries.delete(requestId);
          // the success of a discarded call is its acknowledgement, which has no
          // value, and an older server may send the handler result instead
          if (entry.discard && message.exit._tag === "Success") {
            return write({
              _tag: "Exit",
              clientId: 0,
              requestId,
              exit: Exit.void
            });
          }
          const decodeExit = entry.discard ? entry.schemas.decodeDiscardExit : entry.schemas.decodeExit;
          return decodeExit(message.exit).pipe(Effect.provideContext(entry.context), Effect.orDie, Effect.matchCauseEffect({
            onSuccess: exit => write({
              _tag: "Exit",
              clientId: 0,
              requestId,
              exit
            }),
            onFailure: cause => write({
              _tag: "Exit",
              clientId: 0,
              requestId,
              exit: Exit.failCause(cause)
            })
          }));
        }
      // Clear entries before resuming callers, as they can start new requests
      case "Defect":
        {
          entries.clear();
          return write({
            _tag: "Defect",
            clientId: 0,
            defect: decodeDefect(message.defect)
          });
        }
      case "ClientProtocolError":
        {
          const exit = Exit.fail(message.error);
          const requestIds = message.requestIds === undefined ? Array.from(entries.keys()) : message.requestIds.map(RequestId).filter(requestId => entries.has(requestId));
          for (const requestId of requestIds) entries.delete(requestId);
          return Effect.forEach(requestIds, requestId => write({
            _tag: "Exit",
            clientId: 0,
            requestId,
            exit: exit
          })).pipe(Effect.uninterruptible);
        }
      default:
        {
          return Effect.void;
        }
    }
  }).pipe(Effect.catchCause(Effect.logError), Effect.interruptible, Effect.forkScoped);
  // Finalizers run in reverse order, so this runs before `run` is interrupted.
  yield* Effect.addFinalizer(() => Deferred.succeed(closing, void 0));
  return client;
});
// Codecs are compiled per client, because two protocols can fill the message
// holes with different codecs.
const makeRpcSchemas = codecFor => {
  const cache = new WeakMap();
  return rpc => {
    let entry = cache.get(rpc);
    if (entry !== undefined) {
      return entry;
    }
    const streamSchemas = RpcSchema.getStreamSchemas(rpc.successSchema);
    const parseOptions = Context.get(rpc.annotations, Rpc.ParseOptions);
    const exitSchema = Rpc.exitSchema(rpc);
    let decodeDiscardExit;
    entry = {
      decodeChunk: Option.map(streamSchemas, streamSchemas => Schema.decodeUnknownEffect(codecFor(Schema.NonEmptyArray(streamSchemas.success)), parseOptions)),
      encodePayload: Schema.encodeEffect(codecFor(rpc.payloadSchema), parseOptions),
      decodeExit: Schema.decodeUnknownEffect(codecFor(exitSchema), parseOptions),
      // the server encodes the Exits of a discarded call with a void success
      decodeDiscardExit: encoded => (decodeDiscardExit ??= Schema.decodeUnknownEffect(codecFor(Schema.Exit(Schema.Void, exitSchema.error, exitSchema.defect)), parseOptions))(encoded)
    };
    cache.set(rpc, entry);
    return entry;
  };
};
/**
 * Fiber reference containing headers that are merged into outgoing RPC
 * client requests.
 *
 * **When to use**
 *
 * Use to set request headers that should be automatically merged into outgoing
 * RPC client messages.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const CurrentHeaders = /*#__PURE__*/Context.Reference("effect/rpc/RpcClient/CurrentHeaders", {
  defaultValue: () => Headers.empty
});
/**
 * Runs an effect with additional RPC client headers, merging them with the
 * current `CurrentHeaders` value for outgoing requests.
 *
 * @stability unstable
 * @category headers
 * @since 4.0.0
 */
export const withHeaders = /*#__PURE__*/dual(2, (effect, headers) => Effect.updateService(effect, CurrentHeaders, Headers.merge(Headers.fromInput(headers))));
/**
 * Defines the service interface for an RPC client transport, responsible for running the
 * receive loop and sending encoded client messages.
 *
 * **When to use**
 *
 * Use to provide the transport boundary for RPC clients over HTTP, WebSocket,
 * workers, sockets, or custom protocols.
 *
 * **Details**
 *
 * A `Request` that `send` accepts stays pending until a reply names its id: an
 * `Exit`, or a `ClientProtocolError` that lists it in `requestIds`. Until then
 * the client keeps the request and the caller's context, unless the caller is
 * interrupted, the client closes or the connection fails. A transport that
 * only delivers requests, such as a message queue, writes a void `Exit` for a
 * `discard` request once the request is delivered, and fails `send` with an
 * `RpcClientError` for any other request.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class Protocol extends /*#__PURE__*/Context.Service()("effect/rpc/RpcClient/Protocol") {
  /**
   * Creates a client protocol service from the supplied RPC request runner.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static make = withRunClient;
}
/**
 * Creates a client `Protocol` that sends RPC requests through the supplied
 * `HttpClient` and decodes responses with the current `RpcSerialization`.
 *
 * **Details**
 *
 * Each request is sent as its own HTTP request unless `batch` is set. With
 * `batch`, the first request for a client opens a batch. Requests from the
 * same client made before `window` elapses join it, and the batch is sent once
 * the window elapses or it reaches `maxSize` requests, whichever comes first.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolHttp = (client, options) => options?.batch ? makeProtocolHttpBatched(client, options.batch) : makeProtocolHttpUnbatched(client);
const makeProtocolHttpUnbatched = client => Protocol.make(Effect.fnUntraced(function* (writeResponse) {
  const serialization = yield* RpcSerialization.RpcSerialization;
  const exchange = makeHttpExchange(client, serialization, writeResponse);
  return {
    send: (clientId, request) => {
      if (request._tag !== "Request") return Effect.void;
      return Effect.flatMap(exchange.send(clientId, [request]), pending => exchange.isNotification(request) ? exchange.acknowledge(clientId, request) : exchange.requestExit(request, pending));
    },
    supportsAck: false,
    supportsTransferables: false,
    codecFor: serialization.codecFor
  };
}));
const withBatchSpan = (effect, requests) => {
  const links = [];
  const seen = new Set();
  let sampled = false;
  for (const request of requests) {
    if (request.traceId === undefined || request.spanId === undefined || seen.has(request.spanId)) continue;
    seen.add(request.spanId);
    const span = Tracer.externalSpan({
      traceId: request.traceId,
      spanId: request.spanId,
      sampled: request.sampled
    });
    sampled ||= span.sampled;
    links.push({
      span,
      attributes: {}
    });
  }
  if (links.length === 0) return effect;
  return Effect.withSpan(effect, "RpcClient.batch", {
    root: true,
    sampled,
    links,
    attributes: {
      batchSize: requests.length
    },
    captureStackTrace: false
  }).pipe(
  // Do not let the opener's tracing settings suppress tracing for other callers.
  Effect.provideService(Tracer.DisablePropagation, false), Effect.withTracerEnabled(true));
};
const makeProtocolHttpBatched = /*#__PURE__*/Effect.fnUntraced(function* (client, options) {
  const {
    maxSize,
    window
  } = options;
  // Batches of a client run in its own scope, which is closed when the client
  // stops running.
  const scopes = new Map();
  const closeScope = clientId => {
    const scope = scopes.get(clientId);
    if (scope === undefined) return Effect.void;
    scopes.delete(clientId);
    return Scope.close(scope, Exit.void);
  };
  const protocol = yield* Protocol.make(Effect.fnUntraced(function* (writeResponse) {
    const serialization = yield* RpcSerialization.RpcSerialization;
    const exchange = makeHttpExchange(client, serialization, writeResponse);
    const batches = new Map();
    const closeBatch = (clientId, batch) => {
      if (batches.get(clientId) === batch) {
        batches.delete(clientId);
      }
    };
    // Runs in the client scope rather than in a caller, so interrupting one
    // caller does not cancel the HTTP request for the rest of the batch.
    const runBatch = (clientId, batch) => Effect.raceFirst(Effect.sleep(window), batch.full.await).pipe(Effect.andThen(Effect.suspend(() => {
      closeBatch(clientId, batch);
      return withBatchSpan(exchange.send(clientId, batch.requests, batch.accepted), batch.requests);
    })), Effect.onExit(exit => {
      closeBatch(clientId, batch);
      Deferred.doneUnsafe(batch.accepted, Exit.asVoid(exit));
      return Deferred.done(batch.done, exit);
    }));
    const send = Effect.fnUntraced(function* (clientId, request) {
      let batch = batches.get(clientId);
      if (batch === undefined) {
        batch = {
          requests: [request],
          full: Latch.makeUnsafe(),
          accepted: Deferred.makeUnsafe(),
          done: Deferred.makeUnsafe()
        };
        batches.set(clientId, batch);
        let scope = scopes.get(clientId);
        if (scope === undefined) {
          scope = Scope.makeUnsafe();
          scopes.set(clientId, scope);
        }
        yield* Effect.forkIn(runBatch(clientId, batch), scope, {
          startImmediately: true
        });
      } else {
        batch.requests.push(request);
      }
      if (batch.requests.length === maxSize) {
        closeBatch(clientId, batch);
        batch.full.openUnsafe();
      }
      // Notifications complete on HTTP acceptance, independently of other replies.
      if (exchange.isNotification(request)) {
        yield* Deferred.await(batch.accepted);
        return yield* exchange.acknowledge(clientId, request);
      }
      return yield* exchange.requestExit(request, yield* Deferred.await(batch.done));
    });
    return {
      send: (clientId, request) => request._tag === "Request" ? send(clientId, request) : Effect.void,
      supportsAck: false,
      supportsTransferables: false,
      codecFor: serialization.codecFor
    };
  }));
  return Protocol.of({
    ...protocol,
    run: (clientId, f) => Effect.onExit(protocol.run(clientId, f), () => closeScope(clientId))
  });
});
// Sends RPC requests in one HTTP request, shared by the batched and unbatched
// HTTP protocols.
const makeHttpExchange = (client, serialization, writeResponse) => {
  const isFramed = serialization.includesFraming;
  // Closing the scope aborts the unread notification response body.
  const scopedClient = HttpClient.withScope(client);
  const isNotification = request => request.discard === true && serialization.supportsControlMessages === false;
  const httpClientError = cause => new RpcClientError({
    reason: HttpClientErrorSchema.fromHttpClientError(cause)
  });
  const protocolDefect = (message, cause) => new RpcClientError({
    reason: new RpcClientDefect({
      message,
      cause
    })
  });
  // Writes each response as it is decoded. Returns the ids of the requests left
  // without a terminal response, or `undefined` when the server sent no
  // responses.
  const send = Effect.fnUntraced(function* (clientId, requests, accepted) {
    const parser = serialization.makeUnsafe();
    const encoded = parser.encode(requests.length === 1 ? requests[0] : requests);
    const body = typeof encoded === "string" ? HttpBody.text(encoded, serialization.contentType) : HttpBody.uint8Array(encoded, serialization.contentType);
    // Finish on the status and release the body without reading it.
    if (requests.every(isNotification)) {
      yield* Effect.scoped(Effect.flatMap(scopedClient.post("", {
        body
      }), HttpClientResponse.filterStatusOk)).pipe(Effect.mapError(httpClientError));
      return new Set();
    }
    const response = yield* client.post("", {
      body
    }).pipe(Effect.mapError(httpClientError));
    if (accepted !== undefined) {
      yield* Deferred.into(Effect.asVoid(Effect.mapError(HttpClientResponse.filterStatusOk(response), httpClientError)), accepted);
    }
    const pending = new Set();
    for (let i = 0; i < requests.length; i++) {
      pending.add(String(requests[i].id));
    }
    const onResponse = response => {
      if (response._tag === "Exit") {
        pending.delete(String(response.requestId));
      } else if (isTerminalResponse(response)) {
        // defects and protocol errors end every request of the client
        pending.clear();
      }
      return writeResponse(clientId, response);
    };
    if (!isFramed) {
      const text = yield* response.text.pipe(Effect.mapError(httpClientError));
      const responses = yield* Effect.try({
        try: () => parser.decode(text),
        catch: cause => protocolDefect("Error decoding HTTP response", cause)
      });
      if (!Array.isArray(responses)) {
        return yield* protocolDefect("Expected an array of responses", responses);
      }
      if (responses.length === 0) {
        return undefined;
      }
      for (let i = 0; i < responses.length; i++) {
        yield* onResponse(responses[i]);
      }
      return pending;
    }
    let hasResponse = false;
    yield* Stream.runForEachArray(response.stream, chunk => Effect.try({
      try: () => chunk.flatMap(parser.decode),
      catch: cause => protocolDefect("Error decoding HTTP response", cause)
    }).pipe(Effect.flatMap(responses => {
      if (responses.length === 0) return Effect.void;
      hasResponse = true;
      let i = 0;
      return Effect.whileLoop({
        while: () => i < responses.length,
        body: () => onResponse(responses[i++]),
        step: constVoid
      });
    }))).pipe(Effect.mapError(cause => isRpcClientError(cause) ? cause : httpClientError(cause)));
    return hasResponse ? pending : undefined;
  });
  // Completes one request from the result of the exchange that carried it.
  const requestExit = (request, pending) => {
    if (pending === undefined) {
      return Exit.fail(protocolDefect("Received empty HTTP response from RPC server", request));
    } else if (pending.has(String(request.id))) {
      return Exit.fail(protocolDefect("HTTP response ended before RPC request completed", request));
    }
    return Exit.void;
  };
  const acknowledge = (clientId, request) => writeResponse(clientId, discardAck(request.id));
  return {
    send,
    requestExit,
    isNotification,
    acknowledge
  };
};
/**
 * Provides a client `Protocol` backed by `HttpClient`, targeting the configured
 * URL and optionally transforming the client before use.
 *
 * **Details**
 *
 * Set `batch` to send concurrent requests from the same client in a single
 * HTTP request. The first request for a client opens a batch. Requests from
 * the same client made before `window` elapses join it, and the batch is sent
 * once the window elapses or it reaches `maxSize` requests, whichever comes
 * first.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtocolHttp = options => Layer.effect(Protocol)(Effect.flatMap(HttpClient.HttpClient, client => {
  client = HttpClient.mapRequest(client, HttpClientRequest.prependUrl(options.url));
  return makeProtocolHttp(options.transformClient ? options.transformClient(client) : client, {
    batch: options.batch
  });
}));
/**
 * Creates a client `Protocol` over the current `Socket`, using the current
 * `RpcSerialization`, connection hooks, ping timeouts, and the configured retry
 * policy.
 *
 * **Details**
 *
 * `pingInterval` defaults to 5 seconds. `pingTimeout` defaults to the interval
 * and measures time since the last decoded server frame, not the last pong.
 * The timeout is checked on each ping tick; any decoded frame counts as liveness.
 * No pings are sent when the `RpcSerialization` does not support control
 * messages, such as strict JSON-RPC.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolSocket = options => Protocol.make(Effect.fnUntraced(function* (writeResponse, clientIds) {
  const socket = yield* Socket.Socket;
  const serialization = yield* RpcSerialization.RpcSerialization;
  const hooks = yield* Effect.serviceOption(ConnectionHooks);
  const requestClientMap = new Map();
  const writer = yield* socket.writer;
  let parser = serialization.makeUnsafe();
  const supportsControlMessages = serialization.supportsControlMessages !== false;
  // Encode each ping with the current connection's parser.
  const pinger = supportsControlMessages ? yield* makePinger(Effect.suspend(() => writer.write(parser.encode(constPing))), options) : {
    timeout: Effect.never,
    reset: constVoid,
    onFrame: constVoid
  };
  const onPingTimeout = Effect.ignoreCause(options?.onPingTimeout ?? Effect.void, {
    log: true,
    message: "RpcClient onPingTimeout hook failed"
  });
  let currentError;
  const broadcast = response => {
    const deliver = Effect.forEach(Array.from(clientIds), clientId => writeResponse(clientId, response));
    if (response._tag !== "Defect" && response._tag !== "ClientProtocolError") return deliver;
    // A terminal response ends every request; clear routing before callers can start new ones
    requestClientMap.clear();
    return Effect.uninterruptible(deliver);
  };
  const broadcastError = error => {
    currentError = error;
    return broadcast({
      _tag: "ClientProtocolError",
      error
    });
  };
  const processData = data => {
    try {
      const responses = parser.decode(data);
      if (responses.length === 0) return Effect.void;
      pinger.onFrame();
      let i = 0;
      return Effect.whileLoop({
        while: () => i < responses.length,
        body: () => {
          const response = responses[i++];
          if (response._tag === "Pong") return Effect.void;
          if (Object.hasOwn(response, "requestId")) {
            const requestId = response.requestId;
            const clientId = requestClientMap.get(requestId);
            if (clientId !== undefined) {
              if (response._tag === "Exit") {
                requestClientMap.delete(requestId);
              }
              return writeResponse(clientId, response);
            }
          }
          return broadcast(response);
        },
        step: constVoid
      });
    } catch (defect) {
      return broadcast({
        _tag: "ClientProtocolError",
        error: new RpcClientError({
          reason: new RpcClientDefect({
            message: "Error decoding message",
            cause: defect
          })
        })
      });
    }
  };
  yield* Effect.suspend(() => {
    parser = serialization.makeUnsafe();
    pinger.reset();
    let connected = false;
    return Effect.gen(function* () {
      const {
        pull
      } = yield* socket.reader;
      currentError = undefined;
      connected = true;
      if (Option.isSome(hooks)) {
        yield* hooks.value.onConnect;
      }
      while (true) {
        const frames = yield* pull;
        for (let i = 0; i < frames.length; i++) {
          yield* processData(frames[i]);
        }
      }
    }).pipe(Effect.scoped,
    // The read loop never succeeds, so the race only succeeds on a ping
    // timeout, after the socket has been cleaned up.
    Effect.raceFirst(pinger.timeout), Effect.andThen(() => connected ? onPingTimeout : Effect.void), Effect.andThen(() => Effect.fail(new Socket.SocketError({
      reason: new Socket.SocketReadError({
        cause: new Error("ping timeout")
      })
    }))));
  }).pipe(Option.isSome(hooks) ? Effect.ensuring(hooks.value.onDisconnect) : identity, Effect.tapCause(cause => {
    const error = Cause.findError(cause);
    const hasError = Result.isSuccess(error);
    const rpcError = new RpcClientError({
      reason: hasError ? error.success.reason : new RpcClientDefect({
        message: "Unknown socket error",
        cause: Cause.squash(cause)
      })
    });
    if (options?.retryTransientErrors && hasError && error.success.reason._tag === "SocketOpenError") {
      return (options.onTransientError?.(rpcError) ?? Effect.void).pipe(Effect.ignoreCause({
        log: true,
        message: "RpcClient onTransientError hook failed"
      }));
    }
    return broadcastError(rpcError);
  }), Effect.retryOrElse(options?.retryPolicy ?? defaultRetryPolicy, error => broadcastError(new RpcClientError({
    reason: error.reason
  }))), Effect.annotateLogs({
    module: "RpcClient",
    method: "makeProtocolSocket"
  }), Effect.forkScoped);
  const write = request => Effect.suspend(() => {
    const encoded = parser.encode(request);
    return encoded === undefined ? Effect.void : Effect.mapError(writer.write(encoded), error => new RpcClientError({
      reason: error.reason
    }));
  });
  return {
    send(clientId, request) {
      if (currentError) {
        return Effect.fail(currentError);
      }
      if (request._tag === "Interrupt") requestClientMap.delete(request.requestId);
      if (request._tag !== "Request") return write(request);
      if (request.discard === true && !supportsControlMessages) {
        return Effect.andThen(write(request), () => writeResponse(clientId, discardAck(request.id)));
      }
      requestClientMap.set(request.id, clientId);
      return Effect.onError(write(request), () => Effect.sync(() => requestClientMap.delete(request.id)));
    },
    supportsAck: true,
    supportsTransferables: false,
    codecFor: serialization.codecFor
  };
}));
const discardAck = requestId => ({
  _tag: "Exit",
  requestId,
  exit: {
    _tag: "Success",
    value: undefined
  }
});
const defaultRetryPolicy = /*#__PURE__*/Schedule.min([/*#__PURE__*/Schedule.exponential(500, 1.5), /*#__PURE__*/Schedule.spaced(5000)]);
const makePinger = /*#__PURE__*/Effect.fnUntraced(function* (writePing, options) {
  const clock = yield* Clock.Clock;
  const interval = options?.pingInterval ?? "5 seconds";
  const timeoutMillis = Duration.toMillis(options?.pingTimeout ?? interval);
  let lastSeen = clock.currentTimeMillisUnsafe();
  let awaitingResponse = false;
  const latch = Latch.makeUnsafe();
  const onFrame = () => {
    lastSeen = clock.currentTimeMillisUnsafe();
    awaitingResponse = false;
  };
  const reset = () => {
    onFrame();
    latch.closeUnsafe();
  };
  yield* Effect.suspend(() => {
    // A late tick must send a ping before it can declare the connection silent.
    // Keep the timeout measured from the last frame, including for custom timeouts.
    if (awaitingResponse && clock.currentTimeMillisUnsafe() - lastSeen > timeoutMillis) return latch.open;
    awaitingResponse = true;
    return writePing;
  }).pipe(Effect.delay(interval), Effect.ignore, Effect.forever, Effect.interruptible, Effect.forkScoped);
  return {
    timeout: latch.await,
    reset,
    onFrame
  };
});
/**
 * Provides a client `Protocol` backed by the current `Socket` and
 * `RpcSerialization` services.
 *
 * **Details**
 *
 * `pingInterval` defaults to 5 seconds. `pingTimeout` defaults to the interval
 * and measures time since the last decoded server frame, not the last pong.
 * The timeout is checked on each ping tick; any decoded frame counts as liveness.
 * No pings are sent when the `RpcSerialization` does not support control
 * messages, such as strict JSON-RPC.
 * `retryPolicy` configures retries after socket errors.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtocolSocket = options => Layer.effect(Protocol)(makeProtocolSocket(options));
/**
 * Creates a client `Protocol` backed by a pool of workers, routing RPC requests
 * to workers and supporting transferable values when the platform does.
 *
 * @stability unstable
 * @category protocols
 * @since 4.0.0
 */
export const makeProtocolWorker = options => Protocol.make(Effect.fnUntraced(function* (writeResponse, clientIds) {
  const worker = yield* Worker.WorkerPlatform;
  const scope = yield* Effect.scope;
  let workerId = 0;
  const initialMessage = yield* Effect.serviceOption(RpcWorker.InitialMessage);
  const hooks = yield* Effect.serviceOption(ConnectionHooks);
  const entries = new Map();
  const broadcast = response => Effect.forEach(clientIds, clientId => writeResponse(clientId, response));
  const acquire = Effect.gen(function* () {
    const id = workerId++;
    const backing = yield* worker.spawn(id);
    yield* backing.run(response => {
      if (response._tag === "Exit") {
        const entry = entries.get(response.requestId);
        if (entry) {
          entries.delete(response.requestId);
          entry.latch.openUnsafe();
          return writeResponse(entry.clientId, response);
        }
      } else if (response._tag === "Defect") {
        for (const [requestId, entry] of entries) {
          entries.delete(requestId);
          entry.latch.openUnsafe();
        }
        return broadcast(response);
      } else if ("requestId" in response) {
        const entry = entries.get(response.requestId);
        if (entry) {
          return writeResponse(entry.clientId, response);
        }
      }
      return broadcast(response);
    }, {
      onSpawn: Option.isSome(initialMessage) ? Effect.flatMap(initialMessage.value, ([value, transfers]) => Effect.orDie(backing.send({
        _tag: "InitialMessage",
        value
      }, transfers))) : undefined
    }).pipe(Effect.tapCause(cause => {
      const requestIdsByClient = new Map();
      for (const [requestId, entry] of entries) {
        if (entry.worker !== backing) continue;
        entries.delete(requestId);
        entry.latch.openUnsafe();
        const requestIds = requestIdsByClient.get(entry.clientId);
        if (requestIds) requestIds.push(requestId);else requestIdsByClient.set(entry.clientId, [requestId]);
      }
      const found = Cause.findError(cause);
      const error = new RpcClientError({
        reason: Result.isSuccess(found) ? found.success.reason : new RpcClientDefect({
          message: "Error in worker",
          cause: Cause.squash(cause)
        })
      });
      return Effect.forEach(requestIdsByClient, ([clientId, requestIds]) => writeResponse(clientId, {
        _tag: "ClientProtocolError",
        error,
        requestIds
      }));
    }), Effect.retry(Schedule.spaced(1000)), Effect.annotateLogs({
      module: "RpcClient",
      method: "makeProtocolWorker"
    }), Effect.interruptible, Effect.forkScoped);
    return backing;
  });
  const pool = "minSize" in options ? yield* Pool.makeWithTTL({
    acquire,
    min: options.minSize,
    max: options.maxSize,
    concurrency: options.concurrency,
    targetUtilization: options.targetUtilization,
    timeToLive: options.timeToLive
  }) : yield* Pool.make({
    acquire,
    size: options.size,
    concurrency: options.concurrency,
    targetUtilization: options.targetUtilization
  });
  yield* Scope.addFinalizer(scope, Effect.sync(() => {
    for (const entry of entries.values()) {
      entry.latch.openUnsafe();
    }
    entries.clear();
  }));
  const send = (clientId, request, transferables) => {
    switch (request._tag) {
      case "Request":
        {
          return Pool.get(pool).pipe(Effect.flatMap(worker => {
            const latch = Latch.makeUnsafe(false);
            entries.set(request.id, {
              clientId,
              worker,
              latch
            });
            // the pool counts a worker as busy until the Exit arrives, so a
            // discarded call is sent without its marker to get the handler Exit
            let message = request;
            if (request.discard === true) {
              const {
                discard: _,
                ...rest
              } = request;
              message = rest;
            }
            return Effect.flatMap(worker.send(message, transferables), () => latch.await);
          }), Effect.scoped, Effect.orDie);
        }
      case "Interrupt":
        {
          const entry = entries.get(request.requestId);
          if (!entry) return Effect.void;
          entries.delete(request.requestId);
          entry.latch.openUnsafe();
          return Effect.orDie(entry.worker.send(request));
        }
      case "Ack":
        {
          const entry = entries.get(request.requestId);
          if (!entry) return Effect.void;
          return Effect.orDie(entry.worker.send(request));
        }
    }
    return Effect.void;
  };
  yield* Effect.scoped(Pool.get(pool));
  if (Option.isSome(hooks)) yield* hooks.value.onConnect;
  return {
    send,
    supportsAck: true,
    supportsTransferables: true,
    // Worker protocols use structured clone, so they do not depend on
    // `RpcSerialization`. A binary worker protocol is a separate protocol.
    codecFor: Schema.toCodecJson
  };
}));
/**
 * Provides a client `Protocol` backed by a worker pool using the current worker
 * platform and spawner services.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtocolWorker = /*#__PURE__*/flow(makeProtocolWorker, /*#__PURE__*/Layer.effect(Protocol));
/**
 * Represents optional client protocol hooks that run when a transport connects
 * and disconnects.
 *
 * **When to use**
 *
 * Use to run setup or cleanup effects when an RPC client transport opens or
 * closes.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class ConnectionHooks extends /*#__PURE__*/Context.Service()("effect/rpc/RpcClient/ConnectionHooks") {}
//# sourceMappingURL=RpcClient.js.map