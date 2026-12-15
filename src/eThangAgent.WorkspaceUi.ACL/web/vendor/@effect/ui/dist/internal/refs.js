import * as Effect from "effect/Effect";
import * as Option from "effect/Option";
/** @internal */
export const afterCommit = (tree, f) => {
  if (tree.scheduled) (tree.committed ??= []).push(f);else f();
};
const find = (rec, key, inst) => {
  const view = rec.v;
  if (view._tag === "Element") {
    if (rec.inst === inst && view.refKey === key) return rec.node;
    const owned = view.owned;
    if (owned !== undefined) {
      for (let index = 0; index < owned.length; index++) {
        const layer = owned[index];
        if (layer.owner === inst && layer.refKey === key) return rec.node;
      }
    }
  } else if (view._tag === "Child" && rec.kids === undefined) {
    if (view.view !== undefined) {
      const rendered = rec.inst.rendered;
      return rendered === undefined ? undefined : find(rendered, key, inst);
    }
    const placed = rec.inst.placed;
    if (placed === undefined) return undefined;
    for (const entry of placed.values()) {
      const found = findIn(entry.rec.kids, key, inst);
      if (found !== undefined) return found;
    }
    return undefined;
  }
  return findIn(rec.kids, key, inst);
};
const findIn = (kids, key, inst) => {
  if (kids === undefined) return undefined;
  for (let index = 0; index < kids.length; index++) {
    const found = find(kids[index], key, inst);
    if (found !== undefined) return found;
  }
  return undefined;
};
/** @internal */
export const refsOf = inst => ({
  lookup: ref => Effect.callback(resume => afterCommit(inst.tree, () => {
    const rendered = inst.closed ? undefined : inst.rendered;
    resume(Effect.succeed(Option.fromUndefinedOr(rendered === undefined ? undefined : find(rendered, ref.key, inst))));
  }))
});
//# sourceMappingURL=refs.js.map