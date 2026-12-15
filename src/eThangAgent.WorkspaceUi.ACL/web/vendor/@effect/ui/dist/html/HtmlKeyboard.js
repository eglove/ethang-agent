import * as keys from "./internal/keys.js";
/**
 * Turns a table of single-key {@link Shortcut} rows into a pure `keydown` or
 * `keyup` handler usable with `HtmlSubscription.onDocument` or an element's
 * `keydown` handler.
 *
 * **Details**
 *
 * Events with `composing` are always ignored, and on document listeners
 * (`HtmlSubscription.onDocument`) events with `defaultPrevented` are ignored as
 * well. While `modal` is true, only rows with `whileModal: true` can match.
 * Element payloads carry neither flag. Each row is checked in order and the
 * first match returns its `message`. Unmatched events return
 * `undefined`, so `{ preventDefault: true }` cancels the browser's default
 * only for matched shortcuts. On element handlers, returning `undefined` does
 * not fall through to an ancestor element's handler because the host stops at
 * the innermost element that listens; a document listener can still receive it.
 *
 * Because this returns a plain handler function with no state and no
 * listener registration, it can be combined with other keydown logic inside
 * an instance's single document listener. For a table that is the whole
 * document listener, use `HtmlSubscription.shortcuts`.
 *
 * **Example** (Shortcuts on an element)
 *
 * ```ts import.meta.vitest
 * import { UiSchema } from "@effect/ui"
 * import { Html, HtmlKeyboard } from "@effect/ui/html"
 * import { HtmlScene } from "@effect/ui/html/testing"
 * import { Locator } from "@effect/ui/testing"
 * import { Effect, Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ PressedNext: {}, PressedPrevious: {} })
 *
 * const Rows = Html.component({
 *   name: "Rows",
 *   model: Schema.Number,
 *   message: Message
 * }).make({
 *   init: () => 0,
 *   update: { PressedNext: ($) => $.model + 1, PressedPrevious: ($) => $.model - 1 },
 *   view: (h, row) =>
 *     h.button.on("keydown",
 *       HtmlKeyboard.shortcuts([
 *         { key: "j", message: Message.PressedNext() },
 *         { key: "k", message: Message.PressedPrevious() }
 *       ]),
 *       { preventDefault: true }
 *     ).children(`row ${row}`)
 * })
 *
 * Effect.gen(function*() {
 *   const s = yield* HtmlScene.make(Rows, {})
 *   s.keydown(Locator.tag("button"), "x").expectIgnored()
 *     .keydown(Locator.tag("button"), "j").expectDefaultPrevented()
 *     .expect(Locator.text("row 1")).toExist()
 * }).pipe(Effect.scoped, Effect.runSync)
 * ```
 *
 * @stability experimental
 * @category events
 * @since 0.1.0
 */
export const shortcuts = table => payload => {
  if ("defaultPrevented" in payload && payload.defaultPrevented || payload.composing) return undefined;
  for (const shortcut of table) {
    if (keys.matches(shortcut, shortcut.key, payload)) {
      return shortcut.message;
    }
  }
  return undefined;
};
//# sourceMappingURL=HtmlKeyboard.js.map