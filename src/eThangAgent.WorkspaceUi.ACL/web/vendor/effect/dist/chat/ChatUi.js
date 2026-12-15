/**
 * The plain elements of buttons, selects and modals.
 *
 * These are what goes on the wire, into `ChatTest` and into storage. Every
 * element is a Schema tagged struct and every value in one is already a
 * string. `ChatInteraction` holds the typed definitions that build them and
 * receive their clicks. A consumer that routes clicks itself builds them with
 * each schema's own `make`.
 *
 * **Details**
 *
 * - `post` and `edit` take a flat list of `Action`s beside the Markdown,
 *   and the adapter lays out the rows.
 * - Text in a modal is plain, not Markdown, because a Slack modal cannot hold
 *   a `markdown` block.
 *
 * @stability unstable
 * @since 4.1.5
 */
import * as Schema from "../Schema.js";
/**
 * Schema for the style of a button.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const ButtonStyle = /*#__PURE__*/Schema.Literals(["default", "primary", "danger"]);
/**
 * Schema for a button on a message.
 *
 * **Details**
 *
 * `value` is the encoded value, absent when the definition has no value
 * schema.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const Button = /*#__PURE__*/Schema.TaggedStruct("Button", {
  id: Schema.String,
  label: Schema.String,
  style: /*#__PURE__*/Schema.optionalKey(ButtonStyle),
  value: /*#__PURE__*/Schema.optionalKey(Schema.String)
});
/**
 * Schema for a button that opens a URL.
 *
 * **Details**
 *
 * It produces no click, so it has no id and no handler.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const LinkButton = /*#__PURE__*/Schema.TaggedStruct("LinkButton", {
  label: Schema.String,
  url: Schema.String
});
/**
 * Schema for one option of a select. `value` is the encoded value.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const SelectOption = /*#__PURE__*/Schema.Struct({
  label: Schema.String,
  value: Schema.String
});
/**
 * Schema for a single-choice select on a message.
 *
 * **Details**
 *
 * `selected` is the `value` of the option shown as chosen.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const Select = /*#__PURE__*/Schema.TaggedStruct("Select", {
  id: Schema.String,
  placeholder: /*#__PURE__*/Schema.optionalKey(Schema.String),
  options: /*#__PURE__*/Schema.Array(SelectOption),
  selected: /*#__PURE__*/Schema.optionalKey(Schema.String)
});
/**
 * Schema for what `post` and `edit` take in `actions`.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const Action = /*#__PURE__*/Schema.Union([Button, LinkButton, Select]);
/**
 * Schema for a text input in a modal, one line or several.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const TextInput = /*#__PURE__*/Schema.TaggedStruct("TextInput", {
  id: Schema.String,
  label: Schema.String,
  multiline: /*#__PURE__*/Schema.optionalKey(Schema.Boolean),
  placeholder: /*#__PURE__*/Schema.optionalKey(Schema.String),
  initial: /*#__PURE__*/Schema.optionalKey(Schema.String),
  optional: /*#__PURE__*/Schema.optionalKey(Schema.Boolean),
  minLength: /*#__PURE__*/Schema.optionalKey(Schema.Int),
  maxLength: /*#__PURE__*/Schema.optionalKey(Schema.Int)
});
/**
 * Schema for a single-choice select in a modal.
 *
 * **Details**
 *
 * Both `ChatInteraction.choice` and `ChatInteraction.selectInput` fields
 * become this. `initial` is the `value` of the option chosen when the modal
 * opens.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const SelectInput = /*#__PURE__*/Schema.TaggedStruct("SelectInput", {
  id: Schema.String,
  label: Schema.String,
  placeholder: /*#__PURE__*/Schema.optionalKey(Schema.String),
  options: /*#__PURE__*/Schema.Array(SelectOption),
  initial: /*#__PURE__*/Schema.optionalKey(Schema.String),
  optional: /*#__PURE__*/Schema.optionalKey(Schema.Boolean)
});
/**
 * Schema for plain text in a modal.
 *
 * **Details**
 *
 * Not Markdown: a Slack modal cannot hold a `markdown` block.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const Text = /*#__PURE__*/Schema.TaggedStruct("Text", {
  text: Schema.String
});
/**
 * Schema for one element of a modal.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const ModalElement = /*#__PURE__*/Schema.Union([TextInput, SelectInput, Text]);
/**
 * Schema for a modal.
 *
 * **Details**
 *
 * - `metadata` is the consumer's encoded metadata. The adapter adds the
 *   thread and message of the click that opened the modal beside it.
 * - The elements are shown in order.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const Modal = /*#__PURE__*/Schema.TaggedStruct("Modal", {
  id: Schema.String,
  title: Schema.String,
  submitLabel: /*#__PURE__*/Schema.optionalKey(Schema.String),
  metadata: /*#__PURE__*/Schema.optionalKey(Schema.String),
  elements: /*#__PURE__*/Schema.Array(ModalElement)
});
/**
 * Creates a button that opens a URL.
 *
 * **When to use**
 *
 * Use to put a link beside the buttons of a message. It is the one element
 * with no definition in `ChatInteraction`, since it produces no click.
 *
 * **Example** (Posting a link button)
 *
 * ```ts
 * import { Effect } from "effect"
 * import { Chat, ChatThread, ChatUi } from "effect/chat"
 *
 * const program = Effect.gen(function*() {
 *   const chat = yield* Chat.Chat
 *   yield* chat.post(ChatThread.make("slack", "T1/C1"), {
 *     markdown: "The diff is ready.",
 *     actions: [ChatUi.linkButton({ label: "Diff", url: "https://example.com/diff" })]
 *   })
 * })
 * ```
 *
 * @stability unstable
 * @category constructors
 * @since 4.1.5
 */
export const linkButton = options => LinkButton.make({
  label: options.label,
  url: options.url
});
//# sourceMappingURL=ChatUi.js.map