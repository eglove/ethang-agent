import * as Effect from "effect/Effect";
import * as Stream from "effect/Stream";
import * as services from "./internal/services.js";
import * as subscriptionRun from "./internal/subscriptionRun.js";
import * as subscriptions from "./internal/subscriptions.js";
subscriptions.load(subscriptionRun.sync);
/**
 * Identifies a Subscription.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const TypeId = "~@effect/ui/Subscription";
/**
 * The key of a Subscription: the name, and with deps a colon followed by the
 * deps joined with commas.
 *
 * **Details**
 *
 * Strings are JSON-quoted and other deps are their literal, so `1` and `"1"`,
 * `["a,b", "c"]` and `["a", "b,c"]`, `NaN` and `null`, or `0` and `-0`, never
 * share a key.
 * A colon in a name is doubled, so a name can't pass for a name with deps:
 * `keyOf("page:null")` is `page::null` and `keyOf("page", null)` is `page:null`.
 * A single dep and a one-element tuple share a key, as they mean the same.
 *
 * **Example** (Reading keys)
 *
 * ```ts import.meta.vitest
 * import { Subscription } from "@effect/ui"
 *
 * Subscription.keyOf("tick") // => "tick"
 * Subscription.keyOf("room", "42") // => 'room:"42"'
 * Subscription.keyOf("cell", [1, true]) // => "cell:1,true"
 * Subscription.keyOf("page:null") // => "page::null"
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const keyOf = subscriptions.keyOf;
/**
 * Declares a keyed Subscription.
 *
 * **When to use**
 *
 * Use to run a Stream for as long as the Model and props ask for it: a clock
 * tick while a timer runs, a chat room's messages while a room is shown.
 *
 * **Details**
 *
 * With deps, the builder sees only its deps, never the Model, so a Stream
 * can't hold stale Model values. The deps are joined into the key
 * (`room:"42"`, see `keyOf`), so `room:"1"` and `room:"2"` are never both
 * connected: the old key closes before the new one starts. The builder runs
 * when the Stream starts, not when `subscriptions` returns the Subscription,
 * so it never runs on the server.
 *
 * **Example** (Keying a Subscription on a prop)
 *
 * ```ts import.meta.vitest
 * import { Subscription, UiSchema } from "@effect/ui"
 * import { Schema, Stream } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ Received: { text: Schema.String } })
 *
 * const roomMessages = (roomId: string) => Stream.make(`hello from ${roomId}`)
 *
 * const room = Subscription.make("room", "42", (roomId) =>
 *   roomMessages(roomId).pipe(Stream.map((text) => Message.Received({ text }))))
 *
 * room.key // => 'room:"42"'
 * room.name // => "room"
 * room.deps // => ["42"]
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (name, depsOrStream, build) => build === undefined ? {
  [TypeId]: TypeId,
  key: keyOf(name),
  name,
  deps: undefined,
  stream: depsOrStream
} : {
  [TypeId]: TypeId,
  key: keyOf(name, depsOrStream),
  name,
  deps: Array.isArray(depsOrStream) ? depsOrStream : [depsOrStream],
  stream: Stream.suspend(() => build(depsOrStream))
};
const directState = /*#__PURE__*/Symbol.for("@effect/ui/Subscription/directState");
/**
 * Declares a keyed Subscription that attaches synchronously to a host event
 * source instead of running a Stream.
 *
 * **When to use**
 *
 * Use when building a host package (such as a terminal or native host) where a
 * global listener must inspect the latest declaration and cancel an event's
 * default synchronously inside the host callback.
 *
 * **Details**
 *
 * `attach` runs when the Subscription starts and returns the function that
 * detaches it, or `{ close, start }`. `start` runs once the Subscription
 * has started, outside the render that started it, so a source can send its
 * current value before any change. `state` is updated on every
 * `subscriptions` run for the same key; read the current value inside
 * `controls.enter((latest) => ...)` so a listener never closes over stale
 * handlers or Model values.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const direct = (name, deps, state, attach) => {
  const connect = (context, emit, fail, enter, drawn) => {
    const attached = attach(context, {
      emit: (message, accepted) => emit(message, accepted ?? noop),
      fail,
      drawn,
      enter: f => enter(latest => f(latest[directState]))
    });
    return typeof attached === "function" ? {
      initial: Effect.void,
      close: attached
    } : {
      initial: Effect.sync(attached.start),
      close: attached.close
    };
  };
  return Object.assign(deps === undefined ? make(name, Stream.never) : make(name, deps, () => Stream.never), {
    [directState]: state,
    [services.direct]: connect
  });
};
const noop = () => {};
//# sourceMappingURL=Subscription.js.map