/**
 * A radix-tree HTTP router used by the unstable HTTP routing modules.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as internal from "./FindMyWay/internal/router.js";
/**
 * Router configuration that turns off path normalization and matches static
 * route text literally.
 *
 * **When to use**
 *
 * Use when a reverse proxy or gateway authorizes requests by path prefix and
 * the router must not resolve a different spelling of that path to a route.
 *
 * **Details**
 *
 * It sets `caseSensitive: true`, `ignoreTrailingSlash: false`,
 * `ignoreDuplicateSlashes: false`, `useSemicolonDelimiter: false`, and
 * `decodeStaticPath: false`. A route then matches only when each of its
 * segments without parameters, and the text before the first parameter in
 * each other segment, appears character for character in the request path.
 * Spread it to override individual fields.
 *
 * **Gotchas**
 *
 * Parameter values are still percent-decoded, so a path rule that overlaps a
 * parameter segment, such as `/files/secret` against `/files/:name`, can
 * still be reached as `/files/%73ecret`. Encoded separators such as `%2F` in
 * parameter values are decoded too, and text after a parameter in the same
 * segment is matched after decoding, so `/files/:name.png` also matches
 * `/files/a%2Epng`.
 *
 * @see {@link RouterConfig}
 * @stability unstable
 * @category constants
 * @since 4.0.0
 */
export const strictConfig = {
  caseSensitive: true,
  ignoreTrailingSlash: false,
  ignoreDuplicateSlashes: false,
  useSemicolonDelimiter: false,
  decodeStaticPath: false
};
/**
 * Creates an empty mutable router.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = internal.make;
//# sourceMappingURL=FindMyWay.js.map