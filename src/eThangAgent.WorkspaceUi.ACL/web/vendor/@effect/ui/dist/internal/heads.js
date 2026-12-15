/** @internal */
export let loaded;
/** @internal */
export const load = start => {
  loaded = start;
};
/** @internal */
export let html;
/** @internal */
export const loadHtml = fold => {
  html = fold;
};
const customFolds = /*#__PURE__*/new WeakMap();
/** @internal */
export const hasCustomFold = tree => (customFolds.get(tree) ?? 0) > 0;
/** @internal */
export const trackFold = inst => {
  const tree = inst.tree;
  customFolds.set(tree, (customFolds.get(tree) ?? 0) + 1);
  (inst.closers ??= []).push(() => customFolds.set(tree, customFolds.get(tree) - 1));
};
/** @internal */
export const emptyHtml = {
  title: undefined,
  meta: [],
  links: [],
  jsonLd: [],
  html: {
    lang: undefined,
    dir: undefined,
    class: [],
    data: {}
  },
  body: {
    class: [],
    data: {}
  }
};
//# sourceMappingURL=heads.js.map