/**
 * The HTML element vocabulary for `@effect/ui`: element names on `h`, typed
 * events with plain payloads, controlled properties, and refs typed by tag.
 * The Commands that use those refs are in `HtmlCommand`, and document and
 * window events in `HtmlSubscription`.
 *
 * Define HTML components with `Html.component`, which supplies the HTML
 * vocabulary automatically, and type reusable pure HTML view functions with
 * `Html.H<Msg>`. The module is also a `View.Vocabulary<Html.Elements>`.
 *
 * Event handlers get plain data, never a DOM event: `input` has the field's
 * `value`, `keydown` the `key` and the modifier keys, and `submit` the
 * form's `fields`. A handler set with `{ preventDefault: true }` cancels the
 * browser's default when it produces a message and leaves it alone when it
 * returns `undefined`, so it decides per event. A form's `submit` is always
 * cancelled when it has a handler or uses the `dialog` method. Otherwise,
 * the host leaves the browser default intact. Nothing stops an event's
 * propagation: only the innermost element with a handler for an event gets
 * it.
 *
 * Use `draggable(data)` for a drag source and
 * `dropTarget({ accepts }).on("drop", handler)` for a drop target. The host
 * transfers the data and cancels browser defaults to allow accepted drops.
 * `dragenter` and `dragleave` go to the active drop target only, not to every
 * element the pointer crosses. Drag and drop needs a pointer, so provide a
 * button or menu that sends the same message.
 *
 * `value`, `checked`, `selected` and `open` are controlled: the host puts the
 * Model's value back after every patch and after every event that could have
 * changed it, so the element always shows what the Model says. While an input
 * method composes text in a field, its `value` is left alone until
 * `compositionend`. When the host writes a focused field's `value`, the
 * selection stays where the user left it: a rejected edit puts it back, and a
 * normalized value keeps it with the text around it. A `details` the browser
 * toggled keeps its state until its `toggle` is sent.
 *
 * The server renders attributes and the controlled properties only. Other
 * properties are set in the browser, so set what the served HTML needs, such
 * as `hidden` or `disabled`, with `attr`.
 *
 * A `dialog` is closed, open, or open as a modal: `.open(b)` and `.modal(b)`
 * set the same state, and the last call wins. A modal's close requests, such
 * as Escape, come to `cancel`, and it closes when the Model says so. Forms
 * in a dialog are the app's like any other, so read the choice in
 * `submit`, not `returnValue`.
 *
 * Any element can be a popover with `.popover(mode, open)`, its state
 * separate from a `dialog`'s or `details`'s `open`. A `"manual"` popover is
 * controlled by the Model. An `"auto"` popover is followed: the browser
 * closes it on Escape, a click outside or another popover opening, `toggle`
 * reports it, and the Model must follow. Position a popover next to its
 * trigger with CSS anchor positioning.
 *
 * `attr` and `attrs` check `role` against `AriaRole`, and `aria-*` names
 * and values against `AriaAttributes`, so `role="tab-panel"` or
 * `aria-checked="yes"` doesn't compile. Other names take any string. Write a
 * boolean state as `${open}`.
 *
 * SVG tags have builders of their own, such as `h.svg`, `h.path` and
 * `h.circle`, with `id`, `class`, `style`, events and children as on HTML
 * elements. `attr` and `attrs` check SVG's case-sensitive attribute names
 * by tag, so `viewbox` or `strok-width` doesn't compile. SVG's `text` is
 * `h.svgText`, since `h.text` makes a text node.
 *
 * The HTML renderers omit `href`, `src`, `action`, `formaction`, `xlink:href`
 * and `data` attributes containing `javascript:` or `vbscript:` URLs. Setting
 * a built-in element's `href`, `src`, `action`, `formAction` or `data` property
 * to a blocked URL removes its reflected attribute instead. Custom element
 * properties are unchanged. These checks apply to server rendering, browser
 * updates, hydration and head attributes. For `set`, `animate` and
 * `animateTransform` elements, the renderers also omit `to`, `from` and
 * `by` attributes containing blocked URLs, and the entire `values` attribute
 * if any semicolon-separated item is blocked. These animation checks apply
 * regardless of `attributeName`. Scheme checks ignore case, ASCII controls
 * and spaces; relative URLs and other schemes pass through unchanged.
 *
 * **Example** (A controlled text field)
 *
 * ```ts import.meta.vitest
 * import { UiSchema } from "@effect/ui"
 * import { Html } from "@effect/ui/html"
 * import { Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ UpdatedDraft: { value: Schema.String }, SubmittedForm: {} })
 *
 * const NewTodo = Html.ref("NewTodo", "input")
 *
 * const Form = Html.component({
 *   name: "Form",
 *   model: Schema.String,
 *   message: Message
 * }).make({
 *   init: () => "",
 *   update: (_, message) => (message._tag === "UpdatedDraft" ? message.value : ""),
 *   view: (h, draft) =>
 *     h.form.on("submit", Message.SubmittedForm()).children(
 *       h.input.ref(NewTodo).attr("aria-label", "New todo").value(draft)
 *         .on("input", ({ value }) => Message.UpdatedDraft({ value })),
 *       h.button.attr("type", "submit").children("Add")
 *     )
 * })
 * ```
 *
 * **Example** (Sending on Enter, keeping Shift+Enter's new line)
 *
 * ```ts import.meta.vitest
 * import { UiSchema } from "@effect/ui"
 * import { Html } from "@effect/ui/html"
 * import { Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ UpdatedDraft: { value: Schema.String }, PressedEnter: {} })
 *
 * const Composer = Html.component({
 *   name: "Composer",
 *   model: Schema.String,
 *   message: Message
 * }).make({
 *   init: () => "",
 *   update: (_, message) => (message._tag === "UpdatedDraft" ? message.value : ""),
 *   view: (h, draft) =>
 *     h.textarea.attr("aria-label", "Message").value(draft)
 *       .on("input", ({ value }) => Message.UpdatedDraft({ value }))
 *       // Enter that ends an IME composition only confirms the text.
 *       .on("keydown",
 *         ({ key, shift, composing }) =>
 *           key === "Enter" && !shift && !composing ? Message.PressedEnter() : undefined,
 *         { preventDefault: true }
 *       )
 * })
 * ```
 *
 * **Example** (An icon)
 *
 * ```ts import.meta.vitest
 * import { Html } from "@effect/ui/html"
 *
 * const ArrowIcon = <M>(h: Html.H<M>) =>
 *   h.svg
 *     .class("icon")
 *     .attrs({
 *       viewBox: "0 0 24 24",
 *       fill: "none",
 *       stroke: "currentColor",
 *       "stroke-width": "2",
 *       "aria-hidden": "true"
 *     })
 *     .children(
 *       h.circle.attrs({ cx: "12", cy: "12", r: "10" }),
 *       h.path.attr("d", "M8 12h8m-3-3 3 3-3 3")
 *     )
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Context from "effect/Context";
import * as Schema from "effect/Schema";
import * as Component from "../Component.js";
import { handle } from "../internal/handler.js";
import * as Renderer from "../Renderer.js";
import * as View from "../View.js";
import { cssProperty } from "./internal/cssProperty.js";
import * as elements from "./internal/elements.js";
// ---------------------------------------------------------------------------
// host
// ---------------------------------------------------------------------------
/**
 * The HTML host marker: a host Layer that can show HTML elements provides it.
 *
 * **Details**
 *
 * `mount` requires it for an HTML root, so mounting one on another host is a
 * type error. It's a framework service, so a Command may use it without it
 * appearing in a component's requirements. It holds the element operations
 * the ref Commands use, which a test on `TestHost` fakes with
 * `Layer.succeed(Html.Host, ...)`. `showPicker` returns whether the browser
 * opened the picker.
 *
 * @stability experimental
 * @category services
 * @since 0.1.0
 */
export class Host extends /*#__PURE__*/Context.Service()("@effect/ui/html/Html/Host") {}
/**
 * A builder without children, such as `h.input` or `h.textarea`. Extends the
 * core builder with typed events, controlled properties, drag and drop,
 * and attribute helpers. `Element` adds children.
 *
 * **Details**
 *
 * `Events` are the tag's events, `Node` the DOM element it renders to,
 * which types `ref` and `onMount`, and `Tag` the tag, which a part of a
 * headless component checks. Every method returns a copy. A builder
 * is itself a valid child or view, so `h.input.value(draft)` needs no
 * terminal call.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
// oxlint-disable-next-line typescript/no-unsafe-declaration-merging
export class VoidElement extends View.ElementBuilder {
  /**
   * Sets the `id` attribute.
   *
   * @since 0.1.0
   */
  id(id) {
    return this.attr("id", id);
  }
  /**
   * Sets inline CSS from camelCase properties and `--custom` properties.
   *
   * **Details**
   *
   * Values are strings with explicit units. Skips `false`, `null`, `undefined`
   * and `""`. Each call replaces the previous style; an empty result removes
   * the attribute. Merge objects with spread to keep earlier declarations.
   * Raw CSS text can still be set with `attr("style", text)`.
   *
   * Declarations written through `element.style` (such as from `onMount`)
   * whose value or priority differs from the previous view's survive when the
   * view's style text changes and win over the view on the same property,
   * except shorthands set to a `var()` value. A Content Security Policy must
   * allow inline style attributes (for example,
   * `style-src-attr 'unsafe-inline'`). Values are not
   * parsed: a semicolon can start another declaration. Do not pass untrusted
   * input as a raw value.
   *
   * **Example** (Defining inline styles)
   *
   * ```ts
   * import type { Html } from "@effect/ui/html"
   *
   * declare const h: Html.Tags<never>
   * declare const model: { readonly error: string | undefined }
   *
   * const note = h.div.style({
   *   color: model.error !== undefined && "red",
   *   marginTop: "1rem",
   *   "--accent": "#09f"
   * }).children("Note")
   * ```
   *
   * @since 0.1.0
   */
  style(style) {
    const declarations = [];
    for (const [name, value] of Object.entries(style)) {
      if (!value) continue;
      declarations.push(cssProperty(name) + ":" + value);
    }
    return this.attr("style", declarations.length === 0 ? undefined : declarations.join(";"));
  }
  /**
   * Appends class tokens to the `class` attribute, skipping `false`, `null`,
   * `undefined` and `""`.
   *
   * **Details**
   *
   * Tokens are joined with one space after any existing classes. The attribute
   * is omitted when no classes remain. Use
   * `attr("class", value)` to replace or `attr("class", undefined)` to clear.
   *
   * **Example** (Adding classes conditionally)
   *
   * ```ts
   * import type { Html } from "@effect/ui/html"
   *
   * declare const h: Html.Tags<never>
   * declare const model: { readonly saving: boolean; readonly error: string | undefined }
   *
   * const save = h.button.class(
   *   "rounded px-3 py-1",
   *   model.saving && "opacity-50",
   *   model.error !== undefined && "ring-2 ring-red-500"
   * ).children("Save")
   * ```
   *
   * @since 0.1.0
   */
  class(...tokens) {
    const added = tokens.length === 1 ? tokens[0] || "" : joinClassTokens(tokens);
    const current = this.elementAttrs.class;
    return this.attr("class", current && added ? current + " " + added : current || added || undefined);
  }
  /**
   * Sets or removes the `disabled` boolean attribute.
   *
   * @since 0.1.0
   */
  disabled(disabled) {
    return this.attr("disabled", disabled ? "" : undefined);
  }
  /**
   * The controlled `value` of an `input`, `textarea` or `select`. The element
   * always shows it, whatever the user types, until the Model changes.
   *
   * A browser lets a file input's value only be emptied, so the browser host
   * writes `""` to one and skips any other value. See `InputPayload`.
   *
   * @since 0.1.0
   */
  value(value) {
    return this.prop("value", value);
  }
  /**
   * The controlled `checked` state of a checkbox or radio button.
   *
   * @since 0.1.0
   */
  checked(checked) {
    return this.prop("checked", checked);
  }
  /**
   * The controlled `selected` state of an `option`.
   *
   * @since 0.1.0
   */
  selected(selected) {
    return this.prop("selected", selected);
  }
  /**
   * The controlled `open` state of a `details` or `dialog`. On a `dialog`
   * it shows a non-modal dialog. `open` and `modal` set the same state, and
   * the last call wins.
   *
   * @since 0.1.0
   */
  open(open) {
    return this.prop("open", open);
  }
  /**
   * Shows a `dialog` as a modal while `modal` is true: in the top layer, with
   * a backdrop, the rest of the page inert and focus kept inside, and closed
   * otherwise. `open` and `modal` set the same state, `false`, `true` or
   * `"modal"`, and the last call wins.
   *
   * **Details**
   *
   * The Model decides when the modal closes. The browser host cancels its
   * close requests, such as Escape and, where `closedby` is supported, a
   * click on the backdrop, and sends them as `cancel`; a modal without a
   * `cancel` handler ignores them. Browsers may still close a modal whose close
   * requests keep being cancelled: Chromium 153 did after one or two
   * cancelled Escapes, depending on user activation, and other browsers may
   * differ. When the Model still says `true`, the host shows it again on the
   * next frame, which moves focus to the dialog's first focusable element.
   *
   * A form in the dialog is the app's, like any other: its submission comes
   * to `submit`, with the submitter's `name` and `value` in `entries`, and
   * `method="dialog"` neither closes the dialog nor sets `returnValue`.
   * `close` is sent for every close, the Model's included, except the
   * closes the host makes to switch between modal and non-modal.
   *
   * The server renders a modal dialog closed, since HTML has no attribute
   * for one, and the browser host shows it once the page is live.
   *
   * @since 0.1.0
   */
  modal(modal) {
    return this.prop("open", modal ? "modal" : false);
  }
  /**
   * Makes this element a popover in the top layer, `"manual"` or `"auto"`,
   * showing while `open` is true. Its state is its own, separate from a
   * `details` or `dialog`'s `open`. The last call wins.
   *
   * **Details**
   *
   * A `"manual"` popover is controlled: the browser host shows and hides it
   * as the Model says at every commit, whether or not its component
   * rendered, and when anything else changes it, such as a `popovertarget`
   * button, puts it back on the next frame. Use a `click` handler to open it.
   *
   * An `"auto"` popover is followed: the browser closes it on Escape, a
   * click outside, another auto popover opening or a modal dialog opening,
   * and sends `toggle`. The Model must follow it. The host shows or hides
   * it only when the Model's value changes, so a Model that ignores the
   * toggle still says open while the popover is closed, and it reopens only
   * once the value goes to `false` and back. The same holds when the
   * browser closes it without a `toggle`, as it does when the element moves
   * in the document. `popovertarget` and `commandfor` buttons work with an
   * auto popover.
   *
   * The server renders a popover closed, and the browser host shows it at
   * the first commit once the page is live. A popover removed while showing
   * closes without a `toggle`.
   *
   * Without the Popover API, the element is drawn in place, with no top
   * layer or light dismiss: `open` sets a `dialog`'s `open` attribute or
   * clears another element's `hidden`.
   *
   * @since 0.1.0
   */
  popover(mode, open) {
    return this.attr("popover", mode).prop("popoverOpen", open);
  }
  /**
   * Makes this element a drag source carrying `data`, strings by type such
   * as `{ "application/x-todo": id }`, and sets `draggable="true"`. The host
   * puts the data on the drag when it starts. Calling it again replaces the
   * data. Pair it with `on("dragstart", handler)` without options in either
   * order to keep both the data and the handler.
   *
   * @since 0.1.0
   */
  draggable(data, options) {
    const source = {
      data,
      effectAllowed: options?.effectAllowed
    };
    return View.withOwnFields(this, {
      eventOptions: {
        ...View.ownFields(this).eventOptions,
        dragstart: source
      }
    }).attr("draggable", "true");
  }
  /**
   * Registers an event handler. Without options, `on("dragstart", handler)`
   * preserves `draggable` options and `on("drop", handler)` preserves
   * `dropTarget` options. Explicit options replace them; options from an
   * earlier `on` call are replaced even when options are omitted.
   *
   * @since 0.1.0
   */
  on(event, handler, options) {
    if (options === undefined && (event === "dragstart" || event === "drop")) {
      const set = View.ownFields(this).eventOptions[event];
      const key = event === "dragstart" ? "data" : "accepts";
      if (set !== undefined && key in set) options = set;
    }
    return super.on(event, handler, options);
  }
  /**
   * Makes this element a drop target for drags carrying one of the
   * `accepts` types. Requires `on("drop", handler)` without options; call
   * them in either order. Calling `dropTarget` again replaces its options
   * and keeps the handler.
   *
   * **Details**
   *
   * While an accepted drag is over the target, the host cancels `dragenter`
   * and `dragover` so the browser allows the drop, and shows `dropEffect`. A
   * drag it doesn't accept is left alone, so the browser shows that it can't
   * be dropped and no `drop` comes. The drop's default is always cancelled,
   * whatever the handler returns, so a handler that returns `undefined`
   * still stops a dropped file from opening in the page.
   *
   * The active drop target is the innermost one on the pointer's path that
   * accepts the drag. Unlike `pointerenter`, `dragenter` and `dragleave` go
   * to the active target only: moving between its children sends nothing,
   * and moving into a nested target leaves the outer one.
   *
   * The active target is worked out from the drag's events, not from
   * rendering. After a `dragenter`, one `dragleave` follows when a later
   * drag event finds the drag over another target or none, the drag leaves
   * the window, is dropped (after `drop`) or ends. A render that removes
   * the target's `drop` handler or changes what it accepts takes effect on
   * the next `dragenter` or `dragover`, or when the drag ends, not during
   * the render, and the leave then goes to the handler the element has at
   * that point. Nothing is sent once the element's `dragleave` handler is
   * removed or its component is gone.
   *
   * `dragover` is for an active drop target that needs the pointer's
   * position, such as a list reordered by halves of its items. The host
   * sends at most one per animation frame, only when the position changed,
   * and drops a queued one when the target stops being active, goes away,
   * stops accepting the drag after a render or the drag ends.
   *
   * **Example** (A drop target for todos)
   *
   * ```ts
   * import type { Html } from "@effect/ui/html"
   *
   * declare const h: Html.Tags<string>
   *
   * const column = h.section
   *   .dropTarget({ accepts: ["application/x-todo"], dropEffect: "move" })
   *   .on("drop", ({ data }) => data["application/x-todo"])
   * ```
   *
   * @since 0.1.0
   */
  dropTarget(options) {
    const target = {
      ...options,
      preventDefault: "always"
    };
    return View.withOwnFields(this, {
      eventOptions: {
        ...View.ownFields(this).eventOptions,
        drop: target
      }
    });
  }
}
/**
 * The builder of an HTML element that takes children: a `VoidElement` plus
 * `children`.
 *
 * **Details**
 *
 * On `h`, a tag's root builder is also callable as shorthand for
 * `children`, for an element with no attributes: `h.span(title)` is
 * `h.span.children(title)`. Either way the result is the builder, so more
 * children and attributes can follow, and a second `children` adds after
 * the first.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export class Element extends VoidElement {
  children(...inputs) {
    return View.withContent(this, inputs);
  }
}
/**
 * Joins class tokens with one space, skipping `false`, `null`, `undefined`
 * and `""`.
 *
 * **When to use**
 *
 * Use to build a class string outside `Element.class`, such as an attribute
 * other than `class` or a value passed to a child component.
 *
 * **Details**
 *
 * Tokens are kept as written: there is no splitting, deduplication or
 * conflict resolution between utility classes. With no tokens left it returns
 * `""`.
 *
 * **Example** (Building a class string)
 *
 * ```ts import.meta.vitest
 * import { Html } from "@effect/ui/html"
 *
 * const tabClass = (active: boolean) => Html.classNames("tab", active && "tab-active")
 *
 * tabClass(true) // => "tab tab-active"
 * tabClass(false) // => "tab"
 * ```
 *
 * @stability experimental
 * @category attributes
 * @since 0.1.0
 */
export const classNames = (...tokens) => joinClassTokens(tokens);
const joinClassTokens = tokens => {
  let out = "";
  for (let i = 0; i < tokens.length; i++) {
    const token = tokens[i];
    if (token) out = out === "" ? token : out + " " + token;
  }
  return out;
};
/**
 * The tags that take children.
 *
 * @stability experimental
 * @category vocabulary
 * @since 0.1.0
 */
export const containerTags = ["a", "abbr", "address", "article", "aside", "audio", "b", "bdi", "bdo", "blockquote", "button", "canvas", "caption", "cite", "code", "colgroup", "data", "datalist", "dd", "del", "details", "dfn", "dialog", "div", "dl", "dt", "em", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup", "i", "iframe", "ins", "kbd", "label", "legend", "li", "main", "mark", "menu", "meter", "nav", "ol", "optgroup", "option", "output", "p", "picture", "pre", "progress", "q", "rp", "rt", "ruby", "s", "samp", "search", "section", "select", "slot", "small", "span", "strong", "sub", "summary", "sup", "table", "tbody", "td", "tfoot", "th", "thead", "time", "tr", "u", "ul", "var", "video"];
/**
 * Tags whose builders take no children, including `textarea`.
 * Set textarea content with `.value(...)`; it is not an HTML void element.
 *
 * @stability experimental
 * @category vocabulary
 * @since 0.1.0
 */
export const voidTags = ["br", "col", "hr", "img", "input", "source", "textarea", "track", "wbr"];
// ---------------------------------------------------------------------------
// svg
// ---------------------------------------------------------------------------
/**
 * Tags with named builders on `h` that render in the SVG namespace.
 *
 * @stability experimental
 * @category svg
 * @since 0.1.0
 */
export const svgTags = elements.svgTags;
/**
 * Phantom: carries `Elements` on the module, so the module namespace is a
 * `View.Vocabulary<Elements>`. It's `undefined` at runtime.
 *
 * @stability experimental
 * @category vocabulary
 * @since 0.1.0
 */
export const Elements = undefined;
/**
 * The vocabulary's name, which a host lists to show it.
 *
 * @stability experimental
 * @category vocabulary
 * @since 0.1.0
 */
export const name = "html";
const makeTags = () => {
  const out = {};
  for (const tag of containerTags) out[tag] = View.shorthand(new Element(tag));
  for (const tag of voidTags) out[tag] = new VoidElement(tag);
  // An SVG element is an `Element` at runtime; `SvgElement` narrows its type.
  for (const tag of svgTags) {
    out[tag === "text" ? "svgText" : tag] = View.shorthand(new Element(tag));
  }
  return out;
};
/**
 * The root element builders installed on `h`, one per tag, shared by every
 * render: a callable `View.shorthand` builder for a tag that takes
 * children, SVG tags included, and a `VoidElement` for a void tag.
 *
 * @stability experimental
 * @category vocabulary
 * @since 0.1.0
 */
export const tags = /*#__PURE__*/makeTags();
/**
 * The vocabulary alone: its name and its tags. `Html.component` passes it to
 * `Component.define`.
 *
 * **When to use**
 *
 * Use wherever `elements` is written by hand, in place of the module. A
 * bundler keeps every export of a module that is passed as a value, such as
 * `Host`, `classNames` and `ref`. With `Html.vocabulary` a bundle holds
 * only the exports the app names.
 *
 * @stability experimental
 * @category vocabulary
 * @since 0.1.0
 */
export const vocabulary = {
  name,
  tags
};
/**
 * Defines a component with the HTML element vocabulary already supplied,
 * equivalent to `Component.define({ ...options, elements: Html.vocabulary })`.
 *
 * **Example** (A counter component)
 *
 * ```ts import.meta.vitest
 * import { Html } from "@effect/ui/html"
 * import { Schema } from "effect"
 *
 * const Counter = Html.component({
 *   name: "Counter",
 *   model: Schema.Number,
 *   message: Schema.Literal("ClickedIncrement")
 * }).make({
 *   init: () => 0,
 *   update: ($) => $.model + 1,
 *   view: (h, count) => h.button.on("click", "ClickedIncrement").children(String(count))
 * })
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const component = /*#__PURE__*/Component.withElements(vocabulary);
// ---------------------------------------------------------------------------
// refs
// ---------------------------------------------------------------------------
/**
 * Declares a ref to an element of tag `tag`, HTML or SVG. Attaching it to
 * another tag doesn't compile. List rows use `Row.at(id)`.
 *
 * @stability experimental
 * @category refs
 * @since 0.1.0
 */
export const ref = (name, _tag) => Renderer.ref(name);
/**
 * A custom element builder with typed properties and events. Declared
 * event handlers receive the decoded `detail` as their payload.
 *
 * **Details**
 *
 * `P` maps each declared property to its value type and `E` each declared
 * event to its `detail`. A declared event replaces an HTML event of the same
 * name. `Node` defaults to `HTMLElementTagNameMap[Tag]`, or `HTMLElement`
 * for an unregistered tag, and types `ref` and `onMount`.
 * `CustomElement` adds a method per declared property.
 *
 * @stability experimental
 * @category custom elements
 * @since 0.1.0
 */
// oxlint-disable-next-line typescript/no-unsafe-declaration-merging
export class CustomElementBuilder extends Element {}
/**
 * Binds a custom element, a web component another library or your own code
 * defines, to the HTML vocabulary, with typed properties and events.
 *
 * **When to use**
 *
 * Use when an element's contract is declarative: JavaScript properties go
 * in and `CustomEvent`s come out, as with most Lit, Stencil or Shoelace
 * components. For an imperative API, such as a map or an editor you call
 * methods on, use `onMount`.
 *
 * **Details**
 *
 * Each declared property gets a method that writes it as a JavaScript
 * property, not an attribute, so arrays and objects work. The value is
 * written as given: the Schema types it but doesn't encode it. The browser
 * host writes it when it isn't `===` to the last one written, so a new array
 * on every render is written on every render, and resets it to `""`,
 * `false` or `null` when a render leaves it out. `value`, `checked`,
 * `selected` and `open` are plain properties on a custom element, not
 * controlled as on an `input`.
 * The server renders none of them: the browser host sets them when it adopts
 * the element.
 *
 * Use `on(event, handler)` for declared events. The handler receives
 * `detail` decoded by the event's Schema. Invalid `detail` is logged with
 * `console.error` and sends no message. A missing or
 * `null` `detail` that the Schema rejects is decoded again as `{}`, so
 * `Schema.Struct({})` declares an event without a payload. An event that
 * doesn't bubble reaches the element's own handler only.
 *
 * `prop` accepts declared properties, including names without a method
 * (see `CustomElementReserved`). For a single tag registered in
 * `HTMLElementTagNameMap`, it also infers writable fields beyond
 * `HTMLElement`, excluding methods and callbacks. Inferred values use
 * the fields' read types; explicit schemas take precedence. The registered
 * class also types `ref` and `onMount`.
 *
 * Declare schemas in `properties` for fluent property methods, callback
 * properties, or accessors whose setters accept a different type from
 * their getters' return types. Explicit schemas are also needed when the
 * tag is absent from `HTMLElementTagNameMap` or has a union type.
 *
 * HTML methods such as `class`, `style` and `on("click", ...)` remain
 * available unless a declared property replaces them. The app must still
 * register the element with `customElements.define`, often by importing
 * its package.
 *
 * Throws when `tag` isn't a custom element name, lowercase with a hyphen.
 *
 * In a test, `HtmlScene.fireElement` and `HtmlPlay.fireElement` send a
 * declared event with a typed `detail`.
 *
 * **Example** (A color picker web component)
 *
 * ```ts import.meta.vitest
 * import { UiSchema } from "@effect/ui"
 * import { Html } from "@effect/ui/html"
 * import { Schema } from "effect"
 *
 * const ColorPicker = Html.customElement({
 *   tag: "hex-color-picker",
 *   properties: { color: Schema.String },
 *   events: { "color-changed": Schema.Struct({ value: Schema.String }) }
 * })
 *
 * const Message = UiSchema.TaggedEnum({ ChangedColor: { color: Schema.String } })
 *
 * const Swatch = Html.component({
 *   name: "Swatch",
 *   model: Schema.String,
 *   message: Message
 * }).make({
 *   init: () => "#1e1b4b",
 *   update: { ChangedColor: (_, { color }) => color },
 *   view: (h, color) =>
 *     ColorPicker(h)
 *       .class("swatch")
 *       .color(color)
 *       .on("color-changed", ({ value }) => Message.ChangedColor({ color: value }))
 * })
 * ```
 *
 * @stability experimental
 * @category custom elements
 * @since 0.1.0
 */
export const customElement = config => {
  const {
    tag
  } = config;
  if (!/^[a-z][^A-Z\s]*-[^A-Z\s]*$/.test(tag)) {
    throw new Error(`Html.customElement: "${tag}" isn't a custom element name, which starts with a lowercase letter and holds a hyphen and no uppercase letter`);
  }
  const properties = config.properties ?? {};
  const events = config.events ?? {};
  const decoders = new Map(Object.entries(events).map(([event, schema]) => [event, Schema.decodeUnknownExit(schema)]));
  class Bound extends CustomElementBuilder {
    on(event, handler, options) {
      const decode = decoders.get(event);
      return super.on(event, decode === undefined ? handler : payload => {
        const detail = payload.detail;
        let exit = decode(detail);
        if (exit._tag === "Failure" && detail == null) exit = decode({});
        if (exit._tag === "Success") return handle(handler, exit.value);
        // oxlint-disable-next-line no-console
        console.error(`[@effect/ui/html/Html] <${tag}> sent "${event}" with a detail its Schema rejects, so it sends no message. ${exit.cause}`);
        return undefined;
      }, options);
    }
  }
  const core = new View.ContainerBuilder("");
  for (const name in properties) {
    if (name in core || name === "id" || name === "class" || name === "style") {
      continue;
    }
    Object.defineProperty(Bound.prototype, name, {
      value(value) {
        return this.prop(name, value);
      },
      writable: true,
      configurable: true
    });
  }
  const root = View.shorthand(new Bound(tag));
  return Object.assign(() => root, {
    tag,
    properties,
    events
  });
};
//# sourceMappingURL=Html.js.map