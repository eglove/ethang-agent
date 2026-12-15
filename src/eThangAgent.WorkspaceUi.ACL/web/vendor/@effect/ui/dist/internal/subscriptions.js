/** @internal */
export let loaded;
/** @internal */
export const load = sync => {
  loaded = sync;
};
/**
 * The error for the instance at `path` whose `subscriptions` returned two
 * entries with `key`. A key runs one Stream, so the second would never start.
 *
 * @internal
 */
export const duplicateKey = (path, key) => new Error(`${path}: two Subscriptions share the key ${key}. A key runs one Stream, so give each its own name or deps.`);
// Strings are JSON, so they're quoted and self-delimiting. Everything else is
// its literal: `NaN`, `Infinity` and `-Infinity` stay distinct from `null`, and
// `-0` from `0`, since `1 / dep` tells them apart.
const encodeDep = dep => typeof dep === "string" ? JSON.stringify(dep) : Object.is(dep, -0) ? "-0" : String(dep);
// A colon separates the name from the deps, so a colon in a name is doubled.
const encodeName = name => name.replaceAll(":", "::");
/** @internal */
export const keyOf = (name, deps) => deps === undefined ? encodeName(name) : `${encodeName(name)}:${(Array.isArray(deps) ? deps : [deps]).map(encodeDep).join(",")}`;
//# sourceMappingURL=subscriptions.js.map