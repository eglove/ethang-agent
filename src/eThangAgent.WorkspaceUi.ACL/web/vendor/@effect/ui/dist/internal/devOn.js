import { checkChildPaths, checkContentPaths, checkFallbackPaths } from "./paths.js";
export const dev = true;
export const checkKeys = (path, views) => {
  let seen;
  for (let index = 0; index < views.length; index++) {
    const view = views[index];
    if (view._tag !== "Element" || view.elementKey === undefined) continue;
    const key = view.tag + "[" + view.elementKey + "]";
    if ((seen ??= new Set()).has(key)) {
      throw new Error(path + ": two siblings share the key " + key);
    }
    seen.add(key);
  }
};
export const checkPaths = (inst, tree) => {
  const placed = checkChildPaths(inst.path, tree).placed;
  if (placed === undefined) placedBy.delete(inst);else placedBy.set(inst, placed);
  const at = inst.at;
  if (at === undefined || at.v.view === undefined) {
    return undefined;
  }
  const author = inst.parent;
  if (authors.has(author)) return undefined;
  authors.add(author);
  return author;
};
const placedBy = /*#__PURE__*/new WeakMap();
const authors = /*#__PURE__*/new Set();
export const checkPlaced = author => {
  authors.delete(author);
  if (author.closed || author.rendered === undefined) return;
  const taken = new Set(placedBy.get(author));
  const visit = rec => {
    const view = rec.v;
    if (view._tag === "Child") {
      if (rec.kids !== undefined || view.view === undefined) return;
      const inst = rec.inst;
      for (const name of placedBy.get(inst) ?? []) {
        if (taken.has(name)) {
          throw new Error(author.path + " places its slot " + name + " twice, in the view it gives " + inst.path);
        }
        taken.add(name);
      }
      if (inst.rendered !== undefined) visit(inst.rendered);
    } else if (view._tag === "Element" && rec.kids !== undefined) {
      for (const kid of rec.kids) visit(kid);
    }
  };
  visit(author.rendered);
};
export const checkContent = (path, views) => {
  if (views.length > 1) checkKeys(path, views);
  checkContentPaths(path, views);
};
export const checkShown = (path, recs, content) => {
  const paths = checkContentPaths(path, recs.map(rec => rec.v));
  for (let index = 0; index < recs.length; index++) {
    shownIn(paths, recs[index], content === true);
  }
};
const shownIn = (paths, rec, content) => {
  const view = rec.v;
  const kids = rec.kids;
  if (kids === undefined || view._tag === "Outlet") return;
  if (view._tag === "Child") {
    if (content && view.alive !== undefined) return;
    checkFallbackPaths(paths, view, kids[0].v);
    shownIn(paths, kids[0], content);
  } else {
    for (let index = 0; index < kids.length; index++) {
      shownIn(paths, kids[index], content);
    }
  }
};
export const checkLayers = (inst, layers) => {
  const set = new Set();
  for (const layer of layers) {
    const owner = layer.owner;
    if (owner?.closed) {
      throw new Error(inst.path + ": a part of " + owner.path + " was applied outside its view");
    }
    for (const event in layer.eventOptions) {
      const option = layer.eventOptions[event];
      for (const key in option) {
        if (key === "preventDefault" || option[key] === undefined) continue;
        if (set.has(event + " " + key)) {
          throw new Error(inst.path + ": two owners set the " + key + " option of " + event + " on one element");
        }
        set.add(event + " " + key);
      }
    }
  }
};
export const checkFallback = (path, view) => {
  if (view.fallback === undefined) {
    throw new Error(path + ": " + view.component.key + " isn't available, because a Layer above it is still building or failed. Pass `fallback`.");
  }
};
export const checkDeclarer = (inst, view) => {
  if (inst.parent === undefined) {
    throw new Error(inst.path + " places the slot " + view.name + ", and is a root");
  }
};
//# sourceMappingURL=devOn.js.map