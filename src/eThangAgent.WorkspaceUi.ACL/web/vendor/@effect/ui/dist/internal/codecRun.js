import * as Cause from "effect/Cause";
import * as Effect from "effect/Effect";
import * as Exit from "effect/Exit";
import * as Option from "effect/Option";
import * as Result from "effect/Result";
import * as SchemaIssue from "effect/SchemaIssue";
import { redactedIssue } from "./stateCodec.js";
/** @internal */
export const runCodec = effect => {
  const exit = Effect.runSyncExit(effect);
  if (Exit.isFailure(exit)) {
    const defect = Cause.findDefect(exit.cause);
    if (Result.isSuccess(defect) && Cause.isAsyncFiberError(defect.success)) {
      return defect.success.fiber;
    }
  }
  return exit;
};
const warned = /*#__PURE__*/new WeakMap();
/** @internal */
export const warnOnce = (kind, inst, ctx, message) => {
  const component = inst.component;
  let kinds = warned.get(component);
  if (kinds === undefined) warned.set(component, kinds = new Set());
  if (kinds.has(kind)) return;
  kinds.add(kind);
  Effect.runForkWith(ctx)(Effect.logWarning(`${component.definition.name}: ${message()}`));
};
const formatIssue = /*#__PURE__*/SchemaIssue.makeFormatterDefault();
/** @internal */
export const isRedacted = cause => {
  const error = Cause.findErrorOption(cause);
  return Option.isSome(error) && error.value === redactedIssue;
};
/** @internal */
export const formatCause = cause => Option.match(Cause.findErrorOption(cause), {
  onNone: () => Cause.pretty(cause),
  onSome: formatIssue
});
/** @internal */
export const warnUnencoded = (inst, ctx, cause) => {
  if (isRedacted(cause)) return;
  warnOnce("unencoded", inst, ctx, () => "its state doesn't encode as JSON, so the server sends no state for it and the client builds it and " + "everything under it fresh, without hydration, and history doesn't restore it. " + formatCause(cause));
};
//# sourceMappingURL=codecRun.js.map