/**
 * `text` percent-decoded, or `undefined` if it isn't valid percent-encoding.
 *
 * @internal
 */
export const decodeComponent = text => {
  try {
    return decodeURIComponent(text);
  } catch {
    return undefined;
  }
};
/**
 * Decodes a search key or value, treating `+` as a space. Returns `undefined`
 * for invalid percent-encoding.
 *
 * @internal
 */
export const decodeSearchComponent = text => decodeComponent(text.replaceAll("+", " "));
/**
 * Encodes a search key or value as `application/x-www-form-urlencoded`.
 *
 * @internal
 */
export const encodeSearchComponent = text => encodeURIComponent(text).replace(/%20|[!'()~]/g, found => found === "%20" ? "+" : `%${found.charCodeAt(0).toString(16).toUpperCase()}`);
/**
 * The raw search pairs of `url` whose keys aren't in `keys`, as written and in order.
 *
 * @internal
 */
export const pairsWithout = (url, keys) => {
  const at = url.indexOf("?");
  if (at < 0) return [];
  return url.slice(at + 1).split("&").filter(pair => {
    const end = pair.indexOf("=");
    const key = decodeSearchComponent(end < 0 ? pair : pair.slice(0, end));
    return pair !== "" && (key === undefined || !keys.has(key));
  });
};
/**
 * The URL with the raw `pairs` appended to its search.
 *
 * @internal
 */
export const withPairs = (url, pairs) => pairs.length === 0 ? url : `${url}${url.includes("?") ? "&" : "?"}${pairs.join("&")}`;
/**
 * The URL a resolved one is replaced with, on the server and in the Router: a redirect or a
 * trailing slash becomes the printed route, and search params dropped as invalid are removed, the
 * others kept as written. Anything else keeps its URL.
 *
 * @internal
 */
export const canonical = (routes, resolved, url) => {
  if (resolved.redirected) return routes.print(resolved.route);
  const at = url.indexOf("?");
  if (at < 0 || resolved.invalid.length === 0) return url;
  return withPairs(url.slice(0, at), pairsWithout(url, new Set(resolved.invalid)));
};
//# sourceMappingURL=url.js.map