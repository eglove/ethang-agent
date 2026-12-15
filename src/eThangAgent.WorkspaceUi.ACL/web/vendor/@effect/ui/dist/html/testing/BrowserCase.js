/**
 * Mounts a `Case` in a real document, as the workbench page of
 * `DevToolsVite.plugin` does.
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as hot from "#hot";
import * as Effect from "effect/Effect";
import * as caseRun from "../../internal/caseRun.js";
import { afterCommit } from "../../internal/refs.js";
import * as BrowserHost from "../BrowserHost.js";
/**
 * Mounts `c` into `container`, sends its messages, and returns the root
 * after the DOM commit. The current Scope owns the mount.
 *
 * **Details**
 *
 * The root starts from the case's `model` when it has one, and the case's
 * `layer` is built in the current Scope and provided around the mount.
 * Messages are sent in order, as with `Play.fromCase`. The Effect waits
 * for the following commit, including a held view transition, but not for
 * in-flight Commands.
 *
 * A full reload starts the case over rather than replaying messages onto
 * a saved Model. In-place hot reload still updates the mounted component.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const mount = (c, container) => Effect.tap(caseRun.mount(c, Effect.suspend(() => {
  const component = c.component;
  return BrowserHost.mountRoot(component, c.props, container, {
    hot: caseRun.session(c, hot.open(component, container))
  }, undefined);
})), root => Effect.callback(resume => {
  const tree = root.instance.tree;
  afterCommit(tree, () => resume(Effect.void));
}));
//# sourceMappingURL=BrowserCase.js.map