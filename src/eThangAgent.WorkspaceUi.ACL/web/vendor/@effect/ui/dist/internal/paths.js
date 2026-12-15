import * as Feature from "../Feature.js";
/** @internal */
export const LazyTypeId = "~@effect/ui/Component/Lazy";
/** @internal */
export const childName = component => {
  const definition = component.definition;
  if (definition !== undefined) return definition.name;
  return (Feature.TypeId in component ? component[Feature.TypeId] : component[LazyTypeId]).name;
};
/**
 * The segment a child adds to its parent's path: `Name[key]`.
 *
 * A segment's name ends at its first `[`, and the segment at its first `]/`
 * or at the end of the path. So a name's `[` is written as `%5B`, the `/`
 * of a key's `]/` as `%2F`, and `%` as `%25` in both. Two different children
 * never share a path: a key `a]/B[b` can't stand for a grandchild. Names
 * and keys keep `/` and brackets otherwise, as in `test/Badge`, a route
 * path or a key's `Row[b]`, and a root's name is its path as given.
 *
 * @internal
 */
export const segment = view => segmentOf(view.component, view.key);
/**
 * `segment` of a child of `component` with `key`.
 *
 * @internal
 */
export const segmentOf = (component, key) => escapeName(childName(component)) + "[" + escapeKey(key) + "]";
/**
 * The path of a mounted root: `/Name`, or `/Name[key]` when keyed.
 *
 * @internal
 */
export const rootPath = (component, key) => "/" + (key === undefined ? childName(component) : segmentOf(component, key));
const pathAt = at => typeof at === "string" ? at : at.path;
/**
 * The path segment of a placed slot: its name in brackets, escaped as a key is. No child's segment
 * starts with a bracket, since a component's name escapes one.
 *
 * @internal
 */
export const slotSegment = name => "[" + escapeKey(name) + "]";
// Most names and keys need no escaping, so the regular expressions run only for those that do.
const escapeName = name => name.includes("%") || name.includes("[") ? name.replace(/[%[]/g, escapeChar) : name;
const escapeKey = key => key.includes("%") || key.includes("]/") ? key.replace(/%|(?<=\])\//g, escapeChar) : key;
const escapeChar = char => "%" + char.charCodeAt(0).toString(16).toUpperCase();
/** @internal */
export const heldPaths = (at, held) => {
  const byName = new Map();
  for (const child of held) {
    const name = childName(child.component);
    let taken = byName.get(name);
    if (taken === undefined) byName.set(name, taken = new Map());
    taken.set(child.key, child);
  }
  return {
    at,
    paths: byName,
    placed: undefined
  };
};
const failure = (at, what) => {
  throw new Error(`${pathAt(at)} renders two children ${what}`);
};
/**
 * Throws when two children of `tree`, at any depth below its elements,
 * have the same path. Two instances at one path would share a log path, a
 * server state entry and a hydration marker, so the parent fails instead.
 * Returns what the view uses, for its fallbacks.
 *
 * `last` is the tree the view rendered last time, when it held no child or
 * outlet: a node the new tree holds again at the same place, as `h.lazy`
 * gives it, holds none either, and is passed over. Places are compared below
 * elements a patch would pair, of one tag and key, as a list's rows are.
 *
 * @internal
 */
export const checkChildPaths = (at, tree, last) => {
  const paths = {
    at,
    paths: undefined,
    placed: undefined
  };
  if (tree !== last) visit(paths, tree, undefined, "", last);
  return paths;
};
/**
 * `checkChildPaths` for what a parent passed for a slot: a list of nodes, at the path of the outlet
 * that places them. The slots the content forwards aren't kept, since the tree that passed the content
 * counted them.
 *
 * @internal
 */
export const checkContentPaths = (at, nodes) => {
  const paths = {
    at,
    paths: undefined,
    placed: undefined
  };
  for (const node of nodes) visit(paths, node, undefined, "");
  paths.placed = undefined;
  return paths;
};
/**
 * Adds the children of `tree` to `paths`, as rendered by the fallback of
 * `replaced`, or by the view without one. Throws on a path another
 * child holds. `replaced`'s own are free, since the child that failed there is
 * gone: its fallback's children take them over, so a fallback nested in
 * another fallback can reuse its child's path too.
 */
const visit = (paths, node, replaced, where, last) => {
  if (node._tag === "Element") {
    const children = node.children;
    const before = last?.children;
    for (let index = 0; index < children.length; index++) {
      const child = children[index];
      const was = before?.[index];
      // Text and an element with no children hold no child: most of a view, passed over without a call.
      if (child !== was && (child._tag === "Child" || child._tag === "Outlet" || child._tag === "Element" && child.children.length > 0)) {
        visit(paths, child, replaced, where, pairs(child, was) ? was : undefined);
      }
    }
  } else if (node._tag === "Child") {
    const name = childName(node.component);
    const byName = paths.paths ??= new Map();
    let taken = byName.get(name);
    if (taken === undefined) byName.set(name, taken = new Map());
    const holder = taken.get(node.key);
    if (holder !== undefined && holder !== replaced) {
      failure(paths.at, `at ${segment(node)}${where}${keyHint(name, node)}`);
    }
    taken.set(node.key, node);
    if (node.slots !== undefined) {
      for (const name in node.slots) visitPlaced(paths, node.slots[name]);
    }
  } else if (node._tag === "Outlet") {
    place(paths, node.name);
  }
};
/** Whether a patch would pair two elements: a row a list replaced isn't compared below. */
const pairs = (node, was) => was !== undefined && was._tag === "Element" && node._tag === "Element" && was.tag === node.tag && was.elementKey === node.elementKey;
// A missing key is a runtime error, not a type error, so the message names the fix.
const keyHint = (name, node) => node.key === "" ? `. A child without a key must be the only ${name} where it is rendered: give each ${name} its own \`key\`` : `. Give each ${name} its own \`key\``;
const place = (paths, name) => {
  const placed = paths.placed ??= new Set();
  if (placed.has(name)) {
    throw new Error(`${pathAt(paths.at)} places its slot ${name} twice`);
  }
  placed.add(name);
};
/** Counts the outlets in what a view passes to a child's slot: placing them there forwards them. */
const visitPlaced = (paths, input) => {
  if (input === null || typeof input !== "object") return;
  if (Array.isArray(input)) {
    for (const item of input) visitPlaced(paths, item);
    return;
  }
  const node = input;
  if (node._tag === "Outlet") place(paths, node.name);else if (node._tag === "Element") {
    for (const child of node.children) visitPlaced(paths, child);
  } else if (node._tag === "Child" && node.slots !== undefined) {
    for (const name in node.slots) visitPlaced(paths, node.slots[name]);
  }
};
/**
 * Throws when `fallback`, shown in place of the child `replaced`, renders a child
 * at a path that another child holds: one of the view's, or a child of a
 * fallback already shown in this render. A fallback's children are the
 * parent's children, so they share its paths. Only `replaced`'s own path is
 * free, since the child that failed there is gone.
 *
 * @internal
 */
export const checkFallbackPaths = (paths, replaced, fallback) => {
  visit(paths, fallback, replaced, `, in the fallback of ${segment(replaced)}`);
};
/**
 * Throws when two of `written`, the paths of one author's view, of each
 * closure it gave a headless child and of the content it passed for a child's
 * slots, place one of the author's slots between them. Each tree's own are checked as it renders.
 *
 * @internal
 */
export const checkAuthorPlacements = (at, written) => {
  if (written.length < 2) return;
  const taken = new Set();
  for (const paths of written) {
    if (paths.placed === undefined) continue;
    for (const name of paths.placed) {
      if (taken.has(name)) {
        throw new Error(`${pathAt(at)} places its slot ${name} twice, in the view it gives ${pathAt(paths.at)}`);
      }
      taken.add(name);
    }
  }
};
/** @internal */
export const checkAuthorWrites = (at, written) => {
  if (written.length < 2) return;
  const taken = new Set();
  for (const paths of written) {
    if (paths.paths === undefined) continue;
    for (const byKey of paths.paths.values()) {
      for (const child of byKey.values()) {
        if (child.alive === undefined) continue;
        const named = segment(child);
        if (taken.has(named)) {
          throw new Error(`${pathAt(at)} writes ${named} twice in one render`);
        }
        taken.add(named);
      }
    }
  }
};
//# sourceMappingURL=paths.js.map