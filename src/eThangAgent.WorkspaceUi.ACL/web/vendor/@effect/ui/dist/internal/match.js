import { segment } from "./paths.js";
/**
 * Whether a node is matched among its siblings by key: a child, an outlet,
 * or an element with a key. Any other node is matched by position.
 *
 * @internal
 */
const isKeyed = view => view._tag === "Child" || view._tag === "Outlet" || view._tag === "Element" && view.elementKey !== undefined;
/**
 * A keyed node's key among its siblings.
 *
 * @internal
 */
const keyOf = view => view._tag === "Child" ? "c:" + segment(view) : view._tag === "Outlet" ? "o:" + view.name : "e:" + view.tag + "[" + view.elementKey + "]";
/**
 * Whether `view`, once matched with `old`, patches it rather than replacing
 * it: an element of the same tag, a child of the same component, an outlet
 * of the same name, or text.
 *
 * @internal
 */
export const same = (old, view) => {
  switch (old._tag) {
    case "Child":
      return view._tag === "Child" && old.component === view.component;
    case "Element":
      return view._tag === "Element" && old.tag === view.tag;
    case "Text":
      return view._tag === "Text";
    case "Outlet":
      return view._tag === "Outlet" && old.name === view.name;
  }
};
/**
 * Whether `view` patches `old` where one node replaces another, as a view's
 * root does: the same kind of node, keyed alike, with the same key.
 *
 * @internal
 */
export const patches = (old, view) => same(old, view) && isKeyed(old) === isKeyed(view) && (!isKeyed(view) || keyOf(old) === keyOf(view));
/**
 * For each of `news`, the index of the old node it patches, or -1 when it's
 * created. Mirrors the runtime's sibling matching so Scene preserves the
 * same mounts.
 *
 * @internal
 */
export const matchSiblings = (olds, news) => {
  let start = 0;
  let oldEnd = olds.length - 1;
  let end = news.length - 1;
  while (start <= oldEnd && start <= end && patches(olds[start], news[start])) start++;
  while (start <= oldEnd && start <= end && patches(olds[oldEnd], news[end])) {
    oldEnd--;
    end--;
  }
  let byKey;
  for (let index = start; index <= oldEnd; index++) {
    const old = olds[index];
    if (isKeyed(old)) (byKey ??= new Map()).set(keyOf(old), index);
  }
  return news.map((view, index) => {
    if (index < start) return index;
    if (index > end) return index + olds.length - news.length;
    if (isKeyed(view)) {
      const found = byKey?.get(keyOf(view));
      if (found === undefined || !same(olds[found], view)) return -1;
      // A second node with the key is created: the runtime throws on it.
      byKey.delete(keyOf(view));
      return found;
    }
    return index <= oldEnd && patches(olds[index], view) ? index : -1;
  });
};
//# sourceMappingURL=match.js.map