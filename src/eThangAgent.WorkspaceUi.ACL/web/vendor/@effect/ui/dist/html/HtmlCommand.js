import * as Effect from "effect/Effect";
import * as Option from "effect/Option";
import * as Schema from "effect/Schema";
import * as Command from "../Command.js";
import { onCommit } from "../internal/services.js";
import * as Renderer from "../Renderer.js";
import * as Html from "./Html.js";
import * as frames from "./internal/frames.js";
const lookup = ref => Renderer.Refs.use(refs => refs.lookup(ref));
const withElement = (ref, f) => Effect.flatMap(lookup(ref), element => Option.isNone(element) ? Effect.succeed(Option.none()) : Html.Host.useSync(host => Option.some(f(host, element.value))));
const found = (ref, f) => Effect.map(withElement(ref, f), done => ({
  found: Option.isSome(done)
}));
const FocusOptionsSchema = /*#__PURE__*/Schema.Struct({
  preventScroll: /*#__PURE__*/Schema.optional(Schema.Boolean)
});
const ScrollOptionsSchema = /*#__PURE__*/Schema.Struct({
  behavior: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Literals(["auto", "instant", "smooth"])),
  block: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Literals(["center", "end", "nearest", "start"])),
  inline: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Literals(["center", "end", "nearest", "start"]))
});
const SelectOptionsSchema = /*#__PURE__*/Schema.Struct({
  start: Schema.Number,
  end: /*#__PURE__*/Schema.optional(Schema.Number)
});
const onCommitOptions = args => ({
  args,
  [onCommit]: true
});
/**
 * The Command behind `focus`, for a story's `.resolve(HtmlCommand.Focus, { found })`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const Focus = /*#__PURE__*/Command.make("HtmlCommand.focus", /*#__PURE__*/onCommitOptions({
  ref: Renderer.Ref,
  options: /*#__PURE__*/Schema.optional(FocusOptionsSchema)
}), ({
  options,
  ref
}) => found(ref, (host, element) => host.focus(element, options ?? {})));
/**
 * The Command behind `blur`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const Blur = /*#__PURE__*/Command.make("HtmlCommand.blur", /*#__PURE__*/onCommitOptions({
  ref: Renderer.Ref
}), ({
  ref
}) => found(ref, (host, element) => host.blur(element)));
/**
 * The Command behind `scrollIntoView`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const ScrollIntoView = /*#__PURE__*/Command.make("HtmlCommand.scrollIntoView", /*#__PURE__*/onCommitOptions({
  ref: Renderer.Ref,
  options: /*#__PURE__*/Schema.optional(ScrollOptionsSchema)
}), ({
  options,
  ref
}) => found(ref, (host, element) => host.scrollIntoView(element, options ?? {})));
/**
 * The Command behind `measure`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const Measure = /*#__PURE__*/Command.make("HtmlCommand.measure", /*#__PURE__*/onCommitOptions({
  ref: Renderer.Ref
}), ({
  ref
}) => withElement(ref, (host, element) => host.measure(element)));
/**
 * The Command behind `select`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const Select = /*#__PURE__*/Command.make("HtmlCommand.select", /*#__PURE__*/onCommitOptions({
  ref: Renderer.Ref,
  options: /*#__PURE__*/Schema.optional(SelectOptionsSchema)
}), ({
  options,
  ref
}) => found(ref, (host, element) => host.select(element, options)));
/**
 * The Command behind `requestSubmit`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const RequestSubmit = /*#__PURE__*/Command.make("HtmlCommand.requestSubmit", /*#__PURE__*/onCommitOptions({
  ref: Renderer.Ref
}), ({
  ref
}) => Effect.map(withElement(ref, (host, element) => host.requestSubmit(element)), done => ({
  found: Option.isSome(done),
  submitted: Option.getOrElse(done, () => false)
})));
/**
 * Focuses the element `ref` names, once the render the issuing `update`
 * caused is committed, and sends `f`'s message.
 *
 * **Details**
 *
 * A ref that isn't rendered gives `{ found: false }`. The ref resolves within
 * the issuing instance. `Refs` and `Html.Host` are framework services, so
 * this adds nothing to a component's requirements.
 *
 * **Example** (Focusing the new-todo field after adding)
 *
 * ```ts
 * import { Html, HtmlCommand } from "@effect/ui/html"
 * import { UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ SubmittedForm: {}, CompletedFocusNewTodo: {} })
 * const NewTodo = Html.ref("NewTodo", "input")
 *
 * const command = HtmlCommand.focus(NewTodo, () => Message.CompletedFocusNewTodo())
 * ```
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const focus = (ref, f, options) => Command.map(Focus.make(options === undefined ? {
  ref
} : {
  ref,
  options
}), f);
/**
 * Takes focus away from the element `ref` names, and sends `f`'s message.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const blur = (ref, f) => Command.map(Blur.make({
  ref
}), f);
/**
 * Scrolls the element `ref` names into view, and sends `f`'s message.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const scrollIntoView = (ref, f, options) => Command.map(ScrollIntoView.make(options === undefined ? {
  ref
} : {
  ref,
  options
}), f);
/**
 * Measures the element `ref` names, and sends `f`'s message with its box, or
 * `Option.none()` when the ref isn't rendered.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const measure = (ref, f) => Command.map(Measure.make({
  ref
}), f);
/**
 * Selects the text in the `input` or `textarea` `ref` names, once the
 * render the issuing `update` caused is committed, and sends `f`'s message.
 * Without `options` it selects all the text; `{ start, end }` selects that
 * range, and `{ start }` places the caret.
 *
 * **Details**
 *
 * The field already holds the value the same `update` set, even over a
 * rejected edit. The range is in UTF-16 code units, clamped to the value's
 * length. A field without a selection, such as an `email` input, is left as
 * it is and still reports `{ found: true }`. Issue `focus` if the field
 * needs focus: only Safari focuses it.
 *
 * **Example** (Selecting a field's text, or placing the caret)
 *
 * ```ts
 * import { Html, HtmlCommand } from "@effect/ui/html"
 * import { UiSchema } from "@effect/ui"
 *
 * const Message = UiSchema.TaggedEnum({ CompletedSelectAmount: {} })
 * const Amount = Html.ref("Amount", "input")
 *
 * const all = HtmlCommand.select(Amount, () => Message.CompletedSelectAmount())
 * const caret = HtmlCommand.select(Amount, () => Message.CompletedSelectAmount(), { start: 2 })
 * ```
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const select = (ref, f, options) => Command.map(Select.make(options === undefined ? {
  ref
} : {
  ref,
  options
}), f);
/**
 * Submits the form of the element `ref` names, as a press on its submit
 * button would, and sends `f`'s message.
 *
 * **Details**
 *
 * `ref` names a `form`, or a control that belongs to one, by nesting or by
 * its `form` attribute. The browser validates the form first, unless it has
 * `novalidate`, and then fires `submit`, which reaches the form's
 * `submit` handler. `submitted` is `false` when the element has no form.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const requestSubmit = (ref, f) => Command.map(RequestSubmit.make({
  ref
}), f);
/**
 * The Command behind `showPicker`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const ShowPicker = /*#__PURE__*/Command.make("HtmlCommand.showPicker", /*#__PURE__*/onCommitOptions({
  ref: Renderer.Ref
}), ({
  ref
}) => Effect.map(withElement(ref, (host, element) => host.showPicker(element)), done => ({
  found: Option.isSome(done),
  opened: Option.getOrElse(done, () => false)
})));
/**
 * Opens the picker of the `input` or `select` `ref` names, as a click on
 * it would, and sends `f`'s message.
 *
 * **When to use**
 *
 * Use to open a file input the view renders from a menu item or a keyboard
 * shortcut. The files arrive in the input's `change` handler. To choose files
 * without rendering an input, use `HtmlFiles.pick`.
 *
 * **Details**
 *
 * It calls the element's `showPicker()`, or `click()` on a file input in a
 * browser without it. `opened` is `false` when the browser refuses, as it
 * does outside a user's action and for a disabled element. A Command issued
 * from a click or key press runs within that action.
 *
 * **Example** (Opening a rendered file input's picker)
 *
 * ```ts
 * import { Html, HtmlCommand } from "@effect/ui/html"
 * import { UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ CompletedShowPicker: { opened: Schema.Boolean } })
 * const Attachment = Html.ref("Attachment", "input")
 *
 * const command = HtmlCommand.showPicker(Attachment, ({ opened }) => Message.CompletedShowPicker({ opened }))
 * ```
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const showPicker = (ref, f) => Command.map(ShowPicker.make({
  ref
}), f);
/**
 * The Command behind `waitForPaint`, for a story's
 * `.resolve(HtmlCommand.WaitForPaint, undefined)`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const WaitForPaint = /*#__PURE__*/Command.make("HtmlCommand.waitForPaint", {
  args: {}
}, () => Effect.andThen(frames.nextFrame, frames.nextFrame));
/**
 * Waits two animation frames after the render commit, then sends `f`'s message.
 *
 * **When to use**
 *
 * Use when an enter transition needs the from-state (such as a
 * `data-starting-style` attribute) to paint before `update` applies the
 * to-state. `measure` and `scrollIntoView` already run after commit and do not
 * need this wait.
 *
 * **Details**
 *
 * It waits two frames on `HtmlSubscription.AnimationFrames`: the renderer
 * flushes in a microtask rather than inside `requestAnimationFrame`, so the
 * first frame arrives before the render's paint.
 *
 * **Gotchas**
 *
 * The default `HtmlSubscription.AnimationFrames` never fires. A whole-app test
 * provides `TestAnimationFrames.layer` and fires two frames; a `Story` or
 * `HtmlScene` resolves the Command with
 * `.resolve(HtmlCommand.WaitForPaint, undefined)`.
 *
 * **Example** (Triggering an enter transition after paint)
 *
 * ```ts
 * import { HtmlCommand } from "@effect/ui/html"
 * import { UiSchema } from "@effect/ui"
 *
 * const Message = UiSchema.TaggedEnum({ Opened: {}, Painted: {} })
 *
 * const command = HtmlCommand.waitForPaint(() => Message.Painted())
 * ```
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const waitForPaint = f => Command.map(WaitForPaint.make({}), f);
const finite = animation => {
  const end = animation.effect?.getComputedTiming().endTime;
  return typeof end === "number" && Number.isFinite(end);
};
const settled = {
  found: true
};
// Cancellation rejects `finished`; wait a frame before looking for replacements.
const animationsSettled = element => Effect.suspend(() => {
  const running = element.isConnected && typeof element.getAnimations === "function" ? element.getAnimations({
    subtree: true
  }).filter(finite) : [];
  if (running.length === 0) return Effect.succeed(settled);
  return Effect.flatMap(Effect.promise(() => Promise.all(running.map(animation => animation.finished)).then(() => true, () => false)), finished => finished || !element.isConnected ? Effect.succeed(settled) : Effect.andThen(frames.nextFrame, animationsSettled(element)));
});
/**
 * The Command behind `waitForAnimations`, for a story's
 * `.resolve(HtmlCommand.WaitForAnimations, { found })`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const WaitForAnimations = /*#__PURE__*/Command.make("HtmlCommand.waitForAnimations", {
  args: {
    ref: Renderer.Ref
  }
}, ({
  ref
}) => Effect.flatMap(lookup(ref), element => Option.isNone(element) ? Effect.succeed({
  found: false
}) : animationsSettled(element.value)));
/**
 * Waits for finite animations on `ref`'s element and its descendants, then sends
 * `f`'s message.
 *
 * **When to use**
 *
 * Use to keep an exiting element mounted until its exit transition finishes,
 * then remove it in `update`.
 *
 * **Details**
 *
 * After commit, it awaits `.finished` on the finite animations returned by
 * `element.getAnimations({ subtree: true })`, including CSS transitions.
 * Infinite animations, such as spinners, are skipped. If an animation is
 * cancelled or replaced, it collects animations again on the next
 * `HtmlSubscription.AnimationFrames` frame, unless the element has disconnected.
 *
 * A missing ref returns `{ found: false }`. An element with no finite animations
 * or no `getAnimations` returns `{ found: true }`. If an animation rejects after
 * the element disconnects, it returns `{ found: true }` without waiting a frame.
 *
 * **Example** (Keeping a panel mounted during its exit animation)
 *
 * ```ts
 * import { Html, HtmlCommand } from "@effect/ui/html"
 * import { UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const Panel = Html.ref("Panel", "div")
 * const Message = UiSchema.TaggedEnum({
 *   Opened: {},
 *   Closed: {},
 *   ExitSettled: { generation: Schema.Number }
 * })
 *
 * const Drawer = Html.component({
 *   name: "Drawer",
 *   model: Schema.Struct({
 *     phase: Schema.Literals(["closed", "open", "closing"]),
 *     generation: Schema.Number
 *   }),
 *   message: Message
 * }).make({
 *   init: () => ({ phase: "closed" as const, generation: 0 }),
 *   update: {
 *     Opened: ($) => $.evolve({ phase: "open" as const }),
 *     Closed: ($) => {
 *       if ($.model.phase !== "open") return $.model
 *       const generation = $.model.generation + 1
 *       return $.set({ phase: "closing" as const, generation }).run(
 *         HtmlCommand.waitForAnimations(Panel, () =>
 *           Message.ExitSettled({ generation })
 *         )
 *       )
 *     },
 *     // Ignore a stale settle if the drawer reopened or started a newer close.
 *     ExitSettled: ($, { generation }) =>
 *       $.model.phase === "closing" && generation === $.model.generation
 *         ? $.evolve({ phase: "closed" as const })
 *         : $.model
 *   },
 *   view: (h, { phase }) =>
 *     phase === "closed"
 *       ? h.div()
 *       : h.div.ref(Panel).attr(
 *         "data-ending-style",
 *         phase === "closing" ? "" : undefined
 *       )
 * })
 * ```
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const waitForAnimations = (ref, f) => Command.map(WaitForAnimations.make({
  ref
}), f);
//# sourceMappingURL=HtmlCommand.js.map