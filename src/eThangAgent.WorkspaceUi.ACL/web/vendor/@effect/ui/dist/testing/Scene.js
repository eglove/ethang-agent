import { checkChildPaths, checkFallbackPaths } from "../internal/paths.js";
import * as internal from "../internal/scene.js";
import * as cursor from "../internal/steps.js";
import * as engine from "../internal/story.js";
import * as View from "../View.js";
/**
 * Starts a scene: `init` with `props`, as a cursor in a scope. The test
 * calls steps on the cursor and reads the view from it.
 *
 * **Details**
 *
 * When the scope closes with a success, the end check runs: it fails on
 * anything pending, kept or exempt included, on a query with no result
 * unless `keepPending` named it, on a mount not acknowledged, and on any
 * event, send or ignored interaction not acknowledged. When the scope closes
 * with a failure the end check doesn't run, so a failed test reports only
 * its own failure. `it.effect` from `@effect/vitest` provides the scope,
 * which closes at the end of the test.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (component, props, options) => cursor.scoped(make, () => internal.begin(internal.SceneCursor, "Scene", component, props, options));
/**
 * The cursor after `init`. Its steps follow the acknowledgement rule, but
 * nothing checks what's pending or unacknowledged at the end.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const start = (component, props, options) => internal.begin(internal.SceneCursor, "Scene", component, props, options);
/**
 * The children declared in a view, optionally filtered by component or
 * feature service.
 *
 * @stability experimental
 * @category queries
 * @since 0.1.0
 */
export const children = (view, component) => engine.children(view, component);
/**
 * What a child of `child` shows for `result`: its `fallback` evaluated with an
 * `AsyncResult.Initial` or `AsyncResult.Failure`, or `undefined` without one.
 * The child is the one without a key, or the one at `key`.
 * Throws, as the runtime fails the parent, if the fallback renders two
 * children at one path, or a child at the path of another child of
 * the view, closure or slot content that declared the child. It sees one fallback, so it can't check two shown at once, as the
 * runtime does.
 *
 * @stability experimental
 * @category queries
 * @since 0.1.0
 */
export const fallback = (view, component, ...args) => {
  const [key, result] = args.length === 1 ? [undefined, args[0]] : args;
  const {
    child,
    scope
  } = engine.findChild(view, component, key, "Scene.fallback");
  if (child.fallback === undefined) return undefined;
  const node = View.toNode(child.fallback(result));
  // As the runtime does: the fallback's children share the paths of the view, closure or slot content
  // that declared the child. A view no scene expanded is one such view.
  checkFallbackPaths(scope?.("Scene.fallback") ?? checkChildPaths("Scene.fallback", view), child, node);
  return node;
};
//# sourceMappingURL=Scene.js.map