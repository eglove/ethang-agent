/**
 * Defines typed durable workflows.
 *
 * A `Workflow` has a stable tag, schemas for payload, success, and failure, and
 * an idempotency key used to derive execution ids. Workflow definitions can be
 * executed, discarded, polled, interrupted, resumed, and registered with a
 * handler layer. This module also includes workflow result types, compensation
 * and cleanup helpers, suspension support, and settings for defect capture or
 * failure suspension.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Arr from "../Array.js";
import * as Cause from "../Cause.js";
import * as Context from "../Context.js";
import * as Data from "../Data.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import * as Fiber from "../Fiber.js";
import * as Filter from "../Filter.js";
import { constFalse, constTrue, dual, identity } from "../Function.js";
import * as Layer from "../Layer.js";
import * as Predicate from "../Predicate.js";
import * as Schema from "../Schema.js";
import * as SchemaIssue from "../SchemaIssue.js";
import * as SchemaParser from "../SchemaParser.js";
import * as Tranformation from "../SchemaTransformation.js";
import * as Scope from "../Scope.js";
import { makeHashDigest } from "./internal/crypto.js";
import { RetryingExecution } from "./internal/retry.js";
import { isScopeAbandoned, markScopeAbandoned } from "./internal/scope.js";
const TypeId = "~effect/workflow/Workflow";
const EngineTag = /*#__PURE__*/Context.Service("effect/workflow/WorkflowEngine");
const InstanceTag = /*#__PURE__*/Context.Service("effect/workflow/WorkflowEngine/WorkflowInstance");
const makeExecutionIdFromPayload = (self, payload) => makeHashDigest(`${self._tag.length}:${self._tag}:${self.idempotencyKey(payload)}`);
const Proto = {
  [TypeId]: TypeId,
  annotate(tag, value) {
    return makeProto({
      _tag: this._tag,
      payloadSchema: this.payloadSchema,
      successSchema: this.successSchema,
      errorSchema: this.errorSchema,
      annotations: Context.add(this.annotations, tag, value),
      idempotencyKey: this.idempotencyKey,
      suspendedRetrySchedule: this.suspendedRetrySchedule
    });
  },
  annotateMerge(context) {
    return makeProto({
      _tag: this._tag,
      payloadSchema: this.payloadSchema,
      successSchema: this.successSchema,
      errorSchema: this.errorSchema,
      annotations: Context.merge(this.annotations, context),
      idempotencyKey: this.idempotencyKey,
      suspendedRetrySchedule: this.suspendedRetrySchedule
    });
  },
  execute(fields, opts) {
    return Effect.suspend(() => {
      const payload = this.payloadSchema.make(fields);
      // Register with the parent before the execution id is computed, so a
      // sibling that suspends first waits for this child to be dispatched.
      return withPendingActivity(Effect.flatMap(EngineTag, engine => Effect.flatMap(makeExecutionIdFromPayload(this, payload), executionId => Effect.andThen(Effect.annotateCurrentSpan({
        executionId
      }), engine.execute(this, {
        executionId,
        payload,
        discard: opts?.discard,
        detached: opts?.detached,
        suspendedRetrySchedule: this.suspendedRetrySchedule
      })))));
    }).pipe(Effect.withSpan(`${this._tag}.execute`, {}, {
      captureStackTrace: false
    }));
  },
  poll(executionId) {
    return Effect.flatMap(EngineTag, engine => engine.poll(this, executionId)).pipe(Effect.withSpan(`${this._tag}.poll`, {
      attributes: {
        executionId
      }
    }, {
      captureStackTrace: false
    }));
  },
  interrupt(executionId) {
    return Effect.flatMap(EngineTag, engine => engine.interrupt(this, executionId)).pipe(Effect.withSpan(`${this._tag}.interrupt`, {
      attributes: {
        executionId
      }
    }, {
      captureStackTrace: false
    }));
  },
  resume(executionId) {
    return Effect.flatMap(EngineTag, engine => engine.resume(this, executionId)).pipe(Effect.withSpan(`${this._tag}.resume`, {
      attributes: {
        executionId
      }
    }, {
      captureStackTrace: false
    }));
  },
  toLayer(execute) {
    return Layer.effectDiscard(Effect.flatMap(EngineTag, engine => engine.register(this, execute)));
  },
  executionId(payload) {
    return Effect.flatMap(Effect.orDie(this.payloadSchema.makeEffect(payload)), payload => makeExecutionIdFromPayload(this, payload));
  },
  withCompensation: (...args) => withCompensation(...args)
};
const makeProto = options => {
  function Workflow() {}
  Object.setPrototypeOf(Workflow, Proto);
  Object.assign(Workflow, options);
  return Workflow;
};
/**
 * Creates a durable workflow definition with schemas, annotations, and
 * deterministic execution IDs derived from the workflow tag and idempotency
 * key.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = (tag, options) => makeProto({
  _tag: tag,
  payloadSchema: Schema.isSchema(options.payload) ? options.payload : Schema.Struct(options.payload),
  successSchema: options.success ?? Schema.Void,
  errorSchema: options.error ?? Schema.Never,
  annotations: options.annotations ?? Context.empty(),
  idempotencyKey: options.idempotencyKey,
  suspendedRetrySchedule: options.suspendedRetrySchedule
});
const ResultTypeId = "~effect/workflow/Workflow/Result";
/**
 * Returns `true` when a value is a workflow `Result`.
 *
 * @stability unstable
 * @category guards
 * @since 4.0.0
 */
export const isResult = u => Predicate.hasProperty(u, ResultTypeId);
/**
 * Represents a completed workflow execution with its success or failure `Exit`.
 *
 * @stability unstable
 * @category models
 * @since 4.0.0
 */
export class Complete extends /*#__PURE__*/Data.TaggedClass("Complete") {
  /**
   * Marks this value as a workflow result for runtime guards.
   *
   * @stability unstable
   * @since 4.0.0
   */
  [ResultTypeId] = ResultTypeId;
  /**
   * Builds the schema for completed workflow results from success and error schemas.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static Schema(options) {
    // TODO: extract to a helper function
    const schema = Schema.declareConstructor()([Schema.Exit(options.success, options.error, Schema.Defect())], ([exit]) => (input, ast, options) => {
      if (!(isResult(input) && input._tag === "Complete")) {
        return Effect.fail(new SchemaIssue.InvalidType(ast, input, options));
      }
      return Effect.mapBothEager(SchemaParser.decodeEffect(exit)(input.exit, options), {
        onSuccess: exit => new Complete({
          exit
        }),
        onFailure: issue => SchemaIssue.makeCompositeAtKey(ast, "exit", issue, input, options)
      });
    }, {
      expected: "Workflow.Complete",
      toCodecJson: ([exit]) => Schema.link()(Schema.Struct({
        _tag: Schema.tag("Complete"),
        exit
      }), Tranformation.transform({
        decode: encoded => new Complete({
          exit: encoded.exit
        }),
        encode: result => ({
          _tag: "Complete",
          exit: result.exit
        })
      }))
    });
    return Schema.make(schema.ast, {
      success: options.success,
      error: options.error
    });
  }
}
/**
 * Represents a suspended workflow execution, optionally carrying the cause that
 * triggered suspension.
 *
 * **Details**
 *
 * `failed` marks this execution's own `SuspendOnFailure` and requires explicit
 * `resume` or `interrupt`. Inherited child failures do not set it.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export class Suspended extends /*#__PURE__*/Schema.Class("effect/workflow/Workflow/Suspended")({
  _tag: /*#__PURE__*/Schema.tag("Suspended"),
  cause: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Cause(Schema.Never, /*#__PURE__*/Schema.Defect())),
  failed: /*#__PURE__*/Schema.optional(Schema.Boolean)
}) {
  /**
   * Marks this value as a workflow result for runtime guards.
   *
   * @stability unstable
   * @since 4.0.0
   */
  [ResultTypeId] = ResultTypeId;
}
/**
 * Creates a schema for workflow results using the supplied success and error
 * schemas.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const Result = options => Schema.Union([Complete.Schema(options), Suspended]);
const AnyOrVoid = /*#__PURE__*/Schema.Union([Schema.Any, Schema.Void]);
/**
 * Schema for encoded workflow results with generic success and error payloads.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const ResultEncoded = /*#__PURE__*/Schema.toEncoded(/*#__PURE__*/Schema.toCodecJson(/*#__PURE__*/Result({
  success: AnyOrVoid,
  error: AnyOrVoid
})));
/**
 * Runs an effect as a workflow execution and converts its outcome into a
 * `Result`, handling suspension, defect capture, interruption, and workflow
 * scope finalization.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const intoResult = effect => Effect.contextWith(context => {
  const instance = Context.get(context, InstanceTag);
  const captureDefects = Context.get(instance.workflow.annotations, CaptureDefects);
  // Inside `Activity.retry` a failure goes to the retry policy instead.
  const suspendOnFailure = Context.get(instance.workflow.annotations, SuspendOnFailure) && Context.get(context, RetryingExecution) !== instance.executionId;
  return effect.pipe(Effect.forkChild({
    startImmediately: true
  }),
  // The outer uninterruptible region protects the fork and cancellation hook.
  // Only the join is interruptible, so suspension waits for handler cleanup.
  Effect.flatMap(fiber => Effect.onInterrupt(Effect.interruptible(Fiber.join(fiber)), () => Fiber.interrupt(fiber))), suspendOnFailure ? Effect.catchCause(cause => {
    if (instance.abandoned || instance.interrupted) {
      return Effect.failCause(cause);
    }
    instance.suspended = true;
    // Ordinary suspension is a self-interrupt and also reaches here.
    if (!Cause.hasInterruptsOnly(cause)) {
      instance.failed = true;
      instance.cause = Cause.die(Cause.squash(cause));
    }
    return Effect.interrupt;
  }) : identity, Effect.scoped, Effect.matchCauseEffect({
    onSuccess: value => Effect.succeed(new Complete({
      exit: Exit.succeed(value)
    })),
    onFailure: cause => {
      const [interrupts, reasons] = Arr.partition(cause.reasons, Filter.fromPredicate(Cause.isInterruptReason));
      const hasInterruptsOnly = interrupts.length === cause.reasons.length;
      const filtered = reasons.length === 0 ? cause : Cause.fromReasons(reasons);
      const abandoned = instance.abandoned && !instance.interrupted && hasInterruptsOnly;
      instance.abandoned = abandoned;
      if (abandoned) {
        // Superseded instances can share this scope, which closes before
        // the engine marks its parent.
        markScopeAbandoned(instance.scope);
      }
      if (instance.suspended && hasInterruptsOnly && !abandoned) {
        return Effect.succeed(new Suspended(instance.failed ? {
          cause: instance.cause,
          failed: true
        } : {
          cause: instance.cause
        }));
      }
      if (!instance.interrupted && hasInterruptsOnly) {
        // External interrupts exit without a result. When the cluster has
        // marked this attempt abandoned, owner-local resources are
        // released without running durable workflow finalizers so the run
        // can replay elsewhere.
        return Effect.failCause(filtered);
      }
      return !captureDefects && Cause.hasDies(cause) ? Effect.failCause(filtered) : Effect.succeed(new Complete({
        exit: Exit.failCause(filtered)
      }));
    }
  }), eff => Effect.onExitPrimitive(eff, exit => Exit.isFailure(exit) ? Scope.close(instance.scope, exit) : undefined, true), Effect.flatMap(result => {
    if (result._tag !== "Complete") {
      return Effect.succeed(result);
    }
    const close = Effect.as(Scope.close(instance.scope, result.exit), result);
    return captureDefects ? Effect.catchCauseIf(close, Cause.hasDies, closeCause => Effect.succeed(new Complete({
      exit: Exit.failCause(Exit.isFailure(result.exit) ? Cause.combine(result.exit.cause, closeCause) : closeCause)
    }))) : close;
  }), Effect.uninterruptible);
});
/**
 * Wraps an activity-like effect so workflow suspension waits for currently
 * running activities to finish or suspend.
 *
 * @stability unstable
 * @category resource management
 * @since 4.0.0
 */
export const wrapActivityResult = (effect, isSuspend) => Effect.contextWith(context => {
  const instance = Context.get(context, InstanceTag);
  return Effect.acquireUseRelease(Effect.sync(() => adoptActivityUnsafe(context, instance) ?? registerActivityUnsafe(instance)), () => effect, (registration, exit) => Effect.sync(() => {
    releaseActivityUnsafe(registration);
    if (Exit.isSuccess(exit) && isResult(exit.value) && exit.value._tag === "Suspended" && exit.value.cause) {
      instance.cause = instance.cause ? Cause.combine(instance.cause, exit.value.cause) : exit.value.cause;
    }
  })).pipe(Effect.tap(value => isSuspend(value) ? waitForZero(instance) : Effect.void));
});
const PendingActivityRegistration = /*#__PURE__*/Context.Service("effect/workflow/Workflow/PendingActivityRegistration");
const registerActivityUnsafe = instance => {
  const state = instance.activityState;
  if (state.count === 0) state.latch.closeUnsafe();
  state.count++;
  return {
    instance,
    state: "pending"
  };
};
const adoptActivityUnsafe = (context, instance) => {
  const pending = Context.getOrUndefined(context, PendingActivityRegistration);
  if (!pending || pending.instance !== instance) {
    return undefined;
  }
  if (pending.state !== "pending") {
    throw new Error("Workflow.wrapActivityResult: pending child registration has already been consumed");
  }
  pending.state = "adopted";
  return pending;
};
const releaseActivityUnsafe = registration => {
  if (registration.state === "released") return;
  registration.state = "released";
  const state = registration.instance.activityState;
  state.count--;
  if (state.count === 0) state.latch.openUnsafe();
};
/**
 * Registers a pending child workflow with the current instance before async
 * work runs. Awaited starts are adopted by `wrapActivityResult`; discarded
 * starts release when dispatch returns.
 */
const withPendingActivity = effect => Effect.contextWith(context => {
  const instance = Context.getOrUndefined(context, InstanceTag);
  if (!instance) return effect;
  return Effect.acquireUseRelease(Effect.sync(() => registerActivityUnsafe(instance)), registration => Effect.provideService(effect, PendingActivityRegistration, registration), registration => Effect.sync(() => releaseActivityUnsafe(registration)));
});
const waitForZero = /*#__PURE__*/Effect.fnUntraced(function* (instance) {
  const state = instance.activityState;
  while (true) {
    if (state.count > 0) {
      yield* state.latch.await;
      yield* Effect.yieldNow;
      continue;
    }
    yield* Effect.yieldNow;
    if (state.count === 0) return;
  }
});
/**
 * Accesses the workflow scope, which is only closed when the workflow execution fully completes.
 *
 * @stability unstable
 * @category resource management
 * @since 4.0.0
 */
export const scope = /*#__PURE__*/Effect.map(InstanceTag, instance => instance.scope);
/**
 * Provides the workflow scope to the given effect, and closes the scope only when the workflow execution fully completes.
 *
 * @stability unstable
 * @category resource management
 * @since 4.0.0
 */
export const provideScope = effect => Effect.flatMap(scope, scope => Scope.provide(effect, scope));
/**
 * Adds an exit finalizer to the current workflow scope, preserving the
 * services available when the finalizer is registered.
 *
 * **Details**
 *
 * Body-level `Effect.onExit` finalizers cannot observe a deposited workflow
 * interrupt. Use this function for terminal-state work that must observe it.
 * Finalizers are skipped when a cluster owner abandons a run attempt for
 * replay; owner-local scope finalizers registered with {@link provideScope}
 * still run.
 *
 * @stability unstable
 * @category resource management
 * @since 4.0.0
 */
export const addFinalizer = /*#__PURE__*/Effect.fnUntraced(function* (f) {
  const instance = yield* InstanceTag;
  const services = yield* Effect.context();
  yield* Scope.addFinalizerExit(instance.scope, exit => instance.abandoned || isScopeAbandoned(instance.scope) ? Effect.void : Effect.provideContext(f(exit), services));
});
/**
 * Adds compensation logic to an effect inside a Workflow.
 *
 * **When to use**
 *
 * Use when a top-level workflow step needs compensating cleanup if the overall
 * workflow later fails after the step succeeds.
 *
 * **Details**
 *
 * The compensation finalizer is called if the entire workflow fails, allowing you to perform cleanup or other actions based on the success value and the cause of the workflow failure.
 *
 * **Gotchas**
 *
 * Compensation finalizers are only registered for top-level effects in the workflow and do not work for nested activities.
 *
 * @stability unstable
 * @category compensation
 * @since 4.0.0
 */
export const withCompensation = /*#__PURE__*/dual(2, (effect, compensation) => Effect.uninterruptibleMask(restore => Effect.tap(restore(effect), value => addFinalizer(exit => Exit.isSuccess(exit) ? Effect.void : compensation(value, exit.cause)))));
/**
 * Marks a workflow instance as suspended and interrupts the current fiber to
 * stop execution until it is resumed.
 *
 * @stability unstable
 * @category interruption
 * @since 4.0.0
 */
export const suspend = instance => Effect.interruptible(Effect.callback(() => {
  instance.suspended = true;
  const fiber = Fiber.getCurrent();
  fiber.interruptUnsafe(fiber.id);
}));
/**
 * Captures defects for a workflow and includes them in the result of the workflow or its activities.
 *
 * **Details**
 *
 * By default, this annotation is set to `true`, meaning defects are captured.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const CaptureDefects = /*#__PURE__*/Context.Reference("effect/workflow/Workflow/CaptureDefects", {
  defaultValue: constTrue
});
/**
 * Marks a workflow to suspend when it encounters any error.
 *
 * **Details**
 *
 * The suspended execution can later be resumed with the workflow's `resume`
 * method, for example `MyWorkflow.resume(executionId)`.
 *
 * Inside `Activity.retry`, failed attempts reach the retry policy instead of
 * suspending immediately; if the policy is exhausted and the error escapes,
 * the workflow suspends and `resume` replays the stored failures.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const SuspendOnFailure = /*#__PURE__*/Context.Reference("effect/workflow/Workflow/SuspendOnFailure", {
  defaultValue: constFalse
});
//# sourceMappingURL=Workflow.js.map