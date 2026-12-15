import * as internal from "../internal/play.js";
/**
 * Mounts `component` on `TestHost` with `props`, settles, and returns a
 * cursor over it, for the life of the current Scope.
 *
 * **Details**
 *
 * `props` may be an Effect, such as `Router.props(AppRoute)` under
 * `Router.memory`, as with `TestHost.mount`. The Layers come from the
 * test's environment, `TestHost.layer()` included.
 *
 * When the scope closes with a success, the end check settles once more, so
 * a crash, an unhandled child failure or a query problem after the last step
 * still fails the test, and so does an ignored interaction nothing
 * acknowledged. Work still asleep on
 * the clock or waiting outside the app doesn't fail it: read
 * `play.root.pending()` to assert on that. When the scope closes with a
 * failure the end check doesn't run.
 *
 * **Gotchas**
 *
 * Provide `TestHost.layer()` beneath the app's Layers, or a step can settle
 * before their fibers have run: see `TestHost.layer`.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (component, props) => internal.custom({
  module: "Play",
  caller: make,
  start: {
    component,
    props
  },
  steps: () => ({})
});
/**
 * Mounts a `Case` on `TestHost`, sends its messages, settles, and returns
 * a cursor over it, for the life of the current Scope.
 *
 * **Details**
 *
 * The root starts from the case's `model` when it has one, and the case's
 * `layer` is built in the current Scope and provided around the mount.
 * What the case still needs comes from the test's environment. Otherwise it
 * is `make`, end check included.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const fromCase = c => internal.custom({
  module: "Play",
  caller: fromCase,
  start: c,
  steps: () => ({})
});
/**
 * Returns an Effect that mounts `start` on `TestHost` and creates a Play
 * with custom host steps. Methods returned by `steps` replace any built-in
 * methods with the same name and should not rely on `this`.
 *
 * Build interactions with `driver.step` to settle between events, track
 * ignored interactions and report failures at the test's call site.
 * Call `custom` directly in the host module's constructor so the scope's
 * final ignored-interaction check also points to the test.
 *
 * Use `around` to allocate state and provide host services for each run.
 * It wraps mounting and step creation inside the `Case`'s layer, so both
 * see that layer's services. Have `steps` read state from those services
 * to keep repeated executions independent.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const custom = internal.custom;
//# sourceMappingURL=Play.js.map