export const pointerTypeOf = event => {
  const type = event.pointerType;
  return type === "mouse" || type === "touch" || type === "pen" || type === "" ? type : undefined;
};
export const modifiers = event => {
  const e = event;
  return {
    shift: e.shiftKey === true,
    ctrl: e.ctrlKey === true,
    alt: e.altKey === true,
    meta: e.metaKey === true
  };
};
//# sourceMappingURL=pointer.js.map