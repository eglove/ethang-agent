import * as Context from "../../Context.js";
import { constUndefined } from "../../Function.js";
/**
 * Optional `RpcGroup` annotation that qualifies `rpc.method` and default span
 * names as `${namespace}/${tag}` and adds attributes to client and server spans.
 *
 * @internal
 */
export const GroupTracing = /*#__PURE__*/Context.Reference("effect/rpc/internal/tracing/GroupTracing", {
  defaultValue: constUndefined
});
/** @internal */
export const methodName = (group, tag) => group === undefined ? tag : `${group.namespace}/${tag}`;
/** @internal */
export const spanName = (spanPrefix, method) => spanPrefix === undefined ? method : `${spanPrefix}.${method}`;
/**
 * User `spanAttributes` override defaults. Group attributes take precedence
 * over both.
 *
 * @internal
 */
export const spanAttributes = (group, method, attributes) => ({
  "rpc.system.name": "effect_rpc",
  "rpc.method": method,
  ...attributes,
  ...group?.attributes
});
//# sourceMappingURL=tracing.js.map