/** The DOM's space, shared by `Renderer.mount` and `BrowserHost.mount`. @internal */
export const dom = /*#__PURE__*/new Map();
const spaces = /*#__PURE__*/new WeakMap();
/** @internal */
export const mountsOf = host => {
  let mounts = spaces.get(host);
  if (mounts === undefined) spaces.set(host, mounts = new Map());
  return mounts;
};
/** Adds `by` to the live mounts in `container`. @internal */
export const count = (mounts, container, by) => {
  const live = (mounts.get(container) ?? 0) + by;
  if (live === 0) mounts.delete(container);else mounts.set(container, live);
};
/**
 * Returns a lookup of the instance of `root` that owns a node. Calls share
 * an index of each sibling list. `exclude` rejects nodes that mustn't fall
 * back to a rendered ancestor's owner.
 *
 * @internal
 */
export const lookup = (root, exclude) => {
  const inst = root.instance;
  const parentOf = inst.tree.host.parentOf;
  const levels = new Map();
  const level = recs => {
    let byNode = levels.get(recs);
    if (byNode === undefined) {
      levels.set(recs, byNode = new Map());
      byNodeOf(recs, byNode);
    }
    return byNode;
  };
  return node => {
    if (inst.closed || inst.rendered === undefined) return undefined;
    const path = [];
    for (let at = node; at !== root.container; at = parentOf(at)) {
      if (at == null) return undefined;
      path.push(at);
    }
    let found;
    let depth = -1;
    for (let recs = inst.rendered; recs !== undefined; recs = found.kids) {
      const byNode = level(recs);
      const hit = path.findIndex(at => byNode.has(at));
      if (hit < 0) break;
      found = byNode.get(path[depth = hit]);
    }
    if (found === undefined) return undefined;
    // Another root's nodes don't fall back to this root's elements.
    for (let i = 0; i < depth; i++) {
      if (exclude?.(path[i]) || root.mounts.has(path[i + 1])) return undefined;
    }
    // Composed parts each add a layer; the outermost owner is the one the view used.
    const layers = found.v.owned;
    return layers?.length ? layers.reduce((outer, layer) => layer.owner.path.length < outer.path.length ? layer.owner : outer, layers[0].owner) : found.inst;
  };
};
const byNodeOf = (recs, byNode) => {
  for (const rec of Array.isArray(recs) ? recs : [recs]) {
    const inner = rec.kids ?? rec.inst?.rendered;
    if (rec.node !== undefined) byNode.set(rec.node, rec);else if (inner !== undefined) byNodeOf(inner, byNode);
  }
};
//# sourceMappingURL=owners.js.map