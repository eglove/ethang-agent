/**
 * Typed buttons, selects, modals and slash commands, and the service that
 * receives their clicks, submits and commands.
 *
 * A definition carries an element's id and the schemas of its values. It
 * builds the element to post (`of`, `open`) and gives the typed slot of its
 * handler, the way `Rpc` and `RpcGroup` do. A `group` of definitions becomes a
 * layer of handlers, and `layer` provides the `Handler` service that adapters
 * call.
 *
 * **Example** (A button that opens a modal)
 *
 * ```ts
 * import { Effect, Layer, Schema } from "effect"
 * import { ChatInteraction } from "effect/chat"
 *
 * const Deploy = Schema.Struct({ version: Schema.String })
 *
 * const Reject = ChatInteraction.button("reject", { label: "Reject", style: "danger", value: Deploy })
 * const RejectReason = ChatInteraction.modal("reject-reason", {
 *   title: "Reject deploy",
 *   metadata: Deploy,
 *   fields: {
 *     reason: ChatInteraction.textInput({ label: "Reason", multiline: true })
 *   }
 * })
 *
 * const Interactions = ChatInteraction.group(Reject, RejectReason).toLayer({
 *   reject: (click) => Effect.succeed(RejectReason.open({ metadata: click.value })),
 *   "reject-reason": (submit) =>
 *     submit.values.reason.length < 10
 *       ? Effect.succeed(ChatInteraction.errors({ reason: "Say a bit more." }))
 *       : Effect.succeed(ChatInteraction.close)
 * }).pipe(Layer.provideMerge(ChatInteraction.layer()))
 * ```
 *
 * **Details**
 *
 * - Clicks, submits and commands are not `ChatEvent`s. They need an answer
 *   inside the platform's 3 seconds, so they go to `Handler`, which answers
 *   by return value and has no error channel.
 * - Slack and Discord don't redeliver a click, a submit or a command, so
 *   interactions carry no dedupe key. An adapter whose platform does
 *   redeliver them documents a delivery key of its own.
 *
 * @stability unstable
 * @since 4.1.5
 */
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import * as Fiber from "../Fiber.js";
import * as Layer from "../Layer.js";
import * as Option from "../Option.js";
import * as Schema from "../Schema.js";
import * as SchemaAST from "../SchemaAST.js";
import { ChatError, interactionExpired, NotFound } from "./ChatError.js";
import { ChatThread } from "./ChatThread.js";
import * as ChatUi from "./ChatUi.js";
// -----------------------------------------------------------------------------
// events
// -----------------------------------------------------------------------------
const origin = {
  thread: ChatThread,
  messageId: Schema.String,
  userId: Schema.String,
  raw: Schema.Json
};
/**
 * Schema for a click on a button.
 *
 * **Details**
 *
 * - `value` is still encoded, and absent for a button with no value.
 * - `thread` and `messageId` are where the message carrying the button
 *   lives. `raw` is the platform's interaction payload.
 *
 * **Gotchas**
 *
 * On a command's private answer, `messageId` still tells which answer was
 * clicked, but no message op works with it: `edit`, `delete` and
 * `fetchMessage` can't reach a private answer. On Slack `chat.update` on it
 * answered `message_not_found` live, and `edit` fails `NotFound`. On
 * Discord only the interaction's token reaches it, which is from Discord's
 * docs and was not run. Only `raw` tells the two apart: Slack's
 * `container.is_ephemeral`, Discord's `message.flags` with 64.
 *
 * @stability unstable
 * @category events
 * @since 4.1.5
 */
export const ButtonClicked = /*#__PURE__*/Schema.TaggedStruct("ButtonClicked", {
  id: Schema.String,
  value: /*#__PURE__*/Schema.optionalKey(Schema.String),
  ...origin
});
/**
 * Schema for a choice in a select on a message. `value` is the chosen
 * option's value, still encoded. `messageId` is as on `ButtonClicked`: on a
 * command's private answer it tells which answer it was, and no message op
 * works with it.
 *
 * @stability unstable
 * @category events
 * @since 4.1.5
 */
export const SelectChanged = /*#__PURE__*/Schema.TaggedStruct("SelectChanged", {
  id: Schema.String,
  value: Schema.String,
  ...origin
});
/**
 * Schema for a modal submit.
 *
 * **Details**
 *
 * - `thread` and `messageId` are those of the click that opened the modal.
 *   A modal a command opened carries the command's `thread` and no
 *   `messageId`. A modal opened from a command's private answer carries
 *   that answer's id, which no message op works with, as on
 *   `ButtonClicked`.
 * - `metadata` is still encoded.
 * - `values` are by field id, still encoded. An optional field left empty
 *   has no key.
 *
 * @stability unstable
 * @category events
 * @since 4.1.5
 */
export const ModalSubmitted = /*#__PURE__*/Schema.TaggedStruct("ModalSubmitted", {
  id: Schema.String,
  metadata: /*#__PURE__*/Schema.optionalKey(Schema.String),
  values: /*#__PURE__*/Schema.Record(Schema.String, Schema.String),
  thread: ChatThread,
  messageId: /*#__PURE__*/Schema.optionalKey(Schema.String),
  userId: Schema.String,
  raw: Schema.Json
});
/**
 * Schema for a slash command.
 *
 * **Details**
 *
 * - `id` is the command's name, without the slash.
 * - `text` is what was typed after the name, as the platform sent it, and
 *   empty when nothing was. It is not normalised.
 * - `thread` is where the command was typed. On Slack that is always a
 *   channel or a direct: Slack does not deliver an app's command typed in a
 *   thread. There is no `messageId`, since a command comes from no message.
 * - `raw` is the platform's payload. It holds what `Chat.followUp` needs,
 *   so it is a credential for as long as `limits.followUpAge`.
 *
 * @stability unstable
 * @category events
 * @since 4.1.5
 */
export const CommandInvoked = /*#__PURE__*/Schema.TaggedStruct("CommandInvoked", {
  id: Schema.String,
  text: Schema.String,
  thread: ChatThread,
  userId: Schema.String,
  raw: Schema.Json
});
/**
 * Schema for what an adapter hands to `Handler`.
 *
 * **Details**
 *
 * Not part of `ChatEvent`: these need an answer inside the platform's 3
 * seconds.
 *
 * @stability unstable
 * @category events
 * @since 4.1.5
 */
export const Interaction = /*#__PURE__*/Schema.Union([ButtonClicked, SelectChanged, ModalSubmitted, CommandInvoked]);
// -----------------------------------------------------------------------------
// replies
// -----------------------------------------------------------------------------
/**
 * Schema for the reply that acknowledges a click. It is also what the handler
 * service answers a command with no definition, which the adapter sends
 * nothing for.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const Ack = /*#__PURE__*/Schema.TaggedStruct("Ack", {});
/**
 * Schema for the reply that opens a modal. A click or a command can return
 * it.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const OpenModal = /*#__PURE__*/Schema.TaggedStruct("OpenModal", {
  modal: ChatUi.Modal
});
/**
 * Schema for the reply that closes a submitted modal.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const Close = /*#__PURE__*/Schema.TaggedStruct("Close", {});
/**
 * Schema for the reply that puts a message under each named field of a
 * submitted modal. `errors` is by field id.
 *
 * **Details**
 *
 * With `modalErrors` the modal stays open with the messages under its
 * fields. Without it the adapter answers some other way: on Discord a private
 * reply lists them and the modal closes.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const Errors = /*#__PURE__*/Schema.TaggedStruct("Errors", {
  errors: /*#__PURE__*/Schema.Record(Schema.String, Schema.String)
});
/**
 * Schema for who sees the answer to a command: `"ephemeral"` for the person
 * who ran it, `"public"` for the channel.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const Visibility = /*#__PURE__*/Schema.Literals(["ephemeral", "public"]);
/**
 * Schema for the reply that answers a command with a message, at once.
 *
 * **Details**
 *
 * `markdown` and `actions` are rendered and checked the way `post` renders
 * and checks them, with the default post options. `withPostOptions` does
 * not reach it, so it never mentions anyone: on Slack a mention token is
 * escaped and shows as text, and on Discord it renders and notifies nobody.
 * The message gets no id: it cannot be edited, deleted or fetched
 * afterwards. A click on its elements carries a `messageId`, which for a
 * private answer tells which answer it was and works with no message op.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const Respond = /*#__PURE__*/Schema.TaggedStruct("Respond", {
  markdown: Schema.String,
  actions: /*#__PURE__*/Schema.optionalKey(/*#__PURE__*/Schema.Array(ChatUi.Action)),
  visibility: Visibility
});
/**
 * Schema for the reply that says a command's answer comes later, and the
 * value `Chat.followUp` takes to send it.
 *
 * **Details**
 *
 * - It is plain data, so it can go on a queue to another process.
 * - `visibility` is fixed here. `followUp` has none of its own.
 * - The first `followUp` for it is the answer. A second one is
 *   platform-specific: Slack posts another message, up to five, and Discord
 *   overwrites the first. Neither adapter stops it.
 *
 * **Gotchas**
 *
 * It holds the command's `raw`, which is a credential for as long as
 * `limits.followUpAge`.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const Defer = /*#__PURE__*/Schema.TaggedStruct("Defer", {
  command: CommandInvoked,
  visibility: Visibility
});
/**
 * Schema for what `handle` gives when the handler ran past the deadline.
 *
 * **Gotchas**
 *
 * `Late` is never sent to a platform. It is a tagged struct, so it is itself
 * a JSON value: test for it with `Schema.is(ChatInteraction.Late)`.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const Late = /*#__PURE__*/Schema.TaggedStruct("Late", {});
/**
 * Acknowledges a click.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const ack = /*#__PURE__*/Ack.make({});
/**
 * Closes a submitted modal.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const close = /*#__PURE__*/Close.make({});
/**
 * Puts a message under each named field of a submitted modal.
 *
 * **Details**
 *
 * In a typed submit handler, only the modal's input ids are accepted.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const errors = errors => Errors.make({
  errors
});
/**
 * Answers a command with a message, at once.
 *
 * **Details**
 *
 * `visibility` defaults to `"ephemeral"`: only the person who ran the
 * command sees it. A platform without `ephemeral` refuses a private answer
 * and sends nothing. It never sends it publicly instead.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const respond = options => Respond.make({
  markdown: options.markdown,
  ...optional("actions", options.actions),
  visibility: options.visibility ?? "ephemeral"
});
/**
 * Answers a command with a promise of a later answer, sent with
 * `Chat.followUp`.
 *
 * **When to use**
 *
 * Use when the work does not fit in the deadline. The handler returns the
 * deferral and hands it to whatever does the work.
 *
 * **Details**
 *
 * - `visibility` defaults to `"ephemeral"`, and holds for the follow-up.
 * - One `Chat.followUp` per deferral is the portable contract. The first
 *   call is the answer. A second is platform-specific: a new message on
 *   Slack, up to five, and an overwrite of the first on Discord.
 *
 * @stability unstable
 * @category replies
 * @since 4.1.5
 */
export const defer = (command, options) => Defer.make({
  command,
  visibility: options?.visibility ?? "ephemeral"
});
// -----------------------------------------------------------------------------
// values
// -----------------------------------------------------------------------------
/**
 * The type id of definitions and groups.
 *
 * @stability unstable
 * @category type ids
 * @since 4.1.5
 */
export const TypeId = "~effect/chat/ChatInteraction";
const wires = /*#__PURE__*/new WeakMap();
const stringOnly = ast => {
  switch (ast._tag) {
    case "String":
    case "TemplateLiteral":
      return true;
    case "Literal":
      return typeof ast.literal === "string";
    case "Union":
      return ast.types.length > 0 && ast.types.every(stringOnly);
    default:
      return false;
  }
};
const wireOf = schema => {
  let wire = wires.get(schema);
  if (wire === undefined) {
    const codec = Schema.toCodecJson(schema);
    const decode = Schema.decodeUnknownOption(codec);
    wire = {
      raw: stringOnly(SchemaAST.toEncoded(codec.ast)),
      encode: Schema.encodeUnknownSync(codec),
      decode: encoded => {
        try {
          return decode(encoded);
        } catch {
          return Option.none();
        }
      }
    };
    wires.set(schema, wire);
  }
  return wire;
};
/**
 * Encodes a value into the string an element carries.
 *
 * **When to use**
 *
 * Use when routing clicks yourself. `of` and `open` already run it.
 *
 * **Details**
 *
 * The value goes through `Schema.toCodecJson`. The form on the wire is decided
 * once per schema, from the codec's encoded side, never per value:
 *
 * - when the encoded side can only be a string (`String`, a brand of it,
 *   string literals, a template literal, or a union of those), the string is
 *   sent as it is
 * - otherwise the encoded value goes through `JSON.stringify`, and back
 *   through `JSON.parse`
 *
 * **Gotchas**
 *
 * Throws when the value has no JSON form, as `Schema.encodeSync` does.
 *
 * @stability unstable
 * @category values
 * @since 4.1.5
 */
export const encodeValue = (schema, value) => {
  const wire = wireOf(schema);
  const encoded = wire.encode(value);
  if (wire.raw) return encoded;
  const json = JSON.stringify(encoded);
  if (json === undefined) throw new Error("ChatInteraction.encodeValue: the value has no JSON form");
  return json;
};
/**
 * Decodes the string an element carried, as `encodeValue` wrote it.
 *
 * **Details**
 *
 * Gives none for a string that no longer decodes, which is what a value
 * posted under an older schema can do.
 *
 * @stability unstable
 * @category values
 * @since 4.1.5
 */
export const decodeValue = (schema, encoded) => {
  const wire = wireOf(schema);
  if (wire.raw) return wire.decode(encoded);
  let parsed;
  try {
    parsed = JSON.parse(encoded);
  } catch {
    return Option.none();
  }
  return wire.decode(parsed);
};
const optional = (key, value) => value === undefined ? {} : {
  [key]: value
};
/**
 * Defines a button.
 *
 * **Details**
 *
 * - The id names the handler in a `group`. It is sent to the platform as is,
 *   and counts toward `limits.actionDataLength` with the encoded value.
 * - With no `value` schema the button carries no value, and its click's
 *   `value` is `undefined`.
 *
 * @stability unstable
 * @category definitions
 * @since 4.1.5
 */
export const button = (id, options) => {
  const value = options.value;
  return {
    [TypeId]: TypeId,
    kind: "button",
    id,
    label: options.label,
    style: options.style,
    value,
    of: (...args) => {
      const overrides = value === undefined ? args[0] : args[1];
      return {
        _tag: "Button",
        id,
        label: overrides?.label ?? options.label,
        ...optional("style", overrides?.style ?? options.style),
        ...optional("value", value === undefined ? undefined : encodeValue(value, args[0]))
      };
    }
  };
};
/**
 * Defines a single-choice select for a message.
 *
 * **Details**
 *
 * With no `value` schema the options' values are plain strings.
 *
 * @stability unstable
 * @category definitions
 * @since 4.1.5
 */
export const select = (id, options) => {
  const value = options.value;
  const encode = option => value === undefined ? option : encodeValue(value, option);
  return {
    [TypeId]: TypeId,
    kind: "select",
    id,
    placeholder: options.placeholder,
    value,
    of: args => ({
      _tag: "Select",
      id,
      ...optional("placeholder", options.placeholder),
      options: args.options.map(option => ({
        label: option.label,
        value: encode(option.value)
      })),
      ...optional("selected", args.selected === undefined ? undefined : encode(args.selected))
    })
  };
};
/**
 * Defines a text input for a modal. Its id is its key in `fields`.
 *
 * **Details**
 *
 * Its value is a `string`, or `string | undefined` when `optional` is true.
 *
 * @stability unstable
 * @category fields
 * @since 4.1.5
 */
export const textInput = options => ({
  [TypeId]: TypeId,
  kind: "textInput",
  label: options.label,
  multiline: options.multiline ?? false,
  placeholder: options.placeholder,
  optional: options.optional ?? false,
  minLength: options.minLength,
  maxLength: options.maxLength
});
/**
 * Defines a select for a modal whose options are fixed here. Its value is the
 * union of the option values.
 *
 * @stability unstable
 * @category fields
 * @since 4.1.5
 */
export const choice = options => ({
  [TypeId]: TypeId,
  kind: "choice",
  label: options.label,
  placeholder: options.placeholder,
  options: options.options,
  optional: options.optional ?? false
});
/**
 * Defines a select for a modal. Its id is its key in `fields`, and its
 * options are given to the modal's `open`.
 *
 * @stability unstable
 * @category fields
 * @since 4.1.5
 */
export const selectInput = options => ({
  [TypeId]: TypeId,
  kind: "selectInput",
  label: options.label,
  placeholder: options.placeholder,
  value: options.value,
  optional: options.optional ?? false
});
/**
 * Defines plain text for a modal. It has no value, so its key is not in
 * `submit.values`.
 *
 * **Gotchas**
 *
 * The text is plain, not Markdown.
 *
 * @stability unstable
 * @category fields
 * @since 4.1.5
 */
export const text = text => ({
  [TypeId]: TypeId,
  kind: "text",
  text
});
/**
 * Defines a modal.
 *
 * **Details**
 *
 * - The id names the submit's handler in a `group`. With the encoded
 *   metadata it counts toward `limits.modalMetadataLength`.
 * - Inputs and texts together count toward `limits.modalFields`.
 *
 * **Gotchas**
 *
 * A modal the platform will not take can only fail after the click's or
 * command's handler returned it: the adapter opens nothing and calls
 * `Handler.refused`. A portable modal has a title of 24 or less, labels of 45
 * or less, at most 5 fields, and an id plus metadata under 100 characters.
 *
 * @stability unstable
 * @category definitions
 * @since 4.1.5
 */
export const modal = (id, options) => {
  const metadata = options.metadata;
  const open = args => {
    const elements = [];
    for (const [field, definition] of Object.entries(options.fields)) {
      const initial = args?.initial?.[field];
      switch (definition.kind) {
        case "text":
          {
            elements.push({
              _tag: "Text",
              text: definition.text
            });
            break;
          }
        case "textInput":
          {
            elements.push({
              _tag: "TextInput",
              id: field,
              label: definition.label,
              ...optional("multiline", definition.multiline ? true : undefined),
              ...optional("placeholder", definition.placeholder),
              ...optional("initial", initial),
              ...optional("optional", definition.optional ? true : undefined),
              ...optional("minLength", definition.minLength),
              ...optional("maxLength", definition.maxLength)
            });
            break;
          }
        case "choice":
        case "selectInput":
          {
            const schema = definition.kind === "selectInput" ? definition.value : undefined;
            const encode = value => schema === undefined ? value : encodeValue(schema, value);
            const choices = definition.kind === "choice" ? definition.options : args?.options?.[field] ?? [];
            elements.push({
              _tag: "SelectInput",
              id: field,
              label: definition.label,
              ...optional("placeholder", definition.placeholder),
              options: choices.map(option => ({
                label: option.label,
                value: encode(option.value)
              })),
              ...optional("initial", initial === undefined ? undefined : encode(initial)),
              ...optional("optional", definition.optional ? true : undefined)
            });
            break;
          }
      }
    }
    return OpenModal.make({
      modal: {
        _tag: "Modal",
        id,
        title: options.title,
        ...optional("submitLabel", options.submitLabel),
        ...optional("metadata", metadata === undefined ? undefined : encodeValue(metadata, args?.metadata)),
        elements
      }
    });
  };
  return {
    [TypeId]: TypeId,
    kind: "modal",
    id,
    title: options.title,
    submitLabel: options.submitLabel,
    metadata,
    fields: options.fields,
    open: open
  };
};
/**
 * Defines a slash command.
 *
 * **Details**
 *
 * - The id is the command's name without the slash. It shares the registry's
 *   id space with buttons, selects and modals.
 * - Slack sends everything typed after the name as one string. Discord gets
 *   one `STRING` option named `argument.name`, and a command with no
 *   `argument` has no options.
 * - `argument.required` defaults to false. Discord's client enforces it.
 *   Slack cannot, so a portable handler still checks for an empty `text`.
 *
 * **Gotchas**
 *
 * A portable name matches `^[a-z0-9_-]{1,31}$` and a portable description is
 * 100 characters or less. Neither is checked here.
 *
 * @stability unstable
 * @category definitions
 * @since 4.1.5
 */
export const command = (id, options) => ({
  [TypeId]: TypeId,
  kind: "command",
  id,
  description: options.description,
  argument: options.argument === undefined ? undefined : {
    name: options.argument.name,
    description: options.argument.description,
    required: options.argument.required ?? false
  }
});
// -----------------------------------------------------------------------------
// decoding
// -----------------------------------------------------------------------------
const matches = (definition, event) => {
  switch (event._tag) {
    case "ButtonClicked":
      return definition.kind === "button";
    case "SelectChanged":
      return definition.kind === "select";
    case "ModalSubmitted":
      return definition.kind === "modal";
    case "CommandInvoked":
      return definition.kind === "command";
  }
};
const decodeSubmit = (definition, event) => {
  let metadata = undefined;
  if (definition.metadata !== undefined) {
    if (event.metadata === undefined) return Option.none();
    const decoded = decodeValue(definition.metadata, event.metadata);
    if (Option.isNone(decoded)) return decoded;
    metadata = decoded.value;
  }
  const values = {};
  for (const [id, field] of Object.entries(definition.fields)) {
    if (field.kind === "text") continue;
    const encoded = Object.hasOwn(event.values, id) ? event.values[id] : undefined;
    if (encoded === undefined) {
      if (!field.optional) return Option.none();
      values[id] = undefined;
      continue;
    }
    switch (field.kind) {
      case "textInput":
        {
          values[id] = encoded;
          break;
        }
      case "choice":
        {
          if (!field.options.some(option => option.value === encoded)) return Option.none();
          values[id] = encoded;
          break;
        }
      case "selectInput":
        {
          if (field.value === undefined) {
            values[id] = encoded;
            break;
          }
          const decoded = decodeValue(field.value, encoded);
          if (Option.isNone(decoded)) return decoded;
          values[id] = decoded.value;
          break;
        }
    }
  }
  return Option.some({
    ...base(event),
    metadata,
    values
  });
};
const base = event => ({
  id: event.id,
  thread: event.thread,
  messageId: event.messageId,
  userId: event.userId,
  raw: event.raw
});
/** The event as the definition's handler takes it, or none when its value no longer decodes. */
const decodeEvent = (definition, event) => {
  switch (event._tag) {
    case "ButtonClicked":
      {
        if (definition.kind !== "button") return Option.none();
        if (definition.value === undefined) return Option.some({
          ...base(event),
          value: undefined
        });
        if (event.value === undefined) return Option.none();
        return Option.map(decodeValue(definition.value, event.value), value => ({
          ...base(event),
          value
        }));
      }
    case "SelectChanged":
      {
        if (definition.kind !== "select") return Option.none();
        if (definition.value === undefined) return Option.some({
          ...base(event),
          value: event.value
        });
        return Option.map(decodeValue(definition.value, event.value), value => ({
          ...base(event),
          value
        }));
      }
    case "ModalSubmitted":
      {
        return definition.kind === "modal" ? decodeSubmit(definition, event) : Option.none();
      }
    case "CommandInvoked":
      {
        return definition.kind === "command" ? Option.some(event) : Option.none();
      }
  }
};
const fallback = event => event._tag === "ModalSubmitted" ? close : ack;
const groupLists = /*#__PURE__*/new WeakMap();
const makeGroup = list => {
  const self = {
    [TypeId]: TypeId,
    definitions: new Map(list.map(definition => [definition.id, definition])),
    add: (...definitions) => makeGroup([...list, ...definitions]),
    merge: (...groups) => makeGroup([...list, ...groups.flatMap(group => groupLists.get(group) ?? [])]),
    toLayer: build => Layer.effectDiscard(Effect.gen(function* () {
      const handlers = Effect.isEffect(build) ? yield* build : build;
      const context = yield* Effect.context();
      const registry = yield* Registry;
      yield* registry.register(list.map(definition => ({
        definition,
        handle: event => {
          const typed = decodeEvent(definition, event);
          return Option.isNone(typed) ? Effect.succeed(fallback(event)) : Effect.provideContext(handlers[definition.id](typed.value), context);
        }
      })));
    })),
    of: handlers => handlers
  };
  groupLists.set(self, list);
  return self;
};
/**
 * Groups definitions so their handlers can be registered together.
 *
 * @stability unstable
 * @category groups
 * @since 4.1.5
 */
export const group = (...definitions) => makeGroup(definitions);
// -----------------------------------------------------------------------------
// handler service and registry
// -----------------------------------------------------------------------------
/**
 * What an adapter calls with an interaction. Public, for a consumer that
 * routes clicks itself.
 *
 * **Details**
 *
 * - The contract is to answer inside the platform's 3 seconds. There is no
 *   error channel: a handler that cannot do its work still has to answer.
 * - `refused` is called when a click's handler returned `OpenModal` and no
 *   modal opened, after the click was acked: by the adapter (the platform
 *   has no `modals`, the modal's id plus metadata is over
 *   `limits.modalMetadataLength`, it has more than `limits.modalFields`
 *   fields, a title or label is too long, or the platform refused the call)
 *   or by `handle` (the reply came after the deadline).
 * - A command's reply can be refused too: a private answer without
 *   `ephemeral`, an element the platform lacks, an answer over
 *   `limits.messageLength` or an element limit, a modal that cannot open,
 *   or a refusal by the platform. A submit's replies always have an answer
 *   the adapter can give.
 * - `command` answers `Ack` for a command it has no definition for, and the
 *   adapter sends nothing for that. On Discord another library in the same
 *   process can still answer it.
 *
 * **Gotchas**
 *
 * Neither platform redelivers a click or a submit, so there is no dedupe key.
 * A submit can still arrive twice for one modal: a handler that runs past
 * the deadline is interrupted, the platform shows its own error, the modal
 * stays open and the user can submit again. Nothing marks the second one as
 * a repeat, and the first run may have been cut off part way.
 *
 * @stability unstable
 * @category services
 * @since 4.1.5
 */
export class Handler extends /*#__PURE__*/Context.Service()("effect/chat/ChatInteraction/Handler") {}
const lateClick = event => new ChatError({
  platform: event.thread.platform,
  op: "openModal",
  reason: new NotFound({
    detail: interactionExpired
  })
});
/**
 * Calls `Handler.click`, `Handler.submit` or `Handler.command` and gives
 * the reply, or `Late` when `deadline` passes first.
 *
 * **When to use**
 *
 * Use to deliver an interaction from an adapter. This is the one place the
 * deadline rule lives. Both adapters and
 * `ChatTest` call it, and a third-party adapter should.
 *
 * **Details**
 *
 * - A late click leaves its handler running, detached from the caller. When
 *   it later returns `OpenModal`, the modal is dropped and `Handler.refused`
 *   is called with a `ChatError` whose reason is `NotFound`, op `openModal`,
 *   detail `interaction_expired`, platform `event.thread.platform`.
 * - A late submit or command interrupts its handler. `Late` is given at the
 *   deadline, without waiting for the handler's finalizers to finish. A
 *   command handler that cannot answer in time returns `defer` first.
 * - `deadline` is the handler's share of the platform's 3 seconds, not the 3
 *   seconds. The adapter subtracts what its own answer costs. This function
 *   knows no platform.
 *
 * **Gotchas**
 *
 * A late click's handler keeps running only if the runtime lets it. One that
 * stops work once the response is sent (Cloudflare Workers without
 * `waitUntil`) kills it.
 *
 * @stability unstable
 * @category handling
 * @since 4.1.5
 */
export const handle = (event, deadline) =>
// Keep startup and the deadline handoff atomic with respect to caller interruption.
Effect.uninterruptibleMask(restore => Effect.gen(function* () {
  const handler = yield* Handler;
  // Detached, so the reply at the deadline waits for neither a late click nor a late submit's cleanup.
  const fiber = yield* Effect.forkDetach(event._tag === "ModalSubmitted" ? handler.submit(event) : event._tag === "CommandInvoked" ? handler.command(event) : handler.click(event));
  const exit = yield* Effect.onInterrupt(restore(Effect.timeoutOption(Fiber.await(fiber), deadline)), () => Fiber.interrupt(fiber));
  if (Option.isSome(exit)) return yield* exit.value;
  if (event._tag === "ModalSubmitted" || event._tag === "CommandInvoked") {
    // Interrupt without delaying the deadline reply.
    yield* Effect.forkDetach(Fiber.interrupt(fiber));
    return late;
  }
  yield* Effect.forkDetach(Effect.flatMap(Fiber.await(fiber), exit => Exit.isSuccess(exit) && exit.value._tag === "OpenModal" ? handler.refused(event, lateClick(event)) : Effect.void));
  return late;
}));
const late = /*#__PURE__*/Late.make({});
/**
 * Where groups put their handlers. `ChatInteraction.layer` provides it.
 *
 * **Details**
 *
 * `register` dies when an id is already registered.
 *
 * @stability unstable
 * @category services
 * @since 4.1.5
 */
export class Registry extends /*#__PURE__*/Context.Service()("effect/chat/ChatInteraction/Registry") {}
/**
 * The `Handler` that routes by id to the registered definitions, and an
 * empty `Registry`. Group layers go on top with `Layer.provideMerge`.
 *
 * **Details**
 *
 * - An interaction with an unknown id, or with a value that no longer
 *   decodes, is logged and answered `ack` or `close`. `unhandled` sees it
 *   first. It cannot change the answer.
 * - A command with an unknown id is answered `ack`, which the adapter sends
 *   nothing for, and logged at debug level: on Discord it may belong to
 *   another library in the same process.
 * - `Handler.refused` is routed to `unhandled` too, as `ReplyRefused`, and
 *   logged.
 *
 * @stability unstable
 * @category layers
 * @since 4.1.5
 */
export const layer = options => Layer.effectContext(Effect.gen(function* () {
  const context = yield* Effect.context();
  const entries = new Map();
  const report = (event, why, message) => Effect.andThen(options?.unhandled === undefined ? Effect.void : Effect.provideContext(options.unhandled(event, why), context), (event._tag === "CommandInvoked" && why.reason === "UnknownId" ? Effect.logDebug(message) : Effect.logWarning(message)).pipe(Effect.annotateLogs({
    "chat.platform": event.thread.platform,
    "chat.interaction.id": event.id,
    "chat.interaction.reason": why.reason
  })));
  const route = event => Effect.suspend(() => {
    const entry = entries.get(event.id);
    if (entry === undefined || !matches(entry.definition, event)) {
      return Effect.as(report(event, {
        reason: "UnknownId"
      }, "ChatInteraction: no handler for this id"), fallback(event));
    }
    if (Option.isNone(decodeEvent(entry.definition, event))) {
      return Effect.as(report(event, {
        reason: "InvalidValue"
      }, "ChatInteraction: the value no longer decodes"), fallback(event));
    }
    return entry.handle(event);
  });
  const registry = Registry.of({
    register: registered => Effect.suspend(() => {
      const ids = new Set();
      for (const entry of registered) {
        const id = entry.definition.id;
        if (entries.has(id) || ids.has(id)) {
          return Effect.die(new Error("ChatInteraction: the id \"" + id + "\" is already registered"));
        }
        ids.add(id);
      }
      for (const entry of registered) entries.set(entry.definition.id, entry);
      return Effect.void;
    }),
    get: id => Effect.sync(() => entries.get(id))
  });
  const handler = Handler.of({
    click: event => route(event),
    submit: event => route(event),
    command: event => route(event),
    refused: (event, error) => report(event, {
      reason: "ReplyRefused",
      error
    }, "ChatInteraction: the reply was not carried out").pipe(Effect.annotateLogs("chat.error", error.message))
  });
  return Context.make(Handler, handler).pipe(Context.add(Registry, registry));
}));
//# sourceMappingURL=ChatInteraction.js.map