const noProps = /*#__PURE__*/Object.freeze({});
// Resolve new component objects to their original identities so hot updates
// keep existing children mounted.
let replaced;
/** @internal */
export const replace = (from, to) => {
  ;
  (replaced ??= new WeakMap()).set(to, from);
};
/** @internal */
export const make = (component, options, alive, owner) => {
  const {
    onEmit
  } = options;
  return {
    _tag: "Child",
    component: replaced?.get(component) ?? component,
    key: options.key ?? "",
    props: options.props ?? noProps,
    onEmit: typeof onEmit === "object" ? event => onEmit[event._tag](event) : onEmit ?? ignore,
    fallback: options.fallback,
    onFailure: options.onFailure,
    view: options.view,
    slots: options.slots,
    alive,
    owner
  };
};
/** @internal */
export const ComposedTypeId = "~@effect/ui/Component/Composed";
/** @internal */
export const isComposed = u => typeof u === "object" && u !== null && ComposedTypeId in u;
const refused = ["view", "slots", "fallback"];
/** @internal */
export const compose = (owner, component, options) => {
  for (const name of refused) {
    if (options[name] !== undefined) {
      throw new Error(`p.child(${component.definition.name}) takes no \`${name}\``);
    }
  }
  return {
    [ComposedTypeId]: ComposedTypeId,
    child: make(component, options, undefined, owner),
    parts: options.parts
  };
};
/** @internal */
export const expand = (result, content, failed) => {
  if (!isComposed(result)) return content(result);
  return {
    ...result.child,
    view: parts => {
      let merged;
      try {
        merged = result.parts(parts);
      } catch (cause) {
        if (failed === undefined) throw cause;
        return failed(result.child.owner, cause);
      }
      return expand(merged, content, failed);
    }
  };
};
const ignore = () => undefined;
//# sourceMappingURL=child.js.map