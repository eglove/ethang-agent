/** @internal */
export function cannotCoerce() {
  throw new Error("Code fragments must be rendered by their module");
}
function append(value, parts) {
  if (value === undefined || value === null || value === false || value === "") return;
  if (Array.isArray(value)) {
    for (const item of value) append(item, parts);
  } else {
    parts.push(typeof value === "number" ? String(value) : value);
  }
}
/** @internal */
export function code(strings, ...values) {
  const parts = [];
  for (let i = 0; i < strings.length; i++) {
    append(strings[i], parts);
    append(values[i], parts);
  }
  return {
    _tag: "Parts",
    parts,
    toString: cannotCoerce
  };
}
/** @internal */
export function join(values, separator) {
  const parts = [];
  for (let i = 0; i < values.length; i++) {
    if (i > 0) parts.push(separator);
    append(values[i], parts);
  }
  return {
    _tag: "Parts",
    parts,
    toString: cannotCoerce
  };
}
/** @internal */
export function deferred(render) {
  return {
    _tag: "Deferred",
    render,
    toString: cannotCoerce
  };
}
/** @internal */
export function literal(value) {
  if (typeof value === "string") return JSON.stringify(value);
  if (typeof value === "bigint") return `${value}n`;
  if (typeof value === "number") {
    if (Number.isNaN(value)) return "globalThis.NaN";
    if (value === Infinity) return "globalThis.Infinity";
    if (value === -Infinity) return "-globalThis.Infinity";
    if (Object.is(value, -0)) return "-0";
  }
  return String(value);
}
//# sourceMappingURL=codegen.js.map