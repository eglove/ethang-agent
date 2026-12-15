/**
 * Default host operations for server rendering and test doubles.
 *
 * @internal
 */
export const noopHost = {
  focus: () => {},
  blur: () => {},
  scrollIntoView: () => {},
  measure: () => ({
    x: 0,
    y: 0,
    width: 0,
    height: 0,
    top: 0,
    right: 0,
    bottom: 0,
    left: 0
  }),
  select: () => {},
  requestSubmit: () => false,
  showPicker: () => false
};
//# sourceMappingURL=noopHost.js.map