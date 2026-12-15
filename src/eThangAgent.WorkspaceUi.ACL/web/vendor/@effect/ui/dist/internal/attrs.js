/**
 * An own attribute, so names like `constructor` don't read the prototype.
 *
 * @internal
 */
export const own = (values, name) => values !== undefined && Object.hasOwn(values, name) ? values[name] : undefined;
/**
 * Tests values against `expected`. A RegExp is copied once and rewound before
 * each test, so `g` and `y` flags carry no state.
 *
 * @internal
 */
export const matcher = expected => {
  if (typeof expected === "string") return value => value === expected;
  const pattern = new RegExp(expected);
  return value => {
    pattern.lastIndex = 0;
    return pattern.test(value);
  };
};
//# sourceMappingURL=attrs.js.map