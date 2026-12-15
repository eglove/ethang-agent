/**
 * Reading cached services by key lets bundlers drop unused service constructors.
 */
/** @internal */
export const SchedulerKey = "effect/Scheduler";
/** @internal */
export const MaxOpsBeforeYieldKey = "effect/Scheduler/MaxOpsBeforeYield";
/** @internal */
export const PreventSchedulerYieldKey = "effect/Scheduler/PreventSchedulerYield";
/** @internal */
export const TracerKey = "effect/Tracer";
/** @internal */
export const ParentSpanKey = "effect/Tracer/ParentSpan";
/** @internal */
export const TracerEnabledKey = "effect/References/TracerEnabled";
/** @internal */
export const CurrentStackFrameKey = "effect/References/CurrentStackFrame";
/** @internal */
export const CurrentLogLevelKey = "effect/References/CurrentLogLevel";
/** @internal */
export const MinimumLogLevelKey = "effect/References/MinimumLogLevel";
/** @internal */
export const FiberRuntimeMetricsKey = "effect/Metric/FiberRuntimeMetrics";
/** @internal */
export const SupervisorKey = "effect/Supervisor";
/** @internal */
export const defaultMaxOpsBeforeYield = 2048;
/** @internal */
export const defaultPreventSchedulerYield = false;
/** @internal */
export const defaultTracerEnabled = true;
/** @internal */
export const defaultCurrentLogLevel = "Info";
/** @internal */
export const defaultMinimumLogLevel = "Info";
/**
 * Constrains fiber cache reads to registered keys. `tracerContext` is derived
 * from `tracer`, not read from the context.
 *
 * @internal
 */
const runtimeKeys = [SchedulerKey, TracerKey, TracerEnabledKey, ParentSpanKey, CurrentLogLevelKey, MinimumLogLevelKey, CurrentStackFrameKey, FiberRuntimeMetricsKey, SupervisorKey, MaxOpsBeforeYieldKey, PreventSchedulerYieldKey];
/**
 * Pre-register runtime keys so cache invalidation survives tree-shaking of
 * their service constructors. `fiberCached: true` registers additional keys.
 *
 * @internal
 */
export const fiberCachedKeys = /*#__PURE__*/new Set(runtimeKeys);
//# sourceMappingURL=fiberCachedKeys.js.map