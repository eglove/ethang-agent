import * as Arr from "../../Array.js";
import * as Cause from "../../Cause.js";
import { Clock } from "../../Clock.js";
import * as Context from "../../Context.js";
import * as Duration from "../../Duration.js";
import * as Effect from "../../Effect.js";
import * as Equal from "../../Equal.js";
import * as Exit from "../../Exit.js";
import * as Fiber from "../../Fiber.js";
import { constVoid, identity } from "../../Function.js";
import { scopeAddFinalizerUnsafe, scopeRemoveFinalizerUnsafe } from "../../internal/effect.js";
import * as Latch from "../../Latch.js";
import * as Metric from "../../Metric.js";
import * as Option from "../../Option.js";
import { CurrentLogAnnotations } from "../../References.js";
import * as RpcServer from "../../rpc/RpcServer.js";
import * as Schedule from "../../Schedule.js";
import * as Schema from "../../Schema.js";
import * as SchemaIssue from "../../SchemaIssue.js";
import * as Scope from "../../Scope.js";
import { AlreadyProcessingMessage, EntityNotAssignedToRunner, MailboxFull, MalformedMessage } from "../ClusterError.js";
import * as ClusterMetrics from "../ClusterMetrics.js";
import { isUninterruptibleForServer, Persisted, WithTransaction } from "../ClusterSchema.js";
import * as ClusterSchema from "../ClusterSchema.js";
import { CurrentAddress, CurrentRunnerAddress, KeepAliveLatch, KeepAliveRpc, Request } from "../Entity.js";
import * as Message from "../Message.js";
import * as MessageStorage from "../MessageStorage.js";
import * as Reply from "../Reply.js";
import { ShardingConfig } from "../ShardingConfig.js";
import * as Snowflake from "../Snowflake.js";
import * as ClusterAbandon from "./clusterAbandon.js";
import { CurrentActivationScope, CurrentRetirementLatch } from "./entityActivation.js";
import { EntityReaper } from "./entityReaper.js";
import { acquireEntity, releaseEntity } from "./interruptors.js";
import { ResourceMap } from "./resourceMap.js";
import { ResourceRef } from "./resourceRef.js";
/**
 * @internal
 */
export const make = /*#__PURE__*/Effect.fnUntraced(function* (entity, buildHandlers, options) {
  const config = yield* ShardingConfig;
  const snowflakeGen = yield* Snowflake.Generator;
  const managerScope = yield* Effect.scope;
  const storageEnabled = options.storage !== MessageStorage.noop;
  const mailboxCapacity = options.mailboxCapacity ?? config.entityMailboxCapacity;
  const mailboxMetrics = options.mailboxMetrics ?? config.entityMailboxMetrics;
  const clock = yield* Clock;
  const context = yield* Effect.context();
  const defectRetryPolicy = options.defectRetryPolicy ? Schedule.concat(options.defectRetryPolicy, defaultRetryPolicy) : defaultRetryPolicy;
  const newRestartStep = Schedule.toStepWithSleep(defectRetryPolicy);
  const entityRpcs = new Map(entity.protocol.requests);
  // The series reads the mailbox size on snapshot, so delivery does no extra work.
  const registerMailboxSize = (address, activeRequests) => Metric.registerUnsafe(Metric.withAttributes(ClusterMetrics.entityMailboxSize, {
    type: entity.type,
    id: address.entityId,
    shard: address.shardId.toString()
  }), context, {
    get: () => ({
      value: BigInt(activeRequests.size)
    }),
    update: constVoid,
    modify: constVoid
  });
  // add internal rpcs
  entityRpcs.set(KeepAliveRpc._tag, KeepAliveRpc);
  const reaper = yield* EntityReaper;
  const maxIdleTime = Duration.toMillis(Duration.fromInputUnsafe(options.maxIdleTime ?? config.entityMaxIdleTime));
  const reapable = Number.isFinite(maxIdleTime);
  const activeServers = new Map();
  // Entities finishing their in-flight requests after removal, which still
  // accept interrupts and acks
  const drainingServers = new Map();
  // Mailboxes of every resident entity, including draining ones. Unlike the
  // server maps it is not keyed by entity id, which can be resident on several
  // shards at once.
  const residentMailboxes = new Set();
  // Registered before the entities resource map, so the series is removed
  // only after every entity has drained on shutdown.
  yield* Effect.acquireRelease(Effect.sync(() => Metric.registerUnsafe(Metric.withAttributes(ClusterMetrics.entityMailboxSizeMax, {
    type: entity.type
  }), context, {
    get: () => {
      let max = 0;
      for (const mailbox of residentMailboxes) {
        if (mailbox.size > max) max = mailbox.size;
      }
      return {
        value: BigInt(max)
      };
    },
    update: constVoid,
    modify: constVoid
  })), registration => Effect.sync(registration.remove));
  const serverCloseLatches = new Set();
  const processedRequestIds = new Set();
  const entities = yield* ResourceMap.make(Effect.fnUntraced(function* (address) {
    if (!options.sharding.hasShardId(address.shardId)) {
      return yield* new EntityNotAssignedToRunner({
        address
      });
    }
    const scope = yield* Effect.scope;
    // Gate the spawn on the runner-wide entity cap. Registering the release
    // must be atomic with taking the slot, otherwise an interrupt in between
    // would leak it.
    yield* Effect.uninterruptible(Effect.suspend(() => options.residency.admitUnsafe() ? Scope.addFinalizer(scope, Effect.sync(options.residency.releaseUnsafe)) : Effect.fail(new MailboxFull({
      address
    }))));
    const endLatch = Latch.makeUnsafe();
    const keepAliveLatch = Latch.makeUnsafe();
    const closeLatches = {
      address,
      closed: Latch.makeUnsafe(),
      force: Latch.makeUnsafe(),
      closing: false
    };
    // Finalizers run in reverse, so the mailbox series and the resident
    // mailbox are removed only after the drain finalizer below has finished.
    const activeRequests = new Map();
    // Drops a request that has left this entity, starting the idle timer when
    // it was the last one.
    const removeActiveRequest = requestId => {
      activeRequests.delete(requestId);
      if (activeRequests.size === 0) {
        state.lastActiveCheck = clock.currentTimeMillisUnsafe();
      }
    };
    let mailboxSeries;
    yield* Scope.addFinalizer(scope, Effect.sync(() => {
      releaseEntity(address);
      mailboxSeries?.remove();
      residentMailboxes.delete(activeRequests);
    }));
    // on shutdown, reset the storage for the entity
    yield* Scope.addFinalizerExit(scope, () => {
      closeLatches.closed.openUnsafe();
      serverCloseLatches.delete(closeLatches);
      return Effect.void;
    });
    const retired = Latch.makeUnsafe();
    const isActive = () => !retired.isOpen();
    // Per-activation restart backoff, reset when a request completes.
    let restartStep;
    const restartDelay = Effect.gen(function* () {
      restartStep ??= yield* newRestartStep;
      yield* restartStep(void 0);
    });
    // An interrupted request is not run again. The server answers the
    // interrupt as it would for a request without a running handler. Each
    // generation receives it at most once, and the flag stays so a later
    // generation still applies it if this one fails first.
    const writeInterrupt = (request, write) => {
      if (request.interruptSentTo === write) return Effect.void;
      request.interruptSentTo = write;
      return write(0, interruptEnvelope(request));
    };
    // Replay previously dispatched requests before admitting new work.
    const replay = Effect.fnUntraced(function* (write) {
      if (!isActive()) return;
      for (const request of activeRequests.values()) {
        if (!request.delivered) continue;
        request.sentExit = false;
        yield* request.interrupted ? writeInterrupt(request, write) : write(0, requestEnvelope(request), requestWriteOptions(request));
      }
    });
    const writeRef = yield* ResourceRef.from(scope, Effect.fnUntraced(function* (handlerScope) {
      let isShuttingDown = false;
      const handlerContext = context.pipe(Context.add(CurrentAddress, address), Context.add(CurrentRunnerAddress, options.runnerAddress), Context.add(KeepAliveLatch, keepAliveLatch), Context.add(CurrentActivationScope, scope), Context.add(CurrentRetirementLatch, retired), Context.add(Scope.Scope, handlerScope), Context.add(CurrentLogAnnotations, {}));
      // Initiate the behavior for the entity
      const handlers = yield* entity.protocol.toHandlers(buildHandlers).pipe(Effect.setContext(handlerContext), Effect.sandbox, Effect.tapError(cause => Effect.logError("Defect building entity handlers", cause)), Effect.retry(defectRetryPolicy));
      const server = yield* RpcServer.makeNoSerialization(entity.protocol, {
        spanAttributes: {
          ...options.spanAttributes,
          "effect.cluster.entity.id": address.entityId
        },
        concurrency: options.concurrency ?? 1,
        disableFatalDefects: options.disableFatalDefects,
        onFromServer(response) {
          switch (response._tag) {
            case "Exit":
              {
                const request = activeRequests.get(Snowflake.Snowflake(response.requestId));
                if (!request) return Effect.void;
                request.sentReply = true;
                request.sentExit = true;
                // Rebuild interrupts are not replies; replacement handlers replay the request.
                if (isShuttingDown && Exit.hasInterrupts(response.exit) && isActive()) {
                  return Effect.void;
                }
                const persisted = storageEnabled && Context.get(request.message.annotations, Persisted);
                if (persisted && Exit.isFailure(response.exit) && Cause.hasInterrupts(response.exit.cause)) {
                  // A durable request interrupted by shutdown, or abandoned
                  // because this owner can no longer serve it, is left for
                  // replay instead of being answered.
                  const abandoned = ClusterAbandon.isCause(response.exit.cause) && (!isActive() || !options.sharding.hasShardId(address.shardId));
                  if (isShuttingDown || request.terminating || abandoned) {
                    removeActiveRequest(Snowflake.Snowflake(response.requestId));
                    return options.storage.unregisterReplyHandler(request.message.envelope.requestId);
                  }
                  // An uninterruptible request ignores the interrupt and runs again.
                  if (isUninterruptibleForServer(request.message.annotations)) {
                    request.sentExit = false;
                    return server.write(0, requestEnvelope(request), requestWriteOptions(request)).pipe(Effect.setContext(handlerContext), Effect.forkIn(handlerScope));
                  }
                }
                // A failed save can abort the request transaction, so a retry
                // could store a success outside it. Save once and let the
                // failed transaction replay the request.
                const write = retryRespond(persisted && request.transaction && Exit.isSuccess(response.exit) ? 0 : 4, Effect.suspend(() => request.message.respond(new Reply.WithExit({
                  requestId: Snowflake.Snowflake(response.requestId),
                  id: snowflakeGen.nextUnsafe(),
                  exit: response.exit
                }))));
                // A runner that lost the shard must not decide the stored
                // result. A rejection is not retried.
                let fenced = false;
                const save = !persisted ? write : Effect.flatMap(options.isShardOwned(address.shardId), owned => {
                  if (owned) return write;
                  fenced = true;
                  return Effect.fail(new EntityNotAssignedToRunner({
                    address
                  }));
                });
                // Leave the request for the shard's owner and let local callers re-route.
                // Release the claim after this fiber exits, since RpcServer drops any
                // redelivery arriving while the request id is still tracked.
                const abandonFenced = Effect.withFiber(fiber => {
                  const requestId = request.message.envelope.requestId;
                  removeActiveRequest(Snowflake.Snowflake(response.requestId));
                  return Effect.logDebug("Abandoning a request whose shard this runner no longer owns").pipe(Effect.andThen(options.storage.unregisterReplyHandler(requestId)), Effect.andThen(Fiber.await(fiber).pipe(Effect.andThen(Effect.ignore(options.storage.resetRequests([requestId]))), Effect.forkIn(managerScope))));
                });
                const complete = Effect.sync(() => {
                  restartStep = undefined;
                  if (storageEnabled) {
                    processedRequestIds.add(request.message.envelope.requestId);
                  }
                  removeActiveRequest(Snowflake.Snowflake(response.requestId));
                });
                // Let callers read the saved reply instead of waiting on a
                // handler that will never be resumed.
                const completeFromStorage = Effect.andThen(complete, options.storage.unregisterReplyHandler(request.message.envelope.requestId));
                const respond = Effect.andThen(save, complete).pipe(Effect.catchTag("EntityNotAssignedToRunner", () => abandonFenced),
                // A save can commit and still fail, e.g. when the COMMIT
                // acknowledgement is lost. Volatile requests skip the lookup:
                // their replies are never stored, and a storage read could
                // stall a custom responder's failure.
                Effect.catchTag("PersistenceError", error => persisted ? Effect.flatMap(hasStoredExit(request.message.envelope.requestId), committed => committed ? completeFromStorage : Effect.fail(error)) : Effect.fail(error)), Effect.orDie);
                const transaction = request.transaction;
                if (!transaction) return respond;
                const exit = response.exit;
                if (!persisted) {
                  if (Exit.isSuccess(exit)) return respond;
                  transaction.settle = () => respond;
                  return Effect.void;
                }
                if (Exit.isSuccess(exit)) {
                  transaction.settle = outcome => {
                    if (Exit.isSuccess(outcome)) return complete;
                    // A rejected save failed the transaction, rolling back the
                    // handler's writes; the request is left for the owner.
                    if (fenced) return abandonFenced;
                    // The commit can succeed despite the error.
                    return Effect.flatMap(hasStoredExit(request.message.envelope.requestId), committed => committed ? completeFromStorage : restartFrom(outcome.cause));
                  };
                  return Effect.orDie(save);
                }
                transaction.settle = outcome =>
                // Transaction wrappers can add defects, but not typed errors; interrupts may be repeated.
                Exit.isSuccess(outcome) || !outcome.cause.reasons.some(reason => Cause.isDieReason(reason) && !exit.cause.reasons.some(r => Cause.isDieReason(r) && r.defect === reason.defect)) ? respond : restartFrom(outcome.cause);
                return Effect.void;
              }
            case "Chunk":
              {
                const request = activeRequests.get(Snowflake.Snowflake(response.requestId));
                if (!request) return Effect.void;
                const sequence = request.sequence;
                request.sequence++;
                if (!request.sentReply) {
                  request.sentReply = true;
                }
                return Effect.orDie(retryRespond(4, Effect.suspend(() => {
                  const reply = new Reply.Chunk({
                    requestId: Snowflake.Snowflake(response.requestId),
                    id: snowflakeGen.nextUnsafe(),
                    sequence,
                    values: response.values
                  });
                  request.lastSentChunk = Option.some(reply);
                  return request.message.respond(reply);
                })));
              }
            case "Defect":
              {
                return restartFrom(Cause.die(response.defect));
              }
            case "ClientEnd":
              {
                return endLatch.open;
              }
          }
        }
      }).pipe(Scope.provide(handlerScope), Effect.setContext(Context.merge(handlerContext, handlers)));
      // Replay if the stored reply cannot be read.
      const hasStoredExit = requestId => options.storage.repliesForUnfiltered([requestId]).pipe(Effect.map(replies => replies.some(reply => reply._tag === "WithExit")), Effect.catchCause(() => Effect.succeed(false)));
      // Do not inherit the failed handler's transaction context.
      const restartFrom = cause => {
        if (!isActive()) return endLatch.open;
        const rebuild = writeRef.rebuildUnsafe({
          from: server.write,
          prepare: replay
        });
        if (!rebuild) return Effect.void;
        return Effect.forkIn(Effect.setContext(restart(cause, rebuild), handlerContext), managerScope);
      };
      yield* Scope.addFinalizer(handlerScope, Effect.sync(() => {
        isShuttingDown = true;
      }));
      return server.write;
    }), address);
    // Forward interrupts remembered after their request was replayed, which
    // the replacement handlers have not seen yet.
    const forwardInterrupts = Effect.suspend(() => {
      const write = writeRef.getUnsafe();
      if (write === undefined) return Effect.void;
      const interrupts = [];
      for (const request of activeRequests.values()) {
        if (request.interrupted) interrupts.push(writeInterrupt(request, write));
      }
      return Effect.all(interrupts, {
        discard: true
      });
    });
    function restart(cause, rebuild) {
      return Effect.logError("Defect in entity, restarting", cause).pipe(Effect.andThen(Effect.ignore(restartDelay)), Effect.flatMap(() => isActive() ? Effect.andThen(rebuild, forwardInterrupts) : endLatch.open), Effect.annotateLogs({
        module: "EntityManager",
        address,
        runner: options.runnerAddress
      }), Effect.catchCause(cause => {
        if (Cause.hasInterruptsOnly(cause)) return Effect.void;
        const retry = isActive() ? writeRef.rebuildUnsafe({
          prepare: replay
        }) : undefined;
        return retry ? restart(cause, retry) : Effect.void;
      }));
    }
    const state = {
      scope,
      address,
      write(clientId, message, writeOptions) {
        return Effect.suspend(() => {
          if (message._tag !== "Request") {
            // Interrupts, acks and EOF reach the handlers even during shutdown.
            const write = writeRef.getUnsafe();
            if (write === undefined && message._tag === "Interrupt") {
              // Waiting could stall the sender indefinitely if every rebuild
              // fails, so remember the interrupt for the next generation.
              // Uninterruptible requests ignore it.
              const request = activeRequests.get(Snowflake.Snowflake(message.requestId));
              if (request && !isUninterruptibleForServer(request.message.annotations)) {
                request.interrupted = true;
              }
              return Effect.void;
            }
            return write ? write(clientId, message, writeOptions) : Effect.flatMap(writeRef.await, write => write(clientId, message, writeOptions));
          }
          if (!isActive()) return Effect.interrupt;
          const write = writeRef.getUnsafe();
          if (write === undefined) {
            return Effect.flatMap(Effect.raceFirst(writeRef.await, retired.await), () => state.write(clientId, message, writeOptions));
          }
          const request = activeRequests.get(Snowflake.Snowflake(message.id));
          if (!request) return Effect.void;
          request.delivered = true;
          return request.interrupted ? writeInterrupt(request, write) : write(clientId, message, writeOptions);
        });
      },
      activeRequests,
      lastActiveCheck: clock.currentTimeMillisUnsafe(),
      keepAliveLatch,
      keepAliveRequestId: undefined
    };
    // During shutdown, signal that no more messages will be processed
    // and wait for the fiber to complete.
    //
    // If the termination timeout is reached, let the server clean itself up
    yield* Scope.addFinalizer(scope, Effect.suspend(() => {
      if (activeServers.get(address.entityId) === state) {
        activeServers.delete(address.entityId);
      }
      closeLatches.closing = true;
      acquireEntity(address);
      retired.openUnsafe();
      drainingServers.set(address.entityId, state);
      return Effect.raceFirst(Effect.gen(function* () {
        for (const [requestId, request] of activeRequests) {
          if (!request.delivered || request.sentExit || !Context.get(request.message.annotations, ClusterSchema.InterruptOnTermination) || isUninterruptibleForServer(request.message.annotations)) continue;
          request.terminating = true;
          yield* state.write(0, {
            _tag: "Interrupt",
            requestId: requestId,
            interruptors: []
          });
        }
        // A handler this drain waits for may be parked on a request the
        // retired entity will never start, such as its own queued request.
        // Release callers before `Eof`, which waits for handler acquisition.
        yield* options.abandonUndelivered(address, requestId => activeRequests.get(requestId)?.delivered === true);
        yield* state.write(0, {
          _tag: "Eof"
        });
      }).pipe(Effect.andThen(endLatch.await),
      // A defect restart that finds the entity retired opens `endLatch`
      // without building handlers, so the writes above may never land.
      Effect.raceFirst(endLatch.await), Effect.timeoutOption(config.entityTerminationTimeout), Effect.interruptible), Effect.interruptible(closeLatches.force.await)).pipe(Effect.ensuring(Effect.sync(() => {
        if (drainingServers.get(address.entityId) === state) {
          drainingServers.delete(address.entityId);
        }
      })));
    }));
    if (!options.sharding.hasShardId(address.shardId)) {
      return yield* new EntityNotAssignedToRunner({
        address
      });
    }
    // Do not make shard interruption wait for an entity that is still building.
    serverCloseLatches.add(closeLatches);
    activeServers.set(address.entityId, state);
    if (reapable) reaper.wakeUnsafe();
    residentMailboxes.add(activeRequests);
    if (mailboxMetrics) {
      mailboxSeries = registerMailboxSize(address, activeRequests);
    }
    return state;
  }, Effect.provideService(CurrentLogAnnotations, {})));
  if (reapable) {
    yield* reaper.register({
      maxIdleTime,
      servers: activeServers,
      entities
    });
  }
  // The series reads the active entity count on snapshot, so an idle runner
  // does no work.
  const entitiesSeries = Metric.registerUnsafe(Metric.withAttributes(ClusterMetrics.entities, {
    type: entity.type
  }), context, {
    get: () => ({
      value: BigInt(activeServers.size)
    }),
    update: constVoid,
    modify: constVoid
  });
  yield* Scope.addFinalizer(managerScope, Effect.sync(entitiesSeries.remove));
  function sendEnvelope(server, message) {
    const entry = server.activeRequests.get(message.envelope.requestId);
    if (!entry) {
      return Effect.void;
    } else if (message.envelope._tag === "AckChunk" && Option.isSome(entry.lastSentChunk) && message.envelope.replyId !== entry.lastSentChunk.value.id) {
      return Effect.void;
    }
    return server.write(0, message.envelope._tag === "AckChunk" ? {
      _tag: "Ack",
      requestId: message.envelope.requestId
    } : {
      _tag: "Interrupt",
      requestId: message.envelope.requestId,
      interruptors: []
    });
  }
  function sendLocal(message) {
    if (message._tag === "IncomingEnvelope") {
      const draining = drainingServers.get(message.envelope.address.entityId);
      if (draining?.activeRequests.has(message.envelope.requestId)) {
        return sendEnvelope(draining, message);
      }
    }
    return Effect.provideService(Effect.suspend(function loop() {
      // Admit in the same step that finds the attached instance, so the
      // reaper cannot detach it in between.
      const server = entities.getUnsafe(message.envelope.address);
      if (server === undefined) {
        return Effect.flatMap(entities.get(message.envelope.address), loop);
      }
      switch (message._tag) {
        case "IncomingRequestLocal":
          {
            // If the request is already running, then we might have more than
            // one sender for the same request. In this case, the other senders
            // should resume from storage only.
            let entry = server.activeRequests.get(message.envelope.requestId);
            if (entry || processedRequestIds.has(message.envelope.requestId)) {
              return Effect.fail(new AlreadyProcessingMessage({
                envelopeId: message.envelope.requestId,
                address: message.envelope.address
              }));
            }
            const rpc = entityRpcs.get(message.envelope.tag);
            if (!storageEnabled && Context.get(message.annotations, Persisted)) {
              return Effect.die("EntityManager.sendLocal: Cannot process a persisted message without MessageStorage");
            }
            // Cluster internal RPCs
            // keep-alive RPC
            if (rpc._tag === KeepAliveRpc._tag) {
              const msg = message;
              const reply = Effect.suspend(() => Effect.orDie(retryRespond(4, msg.respond(new Reply.WithExit({
                requestId: message.envelope.requestId,
                id: snowflakeGen.nextUnsafe(),
                exit: Exit.void
              })))));
              // Redelivery must not acknowledge the request held until the latch opens.
              if (server.keepAliveRequestId === message.envelope.requestId) return Effect.void;
              if (server.keepAliveRequestId !== undefined) return reply;
              server.keepAliveRequestId = message.envelope.requestId;
              // Re-check: the latch may close again before this fiber runs.
              const release = server.keepAliveLatch.whenOpen(Effect.suspend(() => {
                if (!server.keepAliveLatch.isOpen()) return release;
                server.keepAliveRequestId = undefined;
                return reply;
              }));
              return release.pipe(Effect.forkIn(server.scope, {
                startImmediately: true
              }), Effect.asVoid);
            }
            if (mailboxCapacity !== "unbounded" && server.activeRequests.size >= mailboxCapacity) {
              return Effect.fail(new MailboxFull({
                address: message.envelope.address
              }));
            }
            const callerScope = message.callerScope !== undefined && !Context.get(message.annotations, Persisted) && Context.get(message.annotations, ClusterSchema.Uninterruptible) === false ? message.callerScope : undefined;
            if (callerScope?.state._tag === "Closed") {
              return Effect.void;
            }
            entry = {
              rpc,
              message,
              sentReply: false,
              delivered: false,
              sentExit: false,
              lastSentChunk: Option.filter(message.lastSentReply, reply => reply._tag === "Chunk"),
              sequence: Option.match(message.lastSentReply, {
                onNone: () => 0,
                onSome: reply => reply._tag === "Chunk" ? reply.sequence + 1 : 0
              }),
              callerScope
            };
            server.activeRequests.set(message.envelope.requestId, entry);
            if (callerScope !== undefined) {
              // Register cleanup atomically with admission, including requests awaiting delivery.
              scopeAddFinalizerUnsafe(callerScope, {}, () => Effect.sync(() => {
                if (server.activeRequests.delete(message.envelope.requestId) && server.activeRequests.size === 0) {
                  server.lastActiveCheck = clock.currentTimeMillisUnsafe();
                }
              }));
            }
            return server.write(0, requestEnvelope(entry), requestWriteOptions(entry));
          }
        case "IncomingEnvelope":
          {
            return sendEnvelope(server, message);
          }
      }
    }), CurrentLogAnnotations, {});
  }
  // Bind each handler fiber, including replays, before its body runs.
  const bindToCaller = callerScope => effect => Effect.withFiber(fiber => {
    if (callerScope.state._tag === "Closed") return Effect.interrupt;
    const key = {};
    scopeAddFinalizerUnsafe(callerScope, key, () => Effect.sync(() => fiber.interruptUnsafe(fiber.id)));
    return Effect.ensuring(effect, Effect.sync(() => scopeRemoveFinalizerUnsafe(callerScope, key)));
  });
  const requestWriteOptions = entry => {
    const onTransaction = !Context.get(entry.message.annotations, WithTransaction) ? undefined : effect =>
    // Interrupts during commit must not hide the outcome from settle.
    Effect.uninterruptibleMask(restore => {
      const transaction = {};
      entry.transaction = transaction;
      return Effect.onExit(options.storage.withTransaction(restore(effect)), outcome => {
        if (entry.transaction === transaction) entry.transaction = undefined;
        return transaction.settle ? transaction.settle(outcome) : Effect.void;
      });
    });
    const onCaller = entry.callerScope && bindToCaller(entry.callerScope);
    if (!onCaller) return onTransaction && {
      onRequest: onTransaction
    };
    return {
      onRequest: onTransaction ? effect => onCaller(onTransaction(effect)) : onCaller
    };
  };
  const decodeMessage = makeMessageDecode(entityRpcs);
  const runFork = Effect.runForkWith(context);
  return identity({
    interruptShard: (shardId, options) => Effect.suspend(function loop() {
      const fibers = Arr.empty();
      if (options?.force === true) {
        serverCloseLatches.forEach(latches => {
          if (shardId[Equal.symbol](latches.address.shardId)) {
            latches.force.openUnsafe();
          }
        });
      }
      // Look entities up by address: `activeServers` is keyed by entity id,
      // so an entity with the same id on another shard can hide this one.
      serverCloseLatches.forEach(latches => {
        if (shardId[Equal.symbol](latches.address.shardId)) {
          if (!latches.closing) {
            fibers.push(runFork(entities.removeIgnore(latches.address)));
          }
          fibers.push(runFork(latches.closed.await));
        }
      });
      if (fibers.length === 0) return Effect.void;
      return Effect.flatMap(Fiber.joinAll(fibers), loop);
    }),
    isProcessingFor(message, options) {
      if (options?.excludeReplies !== true && options?.excludeCompleted !== true && processedRequestIds.has(message.envelope.requestId)) {
        return true;
      }
      const state = activeServers.get(message.envelope.address.entityId);
      if (!state) return false;
      const request = state.activeRequests.get(message.envelope.requestId);
      if (request === undefined) {
        return false;
      } else if (options?.excludeReplies && request.sentReply) {
        return false;
      } else if (options?.excludeCompleted && request.sentExit) {
        return false;
      }
      return true;
    },
    clearProcessed() {
      processedRequestIds.clear();
    },
    hasServersUnsafe(shardId) {
      for (const {
        address
      } of serverCloseLatches) {
        if (shardId[Equal.symbol](address.shardId)) return true;
      }
      return false;
    },
    isResidentUnsafe: address => entities.hasUnsafe(address),
    residentAddressesUnsafe: () => entities.keysUnsafe(),
    sendLocal,
    send: message => decodeMessage(message).pipe(Effect.matchEffect({
      onFailure: cause => {
        if (message._tag === "IncomingEnvelope") {
          return Effect.die(new MalformedMessage({
            cause
          }));
        }
        return Effect.orDie(message.respond(new Reply.ReplyWithContext({
          reply: new Reply.WithExit({
            id: snowflakeGen.nextUnsafe(),
            requestId: message.envelope.requestId,
            exit: Exit.die(new MalformedMessage({
              cause
            }))
          }),
          rpc: entityRpcs.get(message.envelope.tag),
          context: context
        })));
      },
      onSuccess: decoded => {
        if (decoded._tag === "IncomingEnvelope") {
          return sendLocal(decoded);
        }
        const request = message;
        const rpc = entityRpcs.get(decoded.envelope.tag);
        return sendLocal(new Message.IncomingRequestLocal({
          annotations: Context.get(rpc.annotations, ClusterSchema.Dynamic)(rpc.annotations, decoded.envelope),
          envelope: decoded.envelope,
          lastSentReply: decoded.lastSentReply,
          callerScope: request.callerScope,
          respond: reply => request.respond(new Reply.ReplyWithContext({
            reply,
            rpc,
            context: context
          }))
        }));
      }
    }), Effect.provideContext(context)),
    activeEntityCount: Effect.sync(() => activeServers.size)
  });
});
const defaultRetryPolicy = /*#__PURE__*/Schedule.min([/*#__PURE__*/Schedule.exponential(500, 1.5), /*#__PURE__*/Schedule.spaced("10 seconds")]);
const makeMessageDecode = entityRpcs => {
  const decodeRequest = Effect.fnUntracedEager(function* (message, rpc) {
    const codecFor = message.codecFor;
    const payload = yield* Schema.decodeEffect(codecFor(rpc.payloadSchema))(message.envelope.payload);
    const lastSentReply = Option.isNone(message.lastSentReply) ? message.lastSentReply : Option.some(yield* Schema.decodeEffect(Reply.Reply(rpc, codecFor))(message.lastSentReply.value));
    return {
      _tag: "IncomingRequest",
      envelope: {
        ...message.envelope,
        payload
      },
      lastSentReply
    };
  });
  return message => {
    if (message._tag === "IncomingEnvelope") {
      return Effect.succeed(message);
    }
    const rpc = entityRpcs.get(message.envelope.tag);
    if (!rpc) {
      return Effect.fail(new Schema.SchemaError(new SchemaIssue.InvalidValue({
        message: "Expected a known entity RPC tag"
      })));
    }
    return decodeRequest(message, rpc);
  };
};
const requestEnvelope = entry => ({
  ...entry.message.envelope,
  id: entry.message.envelope.requestId,
  tag: entry.message.envelope.tag,
  payload: new Request({
    ...entry.message.envelope,
    lastSentChunk: entry.lastSentChunk
  })
});
const interruptEnvelope = entry => ({
  _tag: "Interrupt",
  requestId: entry.message.envelope.requestId,
  interruptors: []
});
const retryRespond = (times, effect) => times === 0 ? effect : Effect.catch(effect, () => Effect.delay(retryRespond(times - 1, effect), 200));
//# sourceMappingURL=entityManager.js.map