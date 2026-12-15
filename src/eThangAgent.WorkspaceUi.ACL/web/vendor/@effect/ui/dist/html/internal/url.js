/** URL scheme rules shared by `Markdown` and the HTML renderers. */
import { isCustomTag } from "./elements.js";
// oxlint-disable-next-line no-control-regex
const ignored = /[\u0000-\u0020]/g;
const schemePattern = /^[a-zA-Z][a-zA-Z0-9+.-]*$/;
/**
 * The lowercase scheme of `url`, ignoring ASCII controls and spaces, or
 * `undefined` when no scheme is recognized.
 *
 * @internal
 */
export const scheme = url => {
  const colon = url.indexOf(":");
  if (colon === -1) return undefined;
  const found = url.slice(0, colon).replace(ignored, "");
  return schemePattern.test(found) ? found.toLowerCase() : undefined;
};
const isScript = url => {
  const found = scheme(url);
  return found === "javascript" || found === "vbscript";
};
const attributes = /*#__PURE__*/new Set(["href", "src", "action", "formaction", "xlink:href", "data"]);
// Match case-insensitively because the HTML parser folds tag names.
const animation = /^(set|animate(transform)?)$/i;
const properties = /*#__PURE__*/new Set(["href", "src", "action", "formAction", "data"]);
/**
 * Whether `value` is blocked for the normalized attribute `name` of `tag`.
 * Animation checks do not depend on `attributeName`, which can change
 * independently of the value.
 *
 * @internal
 */
export const blockedAttribute = (tag, name, value) => attributes.has(name) ? isScript(value) : name === "values" ? animation.test(tag) && value.split(";").some(isScript) : (name === "to" || name === "from" || name === "by") && animation.test(tag) && isScript(value);
/**
 * Whether a URL is blocked for property `name` of a built-in `tag`.
 *
 * @internal
 */
export const blockedProperty = (tag, name, value) => typeof value === "string" && properties.has(name) && !isCustomTag(tag) && isScript(value);
//# sourceMappingURL=url.js.map