const holds = /*#__PURE__*/new WeakMap();
/** @internal */
export const going = fiber => fiber.pollUnsafe() === undefined;
/** @internal */
export const heldBy = inst => (holds.get(inst) ?? []).filter(going);
/** @internal */
export const hold = (inst, fibers) => {
  if (fibers.length === 0) return;
  for (let at = inst; at !== undefined; at = at.parent) {
    holds.set(at, [...heldBy(at), ...fibers]);
  }
};
//# sourceMappingURL=closing.js.map