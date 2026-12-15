/**
 * What `HtmlSubscription.onDocument`, `onCustomEvent` and `onWindow` put on
 * their Subscription, read back by the runtime's attached listener and by the
 * test tools.
 *
 * @internal
 */
import * as Context from "effect/Context";
import { handle } from "../../internal/handler.js";
/** @internal */
export const GlobalEvents = /*#__PURE__*/Context.Reference("@effect/ui/html/HtmlSubscription/GlobalEvents", {
  defaultValue: () => silent
});
const silent = {
  listen: () => () => {}
};
/**
 * A document or window listener carries its declaration under this key.
 *
 * @internal
 */
export const listener = /*#__PURE__*/Symbol.for("@effect/ui/html/HtmlSubscription/listener");
/** @internal */
export const consumed = /*#__PURE__*/Symbol();
/**
 * The listener a Subscription declares, or `undefined` for any other.
 *
 * @internal
 */
export const listenerOf = subscription => subscription[listener];
let current;
/**
 * Runs a test source's dispatch of one event. `fire` calls `heard` for
 * each listener it invokes. A `run` counts for the innermost dispatch only,
 * so an event a handler fires reports its own result.
 *
 * @internal
 */
export const dispatch = fire => {
  const outer = current;
  // Reuse an observation frame only while its listener status is unknown.
  const own = outer !== undefined && outer.heard === undefined ? outer : {
    heard: false,
    handled: false
  };
  own.heard = false;
  current = own;
  try {
    return fire(() => {
      own.heard = true;
    });
  } finally {
    current = outer;
  }
};
/**
 * Runs `fire` and returns what the dispatch it starts did. With a source
 * that doesn't report through `dispatch`, `heard` is `undefined` unless a
 * `run` shows a listener heard it.
 *
 * @internal
 */
export const observe = fire => {
  const outer = current;
  const own = current = {
    heard: undefined,
    handled: false
  };
  try {
    fire();
  } finally {
    current = outer;
  }
  return own;
};
/**
 * Runs `declared`'s handler with `payload`, as the browser host runs an
 * element's: `preventDefault: "always"` cancels first, and `true` makes
 * `cancel` the second argument of `onMessage`, called only for a message.
 * A press a `held` listener consumed counts as handled and cancels under
 * `true`, with no message. A throw from the handler propagates.
 *
 * @internal
 */
export const run = (declared, payload, preventDefault, onMessage, held) => {
  if (current !== undefined) current.heard ??= true;
  const cancel = declared.preventDefault === true ? preventDefault : noop;
  if (declared.preventDefault === "always") preventDefault();
  const message = declared.held ? declared.handler(payload, held) : handle(declared.handler, payload);
  if (message !== undefined) {
    if (current !== undefined) current.handled = true;
    if (message === consumed) cancel();else onMessage(message, cancel);
  }
};
const noop = () => {};
//# sourceMappingURL=globalEvents.js.map