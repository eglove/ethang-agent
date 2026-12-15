import * as Context from "../../Context.js";
import { constUndefined } from "../../Function.js";
/**
 * The id of the execution whose `Activity.retry` the current fiber is inside.
 *
 * @internal
 */
export const RetryingExecution = /*#__PURE__*/Context.Reference("effect/workflow/Activity/RetryingExecution", {
  defaultValue: constUndefined
});
//# sourceMappingURL=retry.js.map