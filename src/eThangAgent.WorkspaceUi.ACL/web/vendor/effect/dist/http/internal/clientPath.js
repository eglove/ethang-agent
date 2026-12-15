import * as Context from "../../Context.js";
import * as Redactable from "../../Redactable.js";
import { stripSearchAndHash } from "./urlParams.js";
/** @internal */
export const CurrentClientPath = /*#__PURE__*/Context.Reference("effect/http/internal/clientPath/CurrentClientPath", {
  defaultValue: () => undefined
});
/** @internal */
export const currentClientPath = () => Context.get(globalThis[Redactable.currentFiberTypeId]?.context ?? Context.empty(), CurrentClientPath);
/**
 * Replaces the path of a URL with its redacted form. A pathname that does not
 * match the expected sent pathname is replaced by `/REDACTED`.
 *
 * @internal
 */
export const redactClientPath = (url, path) => {
  if (path.redacted === undefined) return url;
  const head = stripSearchAndHash(url);
  const origin = /^[a-z][a-z\d+.-]*:\/\/[^/]*/i.exec(head)?.[0] ?? "";
  const pathname = head.slice(origin.length);
  if (pathname === path.redacted) return url;
  const tail = url.slice(head.length);
  return origin + (pathname === path.sent ? path.redacted : "/REDACTED") + tail;
};
/**
 * The declared path of a request, while its URL still ends with the path the
 * client built. Base URL prefixes keep it, path rewrites drop it.
 *
 * @internal
 */
export const urlTemplate = (url, path) => path?.template !== undefined && stripSearchAndHash(url).endsWith(path.path) ? path.template : undefined;
/** @internal */
export const withoutTemplate = path => path?.template === undefined ? path : {
  sent: path.sent,
  redacted: path.redacted
};
//# sourceMappingURL=clientPath.js.map