import { hasProperty } from "effect/Predicate";
/**
 * @stability experimental
 * @category type IDs
 * @since 0.1.0
 */
export const TypeId = "~@effect/ui/testing/Case";
/**
 * Whether `u` is a `Case`.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isCase = u => hasProperty(u, TypeId);
const variance = {
  _R: _ => _
};
/**
 * Defines the cases of `component`, one per key.
 *
 * **Details**
 *
 * Every case is checked against the component: its props, Model and
 * messages. A case's name is the component's name and its key, such as
 * `TodoItem/saved`.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (component, cases) => {
  const out = {};
  for (const [key, input] of Object.entries(cases)) {
    out[key] = {
      ...input,
      props: input.props === undefined ? {} : input.props,
      [TypeId]: variance,
      name: component.definition.name + "/" + key,
      component
    };
  }
  return out;
};
//# sourceMappingURL=Case.js.map