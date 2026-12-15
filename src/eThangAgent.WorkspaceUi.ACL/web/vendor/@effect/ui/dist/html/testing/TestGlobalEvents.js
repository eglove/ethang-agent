/**
 * A fake `HtmlSubscription.GlobalEvents` for whole-app tests, so a test fires
 * document and window events without a document, in Node too.
 *
 * Provide `layer` next to `TestHost.layer()`, and fire an event with
 * `fire`, or a custom one with `fireCustomEvent`. Every listener the mounted
 * components' `HtmlSubscription.onDocument`, `onCustomEvent` and `onWindow`
 * added runs, as the browser would run them. Both return whether one
 * cancelled the default. Run `TestHost.settle` after it to see the update.
 *
 * **Example** (Pressing Escape in a whole-app test)
 *
 * ```ts import.meta.vitest
 * import { UiSchema } from "@effect/ui"
 * import { Html, HtmlSubscription } from "@effect/ui/html"
 * import { TestGlobalEvents } from "@effect/ui/html/testing"
 * import { TestHost } from "@effect/ui/testing"
 * import { Effect, Layer, Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ PressedEscape: {} })
 *
 * const Menu = Html.component({
 *   name: "Menu",
 *   model: Schema.Boolean,
 *   message: Message
 * }).make({
 *   init: () => true,
 *   update: { PressedEscape: () => false },
 *   view: (h, open) => h.p(open ? "open" : "closed"),
 *   subscriptions: ({ model: open }) => [
 *     open && HtmlSubscription.onDocument("keydown", ({ key }) =>
 *       key === "Escape" ? Message.PressedEscape() : undefined
 *     )
 *   ]
 * })
 *
 * Effect.gen(function*() {
 *   const root = yield* TestHost.mount(Menu, {})
 *   yield* TestHost.settle
 *   yield* TestGlobalEvents.fire("document", "keydown", { key: "Escape" })
 *   yield* TestHost.settle
 *   root.model() // => false
 * }).pipe(Effect.provide(Layer.merge(TestHost.layer(), TestGlobalEvents.layer)), Effect.scoped, Effect.runPromise)
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
import * as Layer from "effect/Layer";
import * as HtmlSubscription from "../HtmlSubscription.js";
import * as fireGlobal from "../internal/fireGlobal.js";
import * as globalEvents from "../internal/globalEvents.js";
/**
 * The `TestGlobalEvents` service.
 *
 * @stability experimental
 * @category services
 * @since 0.1.0
 */
export const TestGlobalEvents = /*#__PURE__*/Context.Service("@effect/ui/html/testing/TestGlobalEvents");
/**
 * Makes a fake source and its control. `layer` provides a new one per
 * build.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = () => {
  const entries = new Set();
  const fire = (target, event, payload, atTarget) => globalEvents.dispatch(heard => fireGlobal.fire(event, payload, function* (capture) {
    if (!capture && atTarget !== undefined) {
      yield (_, preventDefault) => {
        if (atTarget()) preventDefault();
      };
    }
    // Copied as the phase starts. A listener an earlier one's message removed is skipped.
    for (const entry of Array.from(entries)) {
      if (entry.target === target && entry.event === event && entry.capture === capture && entries.has(entry)) {
        heard();
        yield entry.listener;
      }
    }
  }));
  const events = {
    listen: (target, event, {
      capture
    }, listener) => {
      const entry = {
        target,
        event,
        capture,
        listener
      };
      entries.add(entry);
      return () => {
        entries.delete(entry);
      };
    },
    fire: (target, event, payload) => fire(target, event, payload),
    fireCustomEvent: (event, payload) => fire("document", event, fireGlobal.custom(payload))
  };
  fireGlobal.documents.set(events, (event, payload, atTarget) => fire("document", event, payload, atTarget));
  return events;
};
/**
 * Provides a fake `HtmlSubscription.GlobalEvents` with its control,
 * `TestGlobalEvents`.
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const layer = /*#__PURE__*/Layer.effectContext(/*#__PURE__*/Effect.sync(() => {
  const events = make();
  return Context.make(TestGlobalEvents, events).pipe(Context.add(HtmlSubscription.GlobalEvents, events));
}));
/**
 * Fires `event` on `target` through the fake, and returns whether a
 * listener cancelled the default.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const fire = (target, event, payload) => TestGlobalEvents.useSync(events => events.fire(target, event, payload));
/**
 * Fires a custom `event` on the document through the fake, and returns
 * whether a listener cancelled the default.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const fireCustomEvent = (event, payload) => TestGlobalEvents.useSync(events => events.fireCustomEvent(event, payload));
//# sourceMappingURL=TestGlobalEvents.js.map