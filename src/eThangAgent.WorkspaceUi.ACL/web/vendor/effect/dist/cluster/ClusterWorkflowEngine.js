/**
 * The cluster workflow engine runs durable workflows on top of cluster sharding
 * and message storage. It adapts `WorkflowEngine.WorkflowEngine` so workflow
 * executions, activities, deferred completions, resumes, interrupts, and durable
 * clock wakeups are represented as persisted cluster entity messages.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Cause from "../Cause.js";
import * as Context from "../Context.js";
import * as DateTime from "../DateTime.js";
import * as Deferred from "../Deferred.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import * as Fiber from "../Fiber.js";
import * as Headers from "../http/Headers.js";
import * as Latch from "../Latch.js";
import * as Layer from "../Layer.js";
import * as Option from "../Option.js";
import * as PrimaryKey from "../PrimaryKey.js";
import * as RcMap from "../RcMap.js";
import * as Rpc from "../rpc/Rpc.js";
import { ClientAbort } from "../rpc/RpcSchema.js";
import * as Schedule from "../Schedule.js";
import * as Schema from "../Schema.js";
import * as Scope from "../Scope.js";
import * as Semaphore from "../Semaphore.js";
import * as Activity from "../workflow/Activity.js";
import * as DurableClock from "../workflow/DurableClock.js";
import * as DurableDeferred from "../workflow/DurableDeferred.js";
import { RetryingExecution } from "../workflow/internal/retry.js";
import { markScopeAbandoned, reuseOrForkScope } from "../workflow/internal/scope.js";
import * as Workflow from "../workflow/Workflow.js";
import * as WorkflowEngine from "../workflow/WorkflowEngine.js";
import * as ClusterSchema from "./ClusterSchema.js";
import * as DeliverAt from "./DeliverAt.js";
import * as Entity from "./Entity.js";
import * as EntityAddress from "./EntityAddress.js";
import * as EntityId from "./EntityId.js";
import * as EntityType from "./EntityType.js";
import * as Envelope from "./Envelope.js";
import * as ClusterAbandon from "./internal/clusterAbandon.js";
import { CurrentActivationScope, CurrentRetirementLatch } from "./internal/entityActivation.js";
import * as Message from "./Message.js";
import { MessageStorage } from "./MessageStorage.js";
import * as Reply from "./Reply.js";
import * as Sharding from "./Sharding.js";
import * as Snowflake from "./Snowflake.js";
/**
 * Creates a `WorkflowEngine` implementation backed by cluster sharding and
 * message storage.
 *
 * **Details**
 *
 * Workflow executions, activities, deferred completions, resumes, interrupts,
 * and durable clock wakeups are coordinated through persisted cluster entities.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = /*#__PURE__*/Effect.gen(function* () {
  const sharding = yield* Sharding.Sharding;
  const storage = yield* MessageStorage;
  const workflows = new Map();
  const entities = new Map();
  const partialEntities = new Map();
  const ensureEntity = workflow => {
    let entity = entities.get(workflow._tag);
    if (!entity) {
      entity = makeWorkflowEntity(workflow);
      workflows.set(workflow._tag, workflow);
      entities.set(workflow._tag, entity);
    }
    return entity;
  };
  const ensurePartialEntity = workflowName => {
    let entity = partialEntities.get(workflowName);
    if (!entity) {
      entity = makePartialWorkflowEntity(workflowName);
      partialEntities.set(workflowName, entity);
    }
    return entity;
  };
  // Scoped to the waiting caller; `result` holds the handler's last outcome.
  const activities = new Map();
  const deferredState = WorkflowEngine.makeDeferredState();
  // Rebuilds share an activation; overlapping activations have separate results.
  // Weak keys do not retain scopes, but contexts captured by clients, activities,
  // or finalizers can keep a closed scope (and its results) reachable until later.
  const pendingByActivation = new WeakMap();
  // Closes the scopes retained by suspended runs. The latest run already closed
  // its own scope with its real exit, so earlier finalizers observe success and
  // skip superseded compensations. Abandonment releases owner-local resources
  // without running durable finalizers, so the run can replay elsewhere.
  const closeRuns = (state, abandoned) => Effect.suspend(() => {
    const scope = state.scope;
    if (abandoned) {
      markScopeAbandoned(scope);
    }
    state.scope = Scope.makeUnsafe();
    return Scope.close(scope, Exit.void);
  });
  const clients = yield* RcMap.make({
    lookup: Effect.fnUntraced(function* (workflowName) {
      const entity = entities.get(workflowName);
      if (!entity) {
        return yield* Effect.die(`Workflow ${workflowName} not registered`);
      }
      yield* RcMap.invalidate(clientsPartial, workflowName);
      return yield* entity.client;
    }),
    idleTimeToLive: "5 minutes"
  });
  const clientsPartial = yield* RcMap.make({
    lookup: Effect.fnUntraced(function* (workflowName) {
      const entity = entities.get(workflowName) ?? ensurePartialEntity(workflowName);
      return yield* entity.client;
    }),
    idleTimeToLive: "5 minutes"
  });
  const shardGroupFor = (workflow, executionId) => Context.get(workflow.annotations, ClusterSchema.ShardGroup)(executionId);
  const entityAddress = (entityType, executionId, shardGroup) => {
    const entityId = EntityId.make(executionId);
    return EntityAddress.make({
      entityType: EntityType.make(entityType),
      entityId,
      shardId: sharding.getShardId(entityId, shardGroup)
    });
  };
  const entityAddressFor = options => entityAddress(options.entityType, options.executionId, shardGroupFor(options.workflow, options.executionId));
  const sendDiscard = Effect.fnUntraced(function* (options) {
    const payload = options.rpc.payloadSchema.make(options.payload);
    const span = yield* Effect.orDie(Effect.currentSpan);
    const envelope = Envelope.makeRequest({
      requestId: yield* sharding.getSnowflake,
      address: options.address,
      tag: options.rpc._tag,
      payload,
      headers: Headers.empty,
      traceId: span.traceId,
      spanId: span.spanId,
      sampled: span.sampled
    });
    yield* sharding.sendOutgoing(new Message.OutgoingRequest({
      envelope,
      context: Context.empty(),
      lastReceivedReply: Option.none(),
      rpc: options.rpc,
      respond: () => Effect.void,
      annotations: Context.get(options.rpc.annotations, ClusterSchema.Dynamic)(options.rpc.annotations, envelope)
    }), true);
  });
  const requestIdFor = Effect.fnUntraced(function* (options) {
    const address = entityAddressFor(options);
    return yield* storage.requestIdForPrimaryKey({
      address,
      tag: options.tag,
      id: options.id
    });
  });
  const replyForRequestId = Effect.fnUntraced(function* (requestId) {
    const replies = yield* storage.repliesForUnfiltered([requestId]);
    const last = replies[replies.length - 1];
    if (last && last._tag === "WithExit") {
      return Option.some(last);
    }
    return Option.none();
  });
  const requestReply = Effect.fnUntraced(function* (options) {
    const requestId = yield* requestIdFor(options);
    if (Option.isNone(requestId)) {
      return Option.none();
    }
    return yield* replyForRequestId(requestId.value);
  });
  const runReply = (workflow, executionId) => requestReply({
    workflow,
    entityType: `Workflow/${workflow._tag}`,
    executionId,
    tag: "run",
    id: ""
  });
  const resetActivityAttempt = Effect.fnUntraced(function* (options) {
    const requestId = yield* requestIdFor({
      workflow: options.workflow,
      entityType: `Workflow/${options.workflow._tag}`,
      executionId: options.executionId,
      tag: "activity",
      id: activityPrimaryKey(options.activity.name, options.attempt)
    });
    if (Option.isNone(requestId)) return;
    // Reset only the Suspended reply this runner saw. If another runner has
    // stored a newer reply, storage skips the reset and the caller reads it.
    const reply = yield* replyForRequestId(requestId.value);
    if (Option.isNone(reply) || !isSuspendedReply(reply.value)) return;
    yield* sharding.reset(requestId.value, {
      expectedReplyId: Snowflake.Snowflake(reply.value.id)
    });
  }, Effect.retry({
    times: 3,
    schedule: Schedule.exponential(250)
  }), Effect.orDie);
  const clearClock = Effect.fnUntraced(function* (options) {
    yield* storage.clearAddress(entityAddressFor({
      ...options,
      entityType: ClockEntity.type
    }));
  });
  const resume = Effect.fnUntraced(function* (workflow, executionId, mode) {
    const maybeReply = yield* runReply(workflow, executionId);
    const maybeSuspended = Option.filter(maybeReply, isSuspendedReply);
    if (Option.isNone(maybeSuspended)) return;
    // Replies without `failed` retain automatic wakes for compatibility.
    if (mode === "automatic" && isFailedReply(maybeSuspended.value)) return;
    if (!(yield* sharding.reset(Snowflake.Snowflake(maybeSuspended.value.requestId), {
      expectedReplyId: Snowflake.Snowflake(maybeSuspended.value.id)
    }))) {
      return yield* Effect.fail(new Error("Failed to reset workflow run"));
    }
    yield* sharding.pollStorage;
  });
  // Activations load a persisted interrupt when they start, so the per-call
  // check reads only memory.
  const interruptPending = instance => Effect.map(Effect.serviceOption(CurrentActivationScope), activation => {
    const pending = Option.isSome(activation) ? pendingByActivation.get(activation.value) : undefined;
    return pending?.workflowName === instance.workflow._tag && pending.executionId === instance.executionId && pending.results.has(InterruptSignal.name);
  });
  const sendResumeParent = Effect.fnUntraced(function* (parent, child) {
    // Parents saved before `shardGroup` existed, or in the default group, omit it.
    const workflow = workflows.get(parent.workflowName);
    const address = entityAddress(`Workflow/${parent.workflowName}`, parent.executionId, parent.shardGroup ?? (workflow ? shardGroupFor(workflow, parent.executionId) : "default"));
    const requestId = yield* storage.requestIdForPrimaryKey({
      address,
      tag: "resume",
      id: child.executionId
    });
    if (Option.isNone(requestId)) {
      return yield* sendDiscard({
        rpc: ResumeRpc,
        address,
        payload: {
          childExecutionId: child.executionId,
          childWorkflowName: child.workflowName,
          childShardGroup: child.shardGroup
        }
      });
    }
    const reply = yield* replyForRequestId(requestId.value);
    if (Option.isNone(reply)) return;
    yield* sharding.reset(requestId.value, {
      expectedReplyId: Snowflake.Snowflake(reply.value.id)
    });
  });
  // Older wakes do not name the child's workflow and proceed immediately.
  // While the child's result is unsettled, schedule a delayed follow-up wake
  // and release this request so the parent's mailbox stays open.
  const childResultReady = (workflow, address, executionId, payload, retired) => {
    if (payload.childWorkflowName === undefined || payload.childExecutionId === undefined) {
      return Effect.succeed(true);
    }
    const childExecutionId = payload.childExecutionId;
    const childWorkflowName = payload.childWorkflowName;
    const childAddress = entityAddress(`Workflow/${childWorkflowName}`, childExecutionId, payload.childShardGroup ?? "default");
    const check = Effect.interruptible(Effect.gen(function* () {
      const requestId = yield* storage.requestIdForPrimaryKey({
        address: childAddress,
        tag: "run",
        id: ""
      });
      if (Option.isNone(requestId)) return true;
      if (isRunSettled(yield* replyForRequestId(requestId.value))) return true;
      if (isRunSettled(yield* runReply(workflow, executionId))) return false;
      let attempt = (payload.attempt ?? 0) + 1;
      while (true) {
        const id = `${childExecutionId}:${attempt}`;
        const existing = yield* storage.requestIdForPrimaryKey({
          address,
          tag: "resume",
          id
        });
        if (Option.isNone(existing)) break;
        if (Option.isNone(yield* replyForRequestId(existing.value))) return false;
        attempt++;
      }
      const now = yield* DateTime.now;
      const delay = Math.min(Math.ceil(200 * 1.5 ** (attempt - 1)), 60_000);
      yield* sendDiscard({
        rpc: ResumeRpc,
        address,
        payload: {
          childExecutionId,
          childWorkflowName,
          childShardGroup: payload.childShardGroup,
          deliverAt: DateTime.mapEpochMillis(DateTime.addDuration(now, Duration.millis(delay)), Math.ceil),
          attempt
        }
      });
      return false;
    }).pipe(Effect.retry(retryPolicy), Effect.orDie));
    if (!retired) return check;
    return Effect.flatMap(Effect.raceFirst(Effect.as(Effect.interruptible(retired.await), Option.none()), Effect.map(check, Option.some)), Option.match({
      onNone: () => ClusterAbandon.interrupt,
      onSome: Effect.succeed
    }));
  };
  // Subscribe to the run's next reply before reading storage, so a reply
  // cannot fall between the read and the subscription. Returns `true` when the
  // stored reply already settles the wait, `false` when a new reply arrived.
  const awaitRunReply = Effect.fnUntraced(function* (workflow, request, isSettled) {
    const waiter = yield* storage.registerReplyHandler(new Message.OutgoingRequest({
      envelope: request,
      context: Context.empty(),
      rpc: ensureEntity(workflow).protocol.requests.get("run"),
      lastReceivedReply: Option.none(),
      respond: () => Effect.void,
      annotations: Context.empty()
    })).pipe(Effect.forkScoped({
      startImmediately: true
    }));
    const reply = yield* replyForRequestId(request.requestId);
    if (Option.isSome(reply) && isSettled(reply.value)) return true;
    yield* Fiber.join(waiter);
    return false;
  }, Effect.scoped);
  // A child or deferred may complete while a run is still unwinding. Wait for
  // the run's reply so the wake cannot fall between the run's last read and
  // its suspended reply.
  const waitForRunReply = (workflow, request) => awaitRunReply(workflow, request, () => true).pipe(Effect.asVoid, Effect.catchTag("EntityNotAssignedToRunner", () => ClusterAbandon.interrupt), Effect.catchCause(cause => ClusterAbandon.isCause(cause) ? ClusterAbandon.interrupt : Effect.failCause(cause)));
  // Wake an external caller once its run publishes a reply other than
  // `Suspended`. Replies are only observed on the runner that saves them, so
  // callers on other runners, and any failure here, leave delivery to the
  // caller's retry schedule.
  const awaitComplete = Effect.fnUntraced(function* (workflow, executionId) {
    const address = entityAddressFor({
      workflow,
      entityType: `Workflow/${workflow._tag}`,
      executionId
    });
    if (!sharding.hasShardId(address.shardId)) return yield* Effect.never;
    const requestId = yield* storage.requestIdForPrimaryKey({
      address,
      tag: "run",
      id: ""
    });
    if (Option.isNone(requestId)) return yield* Effect.never;
    const request = Envelope.makeRequest({
      requestId: requestId.value,
      address,
      tag: "run",
      payload: {},
      headers: Headers.empty
    });
    // A replay that suspends again re-arms the wait, so it does not spend a
    // step of the caller's retry schedule.
    let settled = false;
    while (!settled) {
      settled = yield* awaitRunReply(workflow, request, reply => !isSuspendedReply(reply));
    }
  }, Effect.catchCause(() => Effect.never));
  const interrupt = Effect.fnUntraced(function* (workflow, executionId) {
    ensureEntity(workflow);
    const requestId = yield* requestIdFor({
      workflow,
      entityType: `Workflow/${workflow._tag}`,
      executionId,
      tag: "run",
      id: ""
    });
    if (Option.isNone(requestId)) {
      return Option.none();
    }
    const reply = yield* replyForRequestId(requestId.value);
    if (isRunSettled(reply)) {
      return Option.none();
    }
    yield* engine.deferredDone(InterruptSignal, {
      workflowName: workflow._tag,
      executionId,
      deferredName: InterruptSignal.name,
      exit: Exit.void
    });
    return requestId;
  }, retryPersistenceBounded);
  const engine = WorkflowEngine.makeUnsafe({
    register: (workflow, execute) => Effect.suspend(() => {
      const existing = workflows.get(workflow._tag);
      const registration = sharding.registerEntity(ensureEntity(workflow), Effect.gen(function* () {
        const address = yield* Entity.CurrentAddress;
        const executionId = address.entityId;
        const activation = yield* CurrentActivationScope;
        const self = {
          workflowName: workflow._tag,
          executionId,
          ...(address.shardId.group === "default" ? undefined : {
            shardGroup: address.shardId.group
          })
        };
        let pending = pendingByActivation.get(activation);
        if (!pending) {
          const results = new Map();
          // A new owner must see an interrupt persisted before it took over.
          // Publish the cache only once loaded, so a retried build repeats
          // a failed lookup.
          const interrupt = yield* Effect.orDie(requestReply({
            workflow,
            entityType: `Workflow/${workflow._tag}`,
            executionId,
            tag: "deferred",
            id: InterruptSignal.name
          }));
          if (Option.isSome(interrupt)) {
            const decoded = decodeDeferredWithExit(interrupt.value);
            results.set(InterruptSignal.name, decoded.exit._tag === "Success" ? decoded.exit.value : decoded.exit);
          }
          const retired = Option.getOrUndefined(yield* Effect.serviceOption(CurrentRetirementLatch));
          pending = {
            workflowName: workflow._tag,
            executionId,
            results,
            scope: Scope.makeUnsafe(),
            retired,
            idle: Latch.makeUnsafe(true),
            executing: 0
          };
          yield* Scope.addFinalizer(activation, closeRuns(pending, true));
          pendingByActivation.set(activation, pending);
        }
        // Retain awaited names through reply persistence, including suspension.
        // Replays reuse the request id but track a fresh set of awaits.
        let currentRun;
        // Concurrent automatic wakes share one wait for the current run to
        // publish its reply. Explicit wakes cannot be dropped, because an
        // automatic wake skips the reset of a failure suspension, so they
        // wait outside the gate. Operator resume does not use the gate.
        const resumeGate = Semaphore.makeUnsafe(1);
        const waitForCurrentRunReply = Effect.suspend(() => currentRun ? waitForRunReply(workflow, currentRun.request) : Effect.void);
        const resumeCurrentRun = mode => ensureSuccess(mode === "explicit" ? Effect.andThen(waitForCurrentRunReply, resume(workflow, executionId, mode)) : resumeGate.withPermitsIfAvailable(1)(waitForCurrentRunReply).pipe(
        // Release the gate before reset can start another run, so later
        // completions can wake that replay.
        Effect.flatMap(waited => Option.isSome(waited) ? resume(workflow, executionId, mode) : Effect.void)));
        // An asynchronous reply releases the RPC concurrency permit while
        // the effect waits; the pending request still occupies mailbox capacity.
        // The activation owns the fiber so it survives handler rebuilds,
        // but activation shutdown still interrupts it for durable redelivery.
        const forkReply = effect => {
          const reply = Deferred.makeUnsafe();
          return effect.pipe(Deferred.into(reply), Effect.forkIn(activation, {
            startImmediately: true
          }), Effect.as(reply));
        };
        return {
          run: request => {
            // A superseded instance retained by a finalizer no longer needs its wait sets.
            currentRun?.instance.awaitedDeferreds.clear();
            currentRun?.instance.completedDeferreds.clear();
            const instance = WorkflowEngine.WorkflowInstance.initial(workflow, executionId, {
              scope: reuseOrForkScope(currentRun?.instance.scope, pending.scope)
            });
            const current = {
              request,
              instance,
              activityAwaits: new Map(),
              completing: false
            };
            currentRun = current;
            const parent = request.payload[payloadParentKey];
            return execute(workflow.payloadSchema.make(request.payload), executionId).pipe(Effect.onExit(exit => {
              const suspendOnFailure = Context.get(workflow.annotations, Workflow.SuspendOnFailure);
              // An annotated cluster abandonment means this owner can no
              // longer finish the run. Do not resume the parent, but
              // still allow a pending durable interrupt to take effect.
              instance.abandoned ||= exit._tag === "Failure" && ClusterAbandon.isCause(exit.cause);
              if (instance.abandoned) {
                instance.suspended = false;
              }
              // Abandoned runs never wake parents; another owner replays them.
              const resumeParent = instance.abandoned ? Effect.void : ensureSuccess(Effect.gen(function* () {
                current.completing = true;
                const parents = (yield* storage.requestsForAddress({
                  address,
                  tag: "parent"
                })).map(registration => registration.payload);
                // Registrations are unique by parent; only an older caller's payload parent can repeat one.
                if (parent && !parent.detached && !parents.some(ref => sameParent(ref, parent))) {
                  parents.push(parent);
                }
                for (const ref of parents) {
                  yield* sendResumeParent(ref, self);
                }
              }));
              if (!instance.suspended && !instance.abandoned && !(suspendOnFailure && exit._tag === "Failure")) {
                if (exit._tag === "Success" || !Cause.hasInterruptsOnly(exit.cause)) {
                  return resumeParent;
                }
                // `interruptUnsafe` cuts the run off without a result and
                // its replay applies the interrupt. Retain the scope like a
                // suspended run, so `closeRuns` supersedes it and only the
                // final run's compensations observe the interrupt.
                return engine.deferredResult(InterruptSignal).pipe(Effect.flatMap(maybeExit => {
                  if (Option.isNone(maybeExit)) {
                    return resumeParent;
                  }
                  instance.suspended = true;
                  return Effect.void;
                }), Effect.orDie);
              }
              return engine.deferredResult(InterruptSignal).pipe(Effect.flatMap(maybeExit => {
                if (Option.isNone(maybeExit)) {
                  return Effect.void;
                }
                instance.suspended = false;
                instance.interrupted = true;
                // The interrupt completes the run, so wake the parent
                // to observe it.
                return Effect.ignore(clearClock({
                  workflow,
                  executionId
                })).pipe(Effect.andThen(resumeParent), Effect.andThen(Effect.withFiber(fiber => Effect.interruptible(Fiber.interrupt(fiber)))));
              }), Effect.orDie);
            }),
            // Deferred wakes interrupt only the body, so `intoResult` still reports `Suspended`.
            effect => deferredState.trackRun(instance, effect), Workflow.intoResult, Effect.onExit(exit => Exit.isSuccess(exit) && exit.value._tag === "Suspended" ? Effect.void : closeRuns(pending, instance.abandoned)), Effect.provideService(WorkflowEngine.WorkflowInstance, instance),
            // Request middleware and local callers may carry another entity's context.
            Effect.provideService(CurrentActivationScope, activation));
          },
          activity(request) {
            const payload = request.payload;
            const activityId = activityRegistrationKey(executionId, payload.name, payload.attempt);
            const instance = WorkflowEngine.WorkflowInstance.initial(workflow, executionId, {
              awaitedDeferreds: currentRun?.activityAwaits
            });
            const entry = activities.get(activityId);
            if (!entry) {
              // Replay may never register a losing race activity. Answer it
              // without waiting; a later registration can reset this reply.
              return Effect.succeed(new Workflow.Suspended({})).pipe(Rpc.wrap({
                fork: true
              }));
            }
            // The request is redelivered when its reply could not be saved.
            // A transaction rolled the activity back, so it runs again.
            if (entry.result && !payload.withTransaction) {
              return Effect.succeed(entry.result).pipe(Rpc.wrap({
                fork: true
              }));
            }
            const context = entry.context.pipe(Context.add(WorkflowEngine.WorkflowInstance, instance), Context.add(CurrentActivationScope, activation), Context.add(Activity.CurrentAttempt, payload.attempt));
            pending.executing++;
            pending.idle.closeUnsafe();
            return entry.activity.executeEncoded.pipe(Effect.provideContext(context), Workflow.intoResult, Effect.provideService(RetryingExecution, Context.get(entry.context, RetryingExecution)), Effect.tap(result => Effect.sync(() => {
              entry.result = result;
            })), Effect.catchCause(cause => {
              // we only want to store interrupts as suspends when the
              // client requested it
              const suspend = cause.reasons.some(f => f._tag === "Interrupt" && f.annotations.has(ClientAbort.key));
              return suspend ? Effect.succeed(new Workflow.Suspended({})) : Effect.failCause(cause);
            }), Effect.ensuring(Effect.sync(() => {
              if (--pending.executing === 0) pending.idle.openUnsafe();
            })), Effect.provideService(WorkflowEngine.WorkflowInstance, instance), Effect.provideService(Activity.CurrentAttempt, payload.attempt), Rpc.wrap({
              fork: true,
              uninterruptible: true
            }));
          },
          deferred: request => {
            const payload = request.payload;
            pending.results.set(payload.name, payload.exit);
            const mode = payload.name === InterruptSignal.name ? "explicit" : "automatic";
            // Await registers before reading the cache. If this run has not
            // registered yet, a later await will see the result just stored.
            // Check when the wake runs and skip preemption too: interrupting
            // a later await would require waiting for its reply before reset.
            // A run completing its own deferred also reads it from the cache
            // when it awaits later, unless an activity is already parked on it.
            // A run only reads InterruptSignal while suspending, so an interrupt
            // always waits for the current run's reply before it resets the run.
            const wake = Effect.suspend(() => currentRun && mode === "automatic" && !currentRun.instance.awaitedDeferreds.has(payload.name) ? currentRun.activityAwaits.has(payload.name)
            // Hold an activity wake until the run has published its reply.
            ? resumeCurrentRun(mode) : currentRun.instance.completedDeferreds.has(payload.name) ? Effect.void : ensureSuccess(resume(workflow, executionId, mode)) : deferredState.deferredDone(executionId, payload.name).pipe(Effect.andThen(resumeCurrentRun(mode))));
            return forkReply(Effect.as(wake, payload.exit));
          },
          // A child sends its wake before its result is saved; defer the
          // wake if the result is not stored yet so replay sees it without
          // holding the parent's mailbox.
          resume: request => Effect.flatMap(childResultReady(workflow, address, executionId, request.payload, pending.retired), ready => ready ? resumeCurrentRun("automatic") : Effect.void).pipe(Rpc.wrap({
            fork: true,
            uninterruptible: true
          })),
          parent: request => {
            const ref = request.payload;
            // The exiting run may have listed parents before this
            // registration; wait for its reply, then wake.
            if (currentRun?.completing) {
              return forkReply(ensureSuccess(Effect.andThen(waitForRunReply(workflow, currentRun.request), sendResumeParent(ref, self))));
            }
            return Effect.gen(function* () {
              if (isRunSettled(yield* retryPersistence(runReply(workflow, executionId)))) {
                yield* ensureSuccess(sendResumeParent(ref, self));
              }
            }).pipe(Rpc.wrap({
              fork: true
            }));
          }
        };
      }),
      // Alongside the run, let deferred and `parent` handlers briefly acquire a
      // permit to fork their wake and return an asynchronous reply.
      {
        concurrency: 2,
        maxIdleTime: entityMaxIdleTime
      });
      if (existing === undefined || existing === workflow) return registration;
      return Effect.logWarning(`Workflow "${workflow._tag}" is already registered with payload shape ${payloadShape(existing)}; ignoring duplicate definition with payload shape ${payloadShape(workflow)}`).pipe(Effect.andThen(registration));
    }),
    execute: (workflow, {
      detached,
      discard,
      executionId,
      parent,
      payload
    }) => {
      ensureEntity(workflow);
      return RcMap.get(clients, workflow._tag).pipe(Effect.flatMap(make => {
        const client = make(executionId);
        // The shard group lets a runner without the parent's workflow address its wake.
        const shardGroup = parent && !detached ? shardGroupFor(parent.workflow, parent.executionId) : "default";
        const ref = parent && {
          workflowName: parent.workflow._tag,
          executionId: parent.executionId,
          ...(shardGroup === "default" ? undefined : {
            shardGroup
          })
        };
        const run = client.run(ref ? {
          ...payload,
          // A detached child keeps its parent for observability only.
          [payloadParentKey]: detached ? {
            ...ref,
            detached: true
          } : ref
        } : payload, {
          discard
        });
        if (!ref || detached || sameParent(ref, {
          workflowName: workflow._tag,
          executionId
        })) {
          return run;
        }
        // Discarded, so an open transaction or an older runner cannot block it.
        const register = Effect.flatMap(runReply(workflow, executionId), reply => isRunSettled(reply) ? Effect.void : client.parent(ref, {
          discard: true
        }));
        return Effect.andThen(register, run);
      }),
      // A failed save inside a workflow would be stored as its result. Top-level
      // calls still fail, so their callers are not blocked during an outage.
      parent ? retryPersistence : Effect.orDie, Effect.scoped);
    },
    poll: Effect.fnUntraced(function* (workflow, executionId) {
      const entity = ensureEntity(workflow);
      const exitSchema = Schema.toCodecJson(Rpc.exitSchema(entity.protocol.requests.get("run")));
      const reply = yield* runReply(workflow, executionId);
      if (Option.isNone(reply)) return Option.none();
      const exit = yield* Schema.decodeUnknownEffect(exitSchema)(reply.value.exit);
      return Option.some(yield* exit);
    }, Effect.orDie),
    interrupt: (workflow, executionId) => Effect.asVoid(interrupt(workflow, executionId)),
    interruptUnsafe: Effect.fnUntraced(function* (workflow, executionId) {
      const requestId = yield* interrupt(workflow, executionId);
      if (Option.isNone(requestId)) return;
      const entity = ensureEntity(workflow);
      const runRpc = entity.protocol.requests.get("run");
      yield* Effect.orDie(sharding.sendOutgoing(new Message.OutgoingEnvelope({
        rpc: runRpc,
        envelope: new Envelope.Interrupt({
          id: yield* sharding.getSnowflake,
          address: entityAddressFor({
            workflow,
            entityType: `Workflow/${workflow._tag}`,
            executionId
          }),
          requestId: requestId.value
        })
      }), false));
    }),
    resume: (workflow, executionId) => ensureSuccess(resume(workflow, executionId, "explicit")),
    awaitComplete,
    activityExecute: Effect.fnUntraced(function* (activity, attempt) {
      const services = yield* Effect.context();
      const instance = Context.get(services, WorkflowEngine.WorkflowInstance);
      yield* Effect.annotateCurrentSpan("executionId", instance.executionId);
      const activityId = activityRegistrationKey(instance.executionId, activity.name, attempt);
      // A pending interrupt replays only to rebuild compensations, so it must
      // not run new activities. Finalizers run once `interrupted` is set.
      if (!instance.interrupted && (yield* interruptPending(instance))) {
        const reply = yield* retryPersistence(requestReply({
          workflow: instance.workflow,
          entityType: `Workflow/${instance.workflow._tag}`,
          executionId: instance.executionId,
          tag: "activity",
          id: activityPrimaryKey(activity.name, attempt)
        }));
        // Suspend so `onExit` applies the interrupt to the run.
        if (Option.isNone(reply) || isSuspendedReply(reply.value)) {
          return new Workflow.Suspended({});
        }
      }
      const client = (yield* RcMap.get(clientsPartial, instance.workflow._tag))(instance.executionId);
      const entry = yield* Effect.acquireRelease(Effect.sync(() => {
        const entry = {
          activity,
          context: services
        };
        activities.set(activityId, entry);
        return entry;
      }), entry => Effect.sync(() => {
        if (activities.get(activityId) === entry) activities.delete(activityId);
      }));
      const activation = yield* Effect.serviceOption(CurrentActivationScope);
      const pending = Option.isSome(activation) ? pendingByActivation.get(activation.value) : undefined;
      const handoff = pending?.retired && pending.workflowName === instance.workflow._tag && pending.executionId === instance.executionId ? Effect.andThen(pending.retired.await, Effect.as(pending.idle.await, Option.none())) : Effect.never;
      while (true) {
        const maybeResult = yield* retryPersistence(client.activity({
          name: activity.name,
          attempt,
          withTransaction: Context.get(activity.annotations, ClusterSchema.WithTransaction)
        })).pipe(Effect.asSome, Effect.raceFirst(handoff));
        // The retired entity will not run this activity. Leave the run for
        // the next owner, which replays it and reads the saved results.
        if (Option.isNone(maybeResult)) return yield* ClusterAbandon.interrupt;
        const result = maybeResult.value;
        // If the activity has suspended and did not execute, we need to resume
        // it by resetting the attempt and re-executing.
        if (result._tag === "Suspended" && activities.get(activityId) === entry && entry.result?._tag !== "Suspended") {
          yield* resetActivityAttempt({
            workflow: instance.workflow,
            executionId: instance.executionId,
            activity,
            attempt
          });
          continue;
        }
        return result;
      }
    }, Effect.scoped),
    deferredResult: deferred => WorkflowEngine.WorkflowInstance.pipe(Effect.flatMap(Effect.fnUntraced(function* (instance) {
      const activation = yield* Effect.serviceOption(CurrentActivationScope);
      const pending = Option.isSome(activation) ? pendingByActivation.get(activation.value) : undefined;
      // Captured contexts can cross workflow boundaries. Never use another
      // execution's completion, even if its deferred has the same name.
      const exit = pending?.workflowName === instance.workflow._tag && pending.executionId === instance.executionId ? pending.results.get(deferred.name) : undefined;
      if (exit) {
        return Option.some(exit);
      }
      const requestId = yield* requestIdFor({
        workflow: instance.workflow,
        entityType: `Workflow/${instance.workflow._tag}`,
        executionId: instance.executionId,
        tag: "deferred",
        id: deferred.name
      });
      if (Option.isNone(requestId)) {
        return Option.none();
      }
      const reply = yield* replyForRequestId(requestId.value);
      if (Option.isSome(reply)) {
        return Option.some(deferredReplyExit(reply.value));
      }
      // The first completion saved under the deferred name wins, so a
      // request the owner has not processed yet already holds the result.
      const [request] = yield* storage.unprocessedMessagesById([requestId.value]);
      if (request?.envelope._tag === "Request") {
        return Option.some(decodeDeferredPayload(request.envelope.payload).exit);
      }
      // It was processed after the first read, so its reply is stored now.
      return Option.map(yield* replyForRequestId(requestId.value), deferredReplyExit);
    })),
    // Uninterruptible exit cleanup reads the interrupt signal, so bound its retries.
    deferred.name === InterruptSignal.name ? retryPersistenceBounded : retryPersistence),
    deferredDone: Effect.fnUntraced(function* ({
      deferredName,
      executionId,
      exit,
      workflowName
    }) {
      const instance = yield* Effect.serviceOption(WorkflowEngine.WorkflowInstance);
      // Activities run with their own instance, so their completions still
      // wake a run that suspended before reaching the await. An interrupt
      // must wake the run even when it signals itself.
      if (Option.isSome(instance) && instance.value.executionId === executionId && deferredName !== InterruptSignal.name) {
        instance.value.completedDeferreds.add(deferredName);
      }
      const workflow = workflows.get(workflowName);
      if (workflow) {
        return yield* retryPersistence(sendDiscard({
          rpc: DeferredRpc,
          address: entityAddressFor({
            workflow,
            entityType: `Workflow/${workflowName}`,
            executionId
          }),
          payload: {
            name: deferredName,
            exit
          }
        }));
      }
      const client = yield* RcMap.get(clientsPartial, workflowName);
      return yield* retryPersistence(client(executionId).deferred({
        name: deferredName,
        exit
      }, {
        discard: true
      }));
    }, Effect.scoped),
    scheduleClock(workflow, options) {
      // Compute the deadline once, so a retried save keeps the original wake-up.
      return Effect.flatMap(DateTime.now, now => retryPersistence(sendDiscard({
        rpc: ClockRpc,
        address: entityAddressFor({
          workflow,
          entityType: ClockEntity.type,
          executionId: options.executionId
        }),
        payload: {
          name: options.clock.name,
          workflowName: workflow._tag,
          wakeUp: DateTime.mapEpochMillis(DateTime.addDuration(now, options.clock.duration), Math.ceil)
        }
      })));
    }
  });
  return engine;
});
const retryPolicy = /*#__PURE__*/Schedule.min([/*#__PURE__*/Schedule.exponential(200, 1.5), /*#__PURE__*/Schedule.spaced("1 minute")]);
// A transient storage failure must not become the workflow result. Activity,
// clock, deferred and child run requests are saved under a primary key, so a
// retry after a lost acknowledgement is deduplicated instead of stored twice.
const retryPersistence = effect => effect.pipe(Effect.retry({
  schedule: retryPolicy,
  while: e => e._tag === "PersistenceError"
}), Effect.orDie);
const retryPersistenceBounded = effect => effect.pipe(Effect.retry({
  times: 3,
  schedule: Schedule.exponential(250),
  while: e => e._tag === "PersistenceError"
}), Effect.orDie);
// A cluster abandonment means this owner can no longer complete the effect, so
// retrying it would only wait on a retired run. Re-raise it as an annotated
// interrupt, so the activation can unwind and its shard can be released.
const ensureSuccess = effect => effect.pipe(Effect.sandbox, Effect.retry({
  schedule: retryPolicy,
  while: cause => !ClusterAbandon.isCause(cause)
}), Effect.catchIf(ClusterAbandon.isCause, () => ClusterAbandon.interrupt), Effect.orDie);
const AnyOrVoid = /*#__PURE__*/Schema.Union([Schema.Undefined, Schema.Any]);
const ExitUnknown = /*#__PURE__*/Schema.Exit(AnyOrVoid, AnyOrVoid, Schema.Any);
const ActivityRpc = /*#__PURE__*/Rpc.make("activity", {
  payload: {
    name: Schema.String,
    attempt: Schema.Int,
    withTransaction: Schema.Boolean.pipe(Schema.withDecodingDefault(Effect.succeed(false)))
  },
  primaryKey: ({
    attempt,
    name
  }) => activityPrimaryKey(name, attempt),
  success: Workflow.Result({
    success: AnyOrVoid,
    error: AnyOrVoid
  })
}).annotate(ClusterSchema.Persisted, true).annotate(ClusterSchema.Dynamic, (annotations, request) => request.payload.withTransaction ? Context.add(annotations, ClusterSchema.WithTransaction, true) : annotations);
const DeferredRpc = /*#__PURE__*/Rpc.make("deferred", {
  payload: {
    name: Schema.String,
    exit: ExitUnknown
  },
  primaryKey: ({
    name
  }) => name,
  success: ExitUnknown
}).annotate(ClusterSchema.Persisted, true).annotate(ClusterSchema.Uninterruptible, true);
const isSuspendedReply = reply => reply.exit._tag === "Success" && reply.exit.value._tag === "Suspended";
const isRunSettled = reply => Option.isSome(reply) && !isSuspendedReply(reply.value);
const isFailedReply = reply => reply.exit._tag === "Success" && reply.exit.value._tag === "Suspended" && reply.exit.value.failed === true;
const decodeDeferredWithExit = /*#__PURE__*/Schema.decodeSync(/*#__PURE__*/Schema.toCodecJson(/*#__PURE__*/Reply.WithExit.schema(DeferredRpc)));
const decodeDeferredPayload = /*#__PURE__*/Schema.decodeUnknownSync(/*#__PURE__*/Schema.toCodecJson(DeferredRpc.payloadSchema));
const deferredReplyExit = reply => {
  const decoded = decodeDeferredWithExit(reply);
  return decoded.exit._tag === "Success" ? decoded.exit.value : decoded.exit;
};
class ResumePayload extends /*#__PURE__*/Schema.Class("effect/cluster/ClusterWorkflowEngine/ResumePayload")({
  childExecutionId: /*#__PURE__*/Schema.optional(Schema.String),
  childWorkflowName: /*#__PURE__*/Schema.optional(Schema.String),
  childShardGroup: /*#__PURE__*/Schema.optional(Schema.String),
  deliverAt: /*#__PURE__*/Schema.optional(Schema.DateTimeUtcFromMillis),
  attempt: /*#__PURE__*/Schema.optional(Schema.Int)
}) {
  // Older persisted resume envelopes have an empty payload and use the empty key.
  // Different children must not share an in-flight wake: the parent may have
  // already started another run when the next child finishes.
  [PrimaryKey.symbol]() {
    if (this.childExecutionId === undefined) return "";
    return this.attempt !== undefined ? `${this.childExecutionId}:${this.attempt}` : this.childExecutionId;
  }
  [DeliverAt.symbol]() {
    return this.deliverAt ?? DateTime.makeUnsafe(0);
  }
}
const ResumeRpc = /*#__PURE__*/Rpc.make("resume", {
  payload: ResumePayload
}).annotate(ClusterSchema.Persisted, true).annotate(ClusterSchema.Uninterruptible, "server");
const ParentRefSchema = /*#__PURE__*/Schema.Struct({
  workflowName: Schema.String,
  executionId: Schema.String,
  shardGroup: /*#__PURE__*/Schema.optional(Schema.String)
});
// The shard group only routes the wake, so it is not part of a parent's identity.
const sameParent = (a, b) => a.workflowName === b.workflowName && a.executionId === b.executionId;
const ParentRpc = /*#__PURE__*/Rpc.make("parent", {
  payload: ParentRefSchema.fields,
  // Length-prefixed so an execution id containing a separator cannot collide.
  primaryKey: parent => `${parent.workflowName.length}:${parent.workflowName}:${parent.executionId}`
}).annotate(ClusterSchema.Persisted, true).annotate(ClusterSchema.Uninterruptible, "server");
const payloadParentKey = "~effect/cluster/ClusterWorkflowEngine/payloadParentKey";
// Workflow state is durable, so an idle entity (completed or suspended) can
// be released quickly and is rebuilt from storage when the next message
// arrives. This keeps completed and suspended executions from holding
// `maxResidentEntities` slots for the full `entityMaxIdleTime`.
const entityMaxIdleTime = /*#__PURE__*/Duration.seconds(10);
const makeWorkflowEntity = workflow => Entity.make(`Workflow/${workflow._tag}`, [Rpc.make("run", {
  payload: {
    ...workflow.payloadSchema.fields,
    [payloadParentKey]: Schema.optional(Schema.Struct({
      ...ParentRefSchema.fields,
      detached: Schema.optional(Schema.Boolean)
    }))
  },
  primaryKey: () => "",
  success: Workflow.Result({
    success: workflow.successSchema,
    error: workflow.errorSchema
  })
}).annotate(ClusterSchema.Persisted, true).annotate(ClusterSchema.Uninterruptible, true), DeferredRpc, ResumeRpc, ParentRpc, ActivityRpc]).annotateMerge(workflow.annotations);
const makePartialWorkflowEntity = workflowName => Entity.make(`Workflow/${workflowName}`, [DeferredRpc, ActivityRpc]);
const activityPrimaryKey = (activity, attempt) => `${activity}/${attempt}`;
const activityRegistrationKey = (executionId, activity, attempt) => `${executionId}/${activityPrimaryKey(activity, attempt)}`;
class ClockPayload extends /*#__PURE__*/Schema.Class(`Workflow/DurableClock/Run`)({
  name: Schema.String,
  workflowName: Schema.String,
  wakeUp: Schema.DateTimeUtcFromMillis
}) {
  [PrimaryKey.symbol]() {
    return this.name;
  }
  [DeliverAt.symbol]() {
    return this.wakeUp;
  }
}
const ClockRpc = /*#__PURE__*/Rpc.make("run", {
  payload: ClockPayload
}).annotate(ClusterSchema.Persisted, true).annotate(ClusterSchema.Uninterruptible, true);
const ClockEntity = /*#__PURE__*/Entity.make("Workflow/-/DurableClock", [ClockRpc]);
const ClockEntityLayer = /*#__PURE__*/ClockEntity.toLayer(/*#__PURE__*/Effect.gen(function* () {
  const engine = yield* WorkflowEngine.WorkflowEngine;
  const address = yield* Entity.CurrentAddress;
  const executionId = address.entityId;
  return {
    run(request) {
      const deferred = DurableClock.make({
        name: request.payload.name,
        duration: Duration.zero
      }).deferred;
      return ensureSuccess(engine.deferredDone(deferred, {
        workflowName: request.payload.workflowName,
        executionId,
        deferredName: deferred.name,
        exit: Exit.void
      }));
    }
  };
}), {
  maxIdleTime: entityMaxIdleTime
});
const InterruptSignal = /*#__PURE__*/DurableDeferred.make("Workflow/InterruptSignal");
/**
 * Layer that provides `WorkflowEngine.WorkflowEngine` using the cluster workflow
 * engine implementation.
 *
 * **Details**
 *
 * It requires cluster sharding and message storage, and also registers the
 * durable clock entity used for workflow wakeups.
 *
 * **Gotchas**
 *
 * Do not delete stored workflow messages or replies while a runner is live.
 * Workflow entities cache stored state until they go idle, so reusing an
 * idempotency key after deleting rows can return stale results or leave requests
 * unanswered. Give each test unique idempotency keys instead of clearing storage,
 * or stop every runner sharing the store and wait for their scopes to close
 * before clearing it.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layer = /*#__PURE__*/ClockEntityLayer.pipe(/*#__PURE__*/Layer.provideMerge(/*#__PURE__*/Layer.effect(WorkflowEngine.WorkflowEngine)(make)));
const payloadShape = workflow => {
  try {
    const {
      definitions,
      schema
    } = Schema.toJsonSchemaDocument(workflow.payloadSchema);
    return JSON.stringify(Object.keys(definitions).length === 0 ? schema : {
      ...schema,
      $defs: definitions
    });
  } catch {
    return "<unavailable>";
  }
};
//# sourceMappingURL=ClusterWorkflowEngine.js.map