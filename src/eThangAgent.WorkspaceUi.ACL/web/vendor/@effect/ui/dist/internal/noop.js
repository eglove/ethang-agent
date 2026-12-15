import * as Predicate from "effect/Predicate";
import * as Schema from "effect/Schema";
// The same strings as `Component.NoopTypeId` and `Component.NoopSchemaTypeId`. Declared here too so this
// module needs `Component.ts` for types only.
const TypeId = "~@effect/ui/Component/Noop";
const SchemaTypeId = "~@effect/ui/Component/NoopSchema";
/** @internal */
export const noop = /*#__PURE__*/Object.freeze({
  [TypeId]: TypeId
});
/**
 * Recognises the value by its type id, not by identity, so a copy made by another copy of `effect` in the
 * same bundle counts.
 *
 * @internal
 */
export const isNoop = u => Predicate.hasProperty(u, TypeId) && u[TypeId] === TypeId;
/**
 * `Component.Noop`, here so `Command.Service` can default `success` to it.
 *
 * @internal
 */
export const noopSchema = /* @__PURE__ */Object.assign(/* @__PURE__ */Schema.declare(isNoop, {
  identifier: "Component.Noop"
}), {
  [SchemaTypeId]: SchemaTypeId
});
/**
 * Checks the property `Component.NoopSchema` types, so the runtime silences exactly the Services whose body
 * may return anything.
 *
 * @internal
 */
export const isNoopSchema = u => Predicate.hasProperty(u, SchemaTypeId) && u[SchemaTypeId] === SchemaTypeId;
//# sourceMappingURL=noop.js.map