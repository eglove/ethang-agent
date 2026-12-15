/**
 * A test `Html.Host` that tracks focus on `TestHost` and sends focus events.
 *
 * `HtmlCommand.focus` moves focus to an attached, focusable element. Its
 * target must support focus and be neither disabled, hidden nor inert. The
 * previous element receives `blur` and `focusout`; the new element receives
 * `focus` and `focusin`, with `BrowserHost` payloads. `HtmlCommand.blur`
 * clears focus only when its target has focus.
 *
 * Removing the focused element or making it unfocusable clears focus
 * without events on its tree's next commit. Restoring the element does
 * not restore focus. Other operations are no-ops: `measure` returns a
 * zero-sized box; `requestSubmit` and `showPicker` return `false`.
 *
 * `HtmlPlay` creates this host when no `Html.Host` is provided. Provide
 * `layer()` alongside `TestHost.layer()` to use it with `TestHost.mount`
 * or override operations such as `measure`.
 *
 * **Example** (Following a focus Command)
 *
 * ```ts import.meta.vitest
 * import { Component } from "@effect/ui"
 * import { Html, HtmlCommand } from "@effect/ui/html"
 * import { TestHtmlHost } from "@effect/ui/html/testing"
 * import { TestHost } from "@effect/ui/testing"
 * import { Effect, Layer, Schema } from "effect"
 *
 * const Field = Html.ref("Field", "input")
 *
 * const Search = Html.component({
 *   name: "Search",
 *   model: Schema.Null,
 *   message: Schema.Literal("open")
 * }).make({
 *   init: () => null,
 *   update: ($) => $.run(HtmlCommand.focus(Field, () => Component.noop)),
 *   view: (h) =>
 *     h.div(
 *       h.button.on("click", "open").children("Search"),
 *       h.input.ref(Field).attr("aria-label", "Query")
 *     )
 * })
 *
 * Effect.gen(function*() {
 *   const root = yield* TestHost.mount(Search, {})
 *   yield* TestHost.settle
 *   root.send("open")
 *   yield* TestHost.settle
 *   const host = yield* TestHtmlHost.TestHtmlHost
 *   host.activeElement()?.tag // => "input"
 * }).pipe(
 *   Effect.provide(Layer.merge(TestHost.layer(), TestHtmlHost.layer())),
 *   Effect.scoped,
 *   Effect.runPromise
 * )
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
import * as Layer from "effect/Layer";
import * as play from "../../internal/play.js";
import { onCommit } from "../../internal/testCommits.js";
import * as Html from "../Html.js";
import * as defaults from "../internal/defaults.js";
import { noopHost } from "../internal/noopHost.js";
import { ownEvents } from "../internal/ownEvents.js";
import { controls } from "../internal/testFocus.js";
/**
 * Accesses the focus state of the provided test host.
 *
 * @stability experimental
 * @category services
 * @since 0.1.0
 */
export const TestHtmlHost = /*#__PURE__*/Context.Service("@effect/ui/html/testing/TestHtmlHost");
const canFocus = node => {
  const path = play.ancestors(node);
  return path[path.length - 1]?.tag === "#root" && defaults.isFocusable(path);
};
/**
 * Sends `event` to `node`, or for one that bubbles to the innermost element
 * with a handler. Returns whether the handler produced a message, or
 * `undefined` when there is none.
 */
const send = (node, event, payload) => {
  const target = (ownEvents.has(event) ? [node] : play.ancestors(node)).find(at => Object.hasOwn(at.handlers, event));
  return target === undefined ? undefined : target.dispatch?.(event, target.handlers[event], payload(target)) === true;
};
const contains = (at, node) => node !== undefined && play.ancestors(node).includes(at);
/**
 * Creates a test host with focus tracking and optional operation overrides.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = overrides => {
  let active;
  let offCommit;
  let pointer = false;
  const set = to => {
    offCommit?.();
    active = to;
    // Clear stale focus on commit, even if no test reads it between renders.
    offCommit = to === undefined ? undefined : onCommit.get(play.ancestors(to).at(-1))?.(activeElement);
  };
  const activeElement = () => {
    if (active !== undefined && !canFocus(active)) set(undefined);
    return active;
  };
  const move = to => {
    const from = activeElement();
    if (from === to || to !== undefined && !canFocus(to)) return undefined;
    set(to);
    let handled;
    const fire = (node, event, payload) => {
      const sent = send(node, event, payload);
      if (sent !== undefined) handled = sent || handled === true;
    };
    if (from !== undefined) {
      fire(from, "blur", () => ({
        disabled: false
      }));
      fire(from, "focusout", at => ({
        within: contains(at, to),
        disabled: false
      }));
    }
    if (to !== undefined) {
      // Editable fields retain a focus ring after pointer input in Chromium.
      const focusVisible = !pointer || defaults.isEditable(play.ancestors(to));
      fire(to, "focus", () => ({
        focusVisible
      }));
      fire(to, "focusin", at => ({
        within: contains(at, from)
      }));
    }
    return handled;
  };
  const host = {
    ...noopHost,
    focus: element => {
      move(element);
    },
    blur: element => {
      if (activeElement() === element) move(undefined);
    },
    ...overrides,
    activeElement
  };
  controls.set(host, {
    active: activeElement,
    input: next => {
      pointer = next;
    },
    move
  });
  return host;
};
/**
 * Provides the same host as `Html.Host` and `TestHtmlHost`.
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const layer = overrides => Layer.effectContext(Effect.sync(() => {
  const host = make(overrides);
  return Context.make(TestHtmlHost, host).pipe(Context.add(Html.Host, host));
}));
//# sourceMappingURL=TestHtmlHost.js.map