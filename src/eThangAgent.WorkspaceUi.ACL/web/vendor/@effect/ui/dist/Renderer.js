/**
 * The renderer: mounts a component tree on a `Host` and keeps it in step with
 * each instance's Model.
 *
 * Rendering is a virtual DOM bounded by components. A message re-runs only the
 * view of the instance that received it, and the diff against its last view
 * stops at a child: a child's nodes belong to the child, and the parent only
 * places, moves or removes them. A child re-renders only when its props change,
 * compared shallowly. Dirty instances render in one flush, parents before
 * children.
 *
 * One render comes before its flush: a message or a query result for an
 * instance renders the dirty instances above it first, so its `update` reads
 * current props. The instance's own view still waits for the flush.
 *
 * The renderer only talks to a `Host`, which the `Renderer` service provides,
 * so switching target is a Layer swap. `Host` is public so third parties can
 * implement one.
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Cause from "effect/Cause";
import * as Clock from "effect/Clock";
import * as Context from "effect/Context";
import * as Duration from "effect/Duration";
import * as Effect from "effect/Effect";
import * as Layer from "effect/Layer";
import * as Predicate from "effect/Predicate";
import * as Schema from "effect/Schema";
import * as SchemaTransformation from "effect/SchemaTransformation";
import * as owners from "./internal/owners.js";
import * as runtime from "./internal/runtime.js";
import * as services from "./internal/services.js";
/**
 * The `Renderer` service.
 *
 * @stability experimental
 * @category services
 * @since 0.1.0
 */
export const Renderer = services.Renderer;
/**
 * Provides a `Host` to mount on.
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const layer = host => Layer.succeed(Renderer, {
  host
});
/**
 * Declares a ref. A vocabulary wraps this to type the node by tag.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const ref = name => refAt(name, name);
const refAt = (name, key) => ({
  name,
  key,
  at: row => refAt(name, `${key}[${row}]`)
});
const isRef = u => Predicate.hasProperty(u, "name") && typeof u.name === "string" && Predicate.hasProperty(u, "key") && typeof u.key === "string" && Predicate.hasProperty(u, "at") && typeof u.at === "function";
/**
 * The Schema of a ref in a Command's `args`: it encodes to the ref's `key`.
 *
 * **Details**
 *
 * The log shows a ref Command's args through it. Decoding a key gives a ref
 * with that key, named by the part before any `at` keys.
 *
 * **Gotchas**
 *
 * The name is read up to the first `[`, so a ref whose name contains `[`
 * decodes with a shorter name. Its `key` is still exact, and the runtime
 * resolves refs by key.
 *
 * @stability experimental
 * @category schemas
 * @since 0.1.0
 */
export const Ref = /*#__PURE__*/Schema.String.pipe(/*#__PURE__*/Schema.decodeTo(/*#__PURE__*/Schema.declare(isRef, {
  expected: "Renderer.Ref"
}), /*#__PURE__*/SchemaTransformation.transform({
  decode: key => {
    const at = key.indexOf("[");
    return refAt(at < 0 ? key : key.slice(0, at), key);
  },
  encode: ref => ref.key
})));
/**
 * The `Refs` service.
 *
 * @stability experimental
 * @category services
 * @since 0.1.0
 */
export const Refs = services.Refs;
/**
 * Reports each `update`, view or flush that takes longer than its budget, in
 * every tree mounted with this Layer.
 *
 * **Details**
 *
 * A phase without a budget isn't timed, one within its budget allocates
 * nothing, and one that throws isn't reported. Time comes from the `Clock`'s
 * monotonic reading, so tests can script it. `onSlow` runs synchronously, and
 * an error it throws is logged with `Effect.logError`.
 *
 * **Gotchas**
 *
 * `message` is the raw message, not redacted. Send only what you need, such
 * as its `_tag`, to a remote service.
 *
 * **Example** (Reporting slow phases)
 *
 * ```ts
 * import { Renderer } from "@effect/ui"
 *
 * const SlowPhases = Renderer.slowPhases({
 *   update: "4 millis",
 *   view: "16 millis",
 *   flush: "16 millis",
 *   onSlow: (slow) => console.warn(slow.phase, slow.duration)
 * })
 * ```
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const slowPhases = options => {
  const update = budgetOf(options.update);
  const view = budgetOf(options.view);
  const flush = budgetOf(options.flush);
  return Layer.succeed(services.SlowPhases, ctx => {
    const clock = Context.get(ctx, Clock.Clock);
    const now = () => clock.monotonicTimeNanosUnsafe();
    const since = from => Number(now() - from) / 1_000_000;
    const report = slow => {
      try {
        options.onSlow(slow);
      } catch (error) {
        Effect.runForkWith(ctx)(Effect.logError("Renderer.slowPhases: onSlow failed", Cause.die(error)));
      }
    };
    // The nanoseconds a flush ran before a transition held it.
    let carried = BigInt("0");
    return {
      now,
      update: update === undefined ? undefined : (from, inst, message) => {
        const duration = since(from);
        if (duration > update) {
          report({
            phase: "update",
            path: inst.path,
            component: inst.component.definition.name,
            message,
            duration,
            budget: update
          });
        }
      },
      view: view === undefined ? undefined : (from, inst) => {
        const duration = since(from);
        if (duration > view) {
          report({
            phase: "view",
            path: inst.path,
            component: inst.component.definition.name,
            duration,
            budget: view
          });
        }
      },
      flush: flush === undefined ? undefined : (from, held) => {
        const spent = carried + now() - from;
        carried = held ? spent : BigInt("0");
        if (held) return;
        const duration = Number(spent) / 1_000_000;
        if (duration > flush) {
          report({
            phase: "flush",
            duration,
            budget: flush
          });
        }
      }
    };
  });
};
const budgetOf = input => input === undefined ? undefined : Duration.toMillis(input);
/**
 * Returns the instance of `root` that owns a host node, or `undefined`.
 * With `root.session`, its `instance` finds the instance's `MessageLog`
 * entries.
 *
 * **Details**
 *
 * Slot content belongs to the instance that passed it. An element with a
 * headless component's part belongs to that component, or the outermost owner
 * when parts are composed. Other rendered nodes belong to the instance whose
 * view wrote them. A node the renderer didn't create belongs to the owner of
 * its nearest rendered ancestor, found with `Host.parentOf`.
 *
 * Returns `undefined` for the container, nodes outside it, nodes of a nested
 * root, nodes of parked `keepAlive` children, removed nodes, and every node
 * once the root has closed. Without a `MessageLog`, instances are
 * unnumbered, so it always returns `undefined`.
 *
 * @stability experimental
 * @category inspection
 * @since 0.1.0
 */
export const instanceAt = (root, node) => {
  const live = root;
  const owner = owners.lookup(live)(node);
  const instance = owner && live.numberOf(owner);
  return instance === undefined ? undefined : {
    instance,
    path: owner.path,
    component: owner.component.definition.name
  };
};
/**
 * Mounts a component tree in `container` on the `Renderer`'s host, for the
 * life of the current Scope.
 *
 * **Details**
 *
 * Every instance gets its own child Scope. Commands, Subscriptions and
 * provided Layers run in it, and closing the Scope unmounts the tree. Every
 * child is a failure boundary: a failed child shows its `fallback` until
 * its key changes. When the root itself fails, `fallback` is shown in its place
 * and the log records the root's `Failed` and `Unmounted`.
 *
 * Mounting requires the root vocabulary's host marker, so mounting a root on
 * the wrong host is a type error. Nested components are checked when they
 * mount, and a mismatch fails that child.
 *
 * `props` is the root's props or an Effect of them, such as
 * `Router.props(AppRoute)`. An Effect is run once, before `init`, and its
 * requirements are added to the mount's. `init` still only sees plain props,
 * so a Story or a test can pass them directly.
 *
 * It builds every node fresh. A server render is hydrated with
 * `HtmlHydrate.hydrate`.
 *
 * `onEmit` receives the root's events in emission order, as a parent's
 * `onEmit` would; without it nothing is retained. `init`'s events arrive
 * before `mount` returns and an update's inside `send`, both before the
 * container shows the new view, so don't read the container from the
 * callback. If the callback throws, the root fails `in` `"onEmit"` and the
 * transition's remaining events are dropped.
 *
 * The mount owns the head: on every flush that changed a view it folds the
 * placed tree's head with the root vocabulary's merge, and gives it to the
 * host's `head` once every instance has adopted. Two siblings that set one
 * single slot, such as the title, are reported to `Query.Problems` as a
 * `Head.Conflict`. With `head: false`, for a mount embedded in a page
 * something else owns, the head is computed and the Router still reads its
 * title, but the host is never given it.
 *
 * `key` changes the root's path from `/<name>` to `/<name>[<key>]`.
 * Use distinct keys when mounting the same root component more than once
 * in one document to avoid generated element id collisions.
 *
 * **Gotchas**
 *
 * Any Effect passed as `props` is run, so a root's props can't themselves be
 * an Effect. Props decoded from a Schema never are.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const mount = runtime.mount;
/**
 * Runs a component tree the way a server renders it, and returns the tree to
 * serialise. Server renderers such as `HtmlServer.renderToHtml` build on it.
 *
 * **Details**
 *
 * The tree renders synchronously. Provided Layers are built, and data comes
 * from queries: a per-request cache fetches each key at most once, ignores
 * `staleTime`, and dispatches each watch when its entry settles, so a watch
 * message that changes a query's args fetches the next key in the same
 * render. No Command runs: `init`'s are dropped silently, and one from
 * `update` is dropped, logged as `CommandDropped` with reason `"server"`
 * and reported as `Command.ServerCommandIssued`. Events are applied, so a
 * child can change its parent. Subscriptions other than query watches, and
 * `onMount` work, never run.
 *
 * Rendering waits until nothing is in flight or `budget` (default 500 ms) is
 * spent, whichever comes first. Any fetch in flight holds it, a prefetch
 * nobody renders included. The budget limits waiting on Layers and fetches,
 * not the render itself. A Layer that missed it, or that a `provide` kept off
 * the server with `{ server: false }`, defers its instance. A fetch that
 * missed it is interrupted and its entry isn't shipped, so the client fetches
 * it. A budget of 0 starts no fetch. The tree and the cache are serialised
 * once, in document order, and its Scopes are closed.
 *
 * `static: true` is for HTML built at deploy or held in a CDN. It is written
 * into the state, and the client hydrates every entry with an unknown age: an
 * entry is stale, and refetches once, unless its query's `staleTime` is
 * `"Infinity"`, and there is no fetch-free window.
 *
 * `elements` lists the vocabularies the server renders, by name, as a host's
 * `elements` does.
 *
 * Use distinct `key` options for repeated roots in one document. The key
 * sets the root's path to `/<name>[<key>]` and is saved in state for hydration.
 *
 * `includeProps: true` adds the root's props to the state as `~props`,
 * as `HtmlServer.renderToHtml` describes.
 *
 * `props` may be an Effect, as with `mount`: it is run once, before `init`,
 * and its requirements are added to the render's. The client resolves its
 * own, so with `Router.props` both sides read the route from their Router.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const prerender = (component, props, options) => runtime.prerender(component, props, {
  budget: options?.budget ?? "500 millis",
  elements: options?.elements ?? "any",
  key: options?.key,
  static: options?.static,
  includeProps: options?.includeProps
});
//# sourceMappingURL=Renderer.js.map