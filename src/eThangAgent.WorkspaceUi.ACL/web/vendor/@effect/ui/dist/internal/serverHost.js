/** @internal */
export const node = {};
const same = () => node;
const noop = () => {};
/** @internal */
export const host = {
  createElement: same,
  createText: same,
  createContainer: same,
  setText: noop,
  setAttr: noop,
  setProp: noop,
  setEvents: noop,
  insert: noop,
  remove: noop,
  parentOf: same,
  nextOf: () => null,
  runsMounts: false
};
//# sourceMappingURL=serverHost.js.map