/** Shared attribute rules for head tags and document ownership markers. */
import { attributeName } from "../../internal/attributeName.js";
import { emptyHtml } from "../../internal/heads.js";
import * as url from "./url.js";
/** @internal */
export const marker = "data-eui";
/** @internal */
export const name = name => {
  const normalized = attributeName(name, false);
  return normalized === marker ? undefined : normalized;
};
/** Canonical names with last-write wins, without script URLs; the ownership marker is host-managed. @internal */
export const normalize = pairs => {
  const out = new Map();
  for (const [key, value] of pairs) {
    const normalized = name(key);
    if (normalized === undefined) continue;
    if (url.blockedAttribute("", normalized, value)) out.delete(normalized);else out.set(normalized, value);
  }
  return [...out];
};
/** The attributes of a meta or link tag, in a stable order, without the marker. @internal */
export const attributes = entry => {
  if (entry._tag === "Meta") {
    return [entry.name !== undefined ? ["name", entry.name] : ["property", entry.property], ["content", entry.content]];
  }
  const out = [];
  for (const [name, value] of Object.entries(entry.attributes)) {
    if (value !== undefined) out.push([name, value]);
  }
  return out;
};
/** The head with no entries. @internal */
export const empty = emptyHtml;
//# sourceMappingURL=headAttributes.js.map