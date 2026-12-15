import * as Cause from "../../Cause.js";
import * as Context from "../../Context.js";
import * as Effect from "../../Effect.js";
import * as Effectable from "../../Effectable.js";
import * as Schedule from "../../Schedule.js";
import * as Schema from "../../Schema.js";
import * as Workflow from "../Workflow.js";
/** @internal */
export const TypeId = "~effect/workflow/Activity";
/** @internal */
export const make = options => {
  const successSchema = options.success ?? Schema.Void;
  const errorSchema = options.error ?? Schema.Never;
  const successSchemaJson = Schema.toCodecJson(successSchema);
  const errorSchemaJson = Schema.toCodecJson(errorSchema);
  // oxlint-disable-next-line prefer-const
  let execute;
  const executeWithoutInterrupt = retryOnInterrupt(options.name, options.interruptRetryPolicy)(options.execute);
  const self = {
    ...Effectable.Prototype({
      label: "Activity",
      evaluate(_) {
        return execute;
      }
    }),
    [TypeId]: TypeId,
    name: options.name,
    successSchema,
    errorSchema,
    exitSchema: Schema.Exit(successSchemaJson, errorSchemaJson, Schema.Defect()),
    exitSchemaPartial: Schema.Exit(successSchemaJson, errorSchemaJson, Schema.Unknown),
    annotations: options.annotations ?? Context.empty(),
    annotate(tag, value) {
      return make({
        ...options,
        annotations: Context.add(self.annotations, tag, value)
      });
    },
    annotateMerge(context) {
      return make({
        ...options,
        annotations: Context.merge(self.annotations, context)
      });
    },
    execute: executeWithoutInterrupt,
    executeEncoded: Effect.matchEffect(executeWithoutInterrupt, {
      onFailure: error => Effect.flatMap(Effect.orDie(Schema.encodeEffect(errorSchemaJson)(error)), Effect.fail),
      onSuccess: value => Effect.orDie(Schema.encodeEffect(successSchemaJson)(value))
    })
  };
  execute = makeExecute(self);
  return self;
};
const interruptRetryPolicy = /*#__PURE__*/Schedule.min([Schedule.exponential(400, 1.5), Schedule.spaced("10 seconds")]).pipe(/*#__PURE__*/Schedule.setInputType(), /*#__PURE__*/Schedule.while(meta => meta.attempt <= 10 && Cause.hasInterrupts(meta.input)));
const retryOnInterrupt = (name, policy = interruptRetryPolicy) => effect => Effect.flatMap(InstanceTag, instance => effect.pipe(Effect.sandbox,
// Suspension interrupts the activity; propagate it without retrying.
Effect.retry({
  schedule: policy,
  while: () => !instance.suspended
}), Effect.catch(cause => Cause.hasInterrupts(cause) && !instance.suspended ? Effect.die(`Activity "${name}" interrupted and retry attempts exhausted`) : Effect.failCause(cause))));
/** @internal */
export const CurrentAttempt = /*#__PURE__*/Context.Reference("effect/workflow/Activity/CurrentAttempt", {
  defaultValue: () => 1
});
const EngineTag = /*#__PURE__*/Context.Service("effect/workflow/WorkflowEngine");
/** @internal */
export const InstanceTag = /*#__PURE__*/Context.Service("effect/workflow/WorkflowEngine/WorkflowInstance");
const makeExecute = /*#__PURE__*/Effect.fnUntraced(function* (activity) {
  const engine = yield* EngineTag;
  const instance = yield* InstanceTag;
  const attempt = yield* CurrentAttempt;
  yield* Effect.annotateCurrentSpan({
    executionId: instance.executionId
  });
  const result = yield* Workflow.wrapActivityResult(Effect.map(engine.activityExecute(activity, attempt), result => {
    if (result._tag === "Suspended" && result.failed) instance.failed = true;
    return result;
  }), _ => _._tag === "Suspended");
  if (result._tag === "Suspended") {
    return yield* Workflow.suspend(instance);
  }
  return yield* result.exit;
}, (effect, activity) => Effect.withSpan(effect, activity.name, {
  captureStackTrace: false
}));
//# sourceMappingURL=activity.js.map