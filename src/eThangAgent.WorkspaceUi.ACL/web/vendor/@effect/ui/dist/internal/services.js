import * as Context from "effect/Context";
/** @internal */
export const Renderer = /*#__PURE__*/Context.Service("@effect/ui/Renderer");
/** @internal */
export const Refs = /*#__PURE__*/Context.Service("@effect/ui/Renderer/Refs");
/**
 * Builds a root's phase timing from its context. `Renderer.slowPhases` sets
 * it, and without it the kernel times nothing.
 *
 * @internal
 */
export const SlowPhases = /*#__PURE__*/Context.Reference("@effect/ui/Renderer/SlowPhases", {
  defaultValue: () => undefined
});
/**
 * Gets each child failure nothing handles. Only `TestHost` provides it.
 *
 * @internal
 */
export const Unhandled = /*#__PURE__*/Context.Service("@effect/ui/internal/Unhandled");
/**
 * A `Router.prefetch` Subscription carries its declaration under this key.
 * The runtime reads it at every `subscriptions` run and runs no Stream for it.
 *
 * @internal
 */
export const prefetch = /*#__PURE__*/Symbol.for("@effect/ui/Router/prefetch");
/** @internal */
export const RootHooks = /*#__PURE__*/Context.Service("@effect/ui/internal/RootHooks");
/** @internal */
export const CurrentRoot = /*#__PURE__*/Context.Reference("@effect/ui/internal/CurrentRoot", {
  defaultValue: () => () => undefined
});
/**
 * A Subscription may carry a function under this key. No Stream runs on the
 * server, so there the runtime calls it once per render, for the root's
 * Subscriptions only, with the root's context and the problems sink.
 *
 * @internal
 */
export const onServer = /*#__PURE__*/Symbol.for("@effect/ui/Subscription/onServer");
/**
 * A Subscription may carry a function under this key, which the runtime calls
 * instead of running its Stream. It attaches `emit` to its source and returns
 * `initial`, run on the scheduler as the Stream would start, and `close`, run
 * when the Subscription stops. `emit` dispatches synchronously, unless the
 * Subscription has stopped, and then the message is dropped. It calls
 * `accepted` right before a dispatch, and never for a dropped message. A
 * defect in the Subscription's own code goes to `fail`, which fails the
 * subscribing instance as a failed Stream would, so it never reaches the
 * source. It returns `undefined` when it can't attach, and the runtime runs
 * the Stream instead.
 *
 * `enter` renders the dirty ancestors, then calls `f` with the key's latest
 * declaration, unless the Subscription has stopped. `emit` enters the same
 * way. A source that calls user code, such as `HtmlSubscription.onDocument`'s
 * handler, does so inside `enter`, so a stale declaration never runs.
 *
 * `drawn` is `false` while the instance, or a component above it, is a
 * kept child that isn't drawn.
 *
 * `Router.subscription` uses it, so a navigation reaches the root inside the
 * flush whose Command made it.
 *
 * @internal
 */
export const direct = /*#__PURE__*/Symbol.for("@effect/ui/Subscription/direct");
/**
 * Whether a Command is a navigation, which the runtime runs in the deferred
 * work of the flush that issued it rather than on the scheduler: `Push`,
 * `Replace`, `PatchSearch`, `Back`, `Forward` and `Load`, whose names
 * share the prefix.
 *
 * @internal
 */
export const isNavigation = command => command.service !== undefined && command.name.startsWith("@effect/ui/Router/");
/**
 * Runs marked Commands after render commit, without yielding to the scheduler.
 *
 * @internal
 */
export const onCommit = /*#__PURE__*/Symbol.for("@effect/ui/Command/onCommit");
/** @internal */
export const isOnCommit = command => command[onCommit] === true;
//# sourceMappingURL=services.js.map