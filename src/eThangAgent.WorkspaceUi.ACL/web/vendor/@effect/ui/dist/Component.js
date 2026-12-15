import * as Layer from "effect/Layer";
import * as Pipeable from "effect/Pipeable";
import * as Predicate from "effect/Predicate";
import * as Schema from "effect/Schema";
import * as Command from "./Command.js";
import * as child from "./internal/child.js";
import * as heads from "./internal/heads.js";
import { keeper } from "./internal/keptRun.js";
import * as layerRun from "./internal/layerRun.js";
import * as internalLazy from "./internal/lazy.js";
import * as internalNoop from "./internal/noop.js";
import { failed, layer as owned } from "./internal/partsRun.js";
import * as queryCore from "./internal/queryCore.js";
import * as sharedReads from "./internal/shared.js";
import * as sharedRun from "./internal/sharedRun.js";
import * as subscriptionCore from "./internal/subscriptions.js";
import * as UiStruct from "./UiStruct.js";
import * as View from "./View.js";
/**
 * Identifies a component.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const TypeId = "~@effect/ui/Component";
/**
 * Identifies `Component.noop`.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const NoopTypeId = "~@effect/ui/Component/Noop";
/**
 * Identifies the `Component.Noop` Schema.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const NoopSchemaTypeId = "~@effect/ui/Component/NoopSchema";
/**
 * Schema for `Component.noop`.
 *
 * @stability experimental
 * @category schemas
 * @since 0.1.0
 */
export const Noop = internalNoop.noopSchema;
/**
 * The message value that sends nothing.
 *
 * **When to use**
 *
 * Use as the result of a Command body, a `Command.map` mapper, a
 * `Command.match` branch or an `onMount` Effect when there's nothing to tell
 * the component, instead of adding a no-op variant to its Message. `Command.asNoop` is
 * shorthand for `Command.as(Component.noop)`.
 *
 * **Details**
 *
 * A frozen object whose only property is its type id. The runtime recognises
 * it with `Component.isNoop`, by the type id and not by identity, so two
 * copies of `effect` in one bundle agree on it. When the final result of a
 * Command run, after every mapper, or of a mount is `Component.noop`, the
 * runtime sends nothing and logs no `Update`, and `CommandEnded` records the
 * run as `silent`. `$.run` takes a Command whose result is the Message,
 * `Component.Noop` or a union of the two, so a component whose Message is
 * `Schema.Never` can run one.
 *
 * **Gotchas**
 *
 * It's a message value, not a Command: `$.run(Component.noop)` doesn't
 * compile. Test for it with `Component.isNoop`, never `===`: the runtime
 * doesn't compare by identity, and `!==` doesn't narrow a union. View
 * handlers keep `undefined` for "no message".
 *
 * **Example** (Silent on success, a message on failure)
 *
 * ```ts import.meta.vitest
 * import { Command, Component, UiSchema } from "@effect/ui"
 * import { Effect, Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ FailedDeleteKey: { reason: Schema.String } })
 *
 * const DeleteKey = Command.make("DeleteKey", { args: { key: Schema.String } }, ({ key }) =>
 *   (key === "" ? Effect.fail("empty key") : Effect.void).pipe(
 *     Effect.as(Component.noop),
 *     Effect.catch((reason) => Effect.succeed(Message.FailedDeleteKey({ reason })))
 *   ))
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const noop = internalNoop.noop;
/**
 * Tells whether a value is `Component.noop`, by its type id.
 *
 * **When to use**
 *
 * Use to narrow a result typed `A | Component.Noop`, such as in a mapper over
 * a Command that can be silent. `=== Component.noop` doesn't narrow the
 * other branch, and misses a copy of the value made by another copy of
 * `effect`.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isNoop = internalNoop.isNoop;
/**
 * Identifies a step.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const StepTypeId = "~@effect/ui/Component/Step";
/**
 * Identifies the requirement a reader or sender of shared state carries.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const SharedTypeId = "~@effect/ui/Component/Shared";
/**
 * Creates an owner identity from its name, shared-value schema and optional
 * message and report schemas. `receives` selects the accepted message tags.
 *
 * Keep the key in a separate module so readers can import it without
 * bundling the owner component. The owner adopts it through `shares.key`;
 * its name, shared value, received messages and collected reports must
 * match the key's types. Also supply the owner's `shares.schema`.
 *
 * `reports` supplies the reader's `report` type but is not stored at runtime.
 * In a story, required reads of a key need `.shared(Key, value)` because
 * the key has no owner implementation to initialize.
 *
 * **Example** (An owner and an optional reader joined by a key)
 *
 * ```ts import.meta.vitest
 * import { Component, UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const BarMessage = UiSchema.TaggedEnum({ Pinged: {} })
 *
 * // Put the key in a separate module that readers and Bar both import.
 * const BarKey = Component.sharedKey({
 *   name: "Bar",
 *   schema: Schema.Boolean,
 *   message: BarMessage,
 *   receives: ["Pinged"]
 * })
 *
 * export const Bar = Component.define({
 *   name: "Bar",
 *   model: Schema.Boolean,
 *   message: BarMessage,
 *   shares: { key: BarKey, value: ({ model }) => model, schema: Schema.Boolean, receives: ["Pinged"] }
 * }).make({ init: () => false, update: () => true })
 *
 * export const Item = Component.define({
 *   name: "Item",
 *   model: Schema.Null,
 *   message: UiSchema.TaggedEnum({ Clicked: {} }),
 *   reads: { bar: { owner: BarKey, optional: true } }
 * }).make({
 *   init: () => null,
 *   update: ($) => $.send(BarKey, BarMessage.Pinged()),
 *   view: (h) => h.el("span", h.reads.bar === true ? "pinged" : "idle")
 * })
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const sharedKey = options => ({
  name: options.name,
  sharesSchema: options.schema,
  receives: receivesOf(options.message, options.receives ?? [])
});
const StepProto = {
  [StepTypeId]: StepTypeId,
  pipe() {
    return Pipeable.pipeArguments(this, arguments);
  },
  set(model) {
    return stepWith(this, {
      model
    });
  },
  evolve(fields) {
    return stepWith(this, {
      model: UiStruct.evolve(this.model, fields)
    });
  },
  run(...commands) {
    return stepWith(this, {
      commands: [...this.commands, ...commands]
    });
  },
  emit(...emitted) {
    return stepWith(this, {
      emitted: [...this.emitted, ...emitted]
    });
  },
  loadMore(name) {
    return stepWith(this, {
      lists: [...this.lists, {
        name,
        op: "loadMore"
      }]
    });
  },
  reset(name) {
    return stepWith(this, {
      lists: [...this.lists, {
        name,
        op: "reset"
      }]
    });
  },
  send(owner, message) {
    return stepWith(this, {
      sends: [...this.sends, {
        owner,
        message
      }]
    });
  },
  viewTransition(types = []) {
    return stepWith(this, {
      viewTransitionTypes: mergeTypes(this.viewTransitionTypes, types)
    });
  }
};
const mergeTypes = (a, b) => a === undefined ? b : b === undefined ? a : [...new Set([...a, ...b])];
const makeStep = (model, commands, emitted, lists, sends, viewTransitionTypes) => Object.assign(Object.create(StepProto), {
  model,
  commands,
  emitted,
  lists,
  sends,
  viewTransitionTypes
});
const stepWith = (step, change) => Object.assign(makeStep(step.model, step.commands, step.emitted, step.lists, step.sends, step.viewTransitionTypes), change);
const UpdateProto = {
  ...StepProto,
  send(target, message) {
    return StepProto.send.call(this, target === "self" ? this["~self"] : target, message);
  },
  combine(...updates) {
    const msg = this["~message"];
    let model = this.model;
    const commands = [...this.commands];
    const emitted = [...this.emitted];
    const lists = [...this.lists];
    const sends = [...this.sends];
    let viewTransitionTypes = this.viewTransitionTypes;
    for (const update of updates) {
      const next = toNext(update(makeUpdate(model, this.props, this.queries, this.reads, msg, this["~self"], this.collected), msg));
      model = next.model;
      commands.push(...next.commands);
      emitted.push(...next.events);
      if (next.lists !== undefined) lists.push(...next.lists);
      if (next.sends !== undefined) sends.push(...next.sends);
      viewTransitionTypes = mergeTypes(viewTransitionTypes, next.viewTransition);
    }
    return makeStep(model, commands, emitted, lists, sends, viewTransitionTypes);
  }
};
// `$` holds the message being handled, for `combine`.
const makeUpdate = (model, props, queries, reads, message, self, collected) => Object.assign(Object.create(UpdateProto), {
  model,
  commands: noEffects,
  emitted: noEffects,
  lists: noEffects,
  sends: noEffects,
  viewTransitionTypes: undefined,
  props,
  queries,
  reads,
  collected,
  "~message": message,
  "~self": self
});
const toUpdateFn = update => typeof update === "function" ? update : ($, msg) => update[msg._tag]($, msg);
const initSet = model => makeStep(model, noEffects, noEffects, noEffects, noEffects, undefined);
const makeInit = props => ({
  props,
  set: initSet
});
// The effects of an `init` or `update` that returned a bare Model: shared, and frozen, since `init` hands
// them to its caller.
const noEffects = /*#__PURE__*/Object.freeze([]);
/**
 * Returns `true` if `u` is a step.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isStep = u => Predicate.hasProperty(u, StepTypeId);
const toNext = result => isStep(result) ? {
  model: result.model,
  commands: result.commands,
  events: result.emitted,
  lists: result.lists,
  sends: result.sends,
  viewTransition: result.viewTransitionTypes
} : {
  model: result,
  commands: noEffects,
  events: noEffects
};
/**
 * The type id of a headless component.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const HeadlessTypeId = "~@effect/ui/Component/Headless";
/**
 * The type id of what `p.child` returns.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const ComposedTypeId = child.ComposedTypeId;
/**
 * Returns `true` if `u` is a component.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isComponent = u => Predicate.hasProperty(u, TypeId);
// A component is a function, so the prototypes keep `call`, `apply` and `bind`.
const Proto = /*#__PURE__*/Object.assign(/*#__PURE__*/Object.create(Function.prototype), {
  [TypeId]: {
    _Props: _ => _,
    _Events: _ => _,
    _R: _ => _,
    _Sl: _ => _
  },
  pipe() {
    return Pipeable.pipeArguments(this, arguments);
  },
  "~sync"(inst, next, seq) {
    if (this["~queries"] !== undefined) {
      queryCore.loaded.run.sync(inst, next);
    } else if (this.subscriptions !== undefined) {
      subscriptionCore.loaded?.(inst);
    }
    if (sharing(this) || next?.sends?.length) {
      sharedRun.sync(inst, next, seq);
    }
  },
  "~first"(inst) {
    if (sharing(this)) sharedRun.first(inst);
    if (this["~queries"] !== undefined) {
      queryCore.loaded.run.first(inst);
    }
    if (this.head !== undefined) heads.loaded?.(inst);
    if (this.elements?.head !== undefined) heads.trackFold(inst);
  },
  "~kept": keeper
});
const sharing = ({
  definition
}) => definition.shares !== undefined || definition.reads !== undefined;
const HeadlessProto = /*#__PURE__*/Object.assign(/*#__PURE__*/Object.create(Function.prototype), {
  [HeadlessTypeId]: {
    _Props: _ => _,
    _Events: _ => _,
    _Parts: _ => _,
    _R: _ => _,
    _Rcv: _ => _,
    _Sh: _ => _,
    _SV: _ => _,
    _Rp: _ => _
  },
  pipe: Proto.pipe,
  "~sync": Proto["~sync"],
  // Only a headless component shares state.
  "~render": sharedRun.rendered,
  "~first": Proto["~first"],
  "~kept": keeper,
  "~owned": owned,
  "~content"(model, props, running, queries, _, shared, inst) {
    return View.toNode(child.expand(this.parts(model, props, {
      owner: inst,
      running,
      queries,
      shared,
      collected: inst.owning?.collected
    }), inst.at.v.view, failed));
  }
});
// A callable component: calling it declares a child of it. The function's own
// `name` is left alone. Its fields are defined, not assigned: a function given
// more than 15 properties by assignment, or a new `name`, switches to slow,
// dictionary-mode properties, and the runtime reads them on every instance.
const makeComponent = (proto, fields) => {
  const keeps = proto === Proto;
  const component = (h, options) => child.make(component, options, keeps ? h["~alive"] : undefined);
  Object.setPrototypeOf(component, proto);
  for (const key of Object.keys(fields)) {
    Object.defineProperty(component, key, {
      value: fields[key],
      enumerable: true,
      writable: true,
      configurable: true
    });
  }
  return component;
};
/**
 * Whether a value is a headless component.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isHeadless = u => Predicate.hasProperty(u, HeadlessTypeId);
/**
 * Defines a component, in two steps. `define` takes the name, the Schemas,
 * `queries` and `elements`, and `make` on the definition it returns takes
 * `init`, `update`, `view`, `subscriptions` and `head`.
 *
 * **Details**
 *
 * The first step holds what nothing is inferred from, so update functions
 * and views written outside the component are typed against the definition.
 * Typing them against `typeof` the component would be circular, because the
 * component's requirements are read off what `update` returns. `queries`
 * types `$.queries` and `h.queries`, and `elements` the tags on `h`, so both
 * belong to the first step. A definition is named with a `Def` suffix and
 * usually stays unexported. A component written in one piece chains the two
 * steps.
 *
 * `init` and `update` get `$` first, a step holding the current Model and
 * props, and `update` the message after it. `view` gets `h` first, bound to
 * the component's message type and carrying the props, with the component's
 * element vocabulary mixed in, and the Model after it. A view that
 * reads only props takes `h` alone. The whole return type of `init`, `update`
 * and `view` is inferred and `R` is read off it, so `R` covers every branch,
 * including conditional views. Framework services such as `Scope` are never
 * part of `R`.
 *
 * The component keeps what `define` returned as its `definition`, so the
 * `name` option is read back as `Component.definition.name`. Paths, messages
 * and the message log use it. A component is a function, so its own `name`
 * is the function's and doesn't carry it.
 *
 * `props` and `events` are optional. `subscriptions`, `head` and a query's
 * `args` each get one object: `{ model, props, queries }`. `subscriptions`
 * returns keyed Streams run while their key is listed, and falsy entries are
 * skipped. Two entries with one key fail the instance. `elements` supplies
 * an element vocabulary for this component; without it, `h` is host-neutral
 * (`el` and `text`). For HTML or OpenTUI components, prefer `Html.component`
 * or `OpenTui.component`.
 *
 * `queries` declares the queries the component shows, by name. Each entry is
 * `{ query: Q, args }` for one query, a list of pages when `Q` is a
 * `Query.InfiniteService`, or `{ queryMany: Q, args }` for one query at many
 * args. `args` gets the Model, the props and the other queries' results,
 * and returns the query's args, `undefined` to disable it, or for
 * `queryMany` an array of args. The runtime watches each query at those args
 * and keeps what it last returned as the query's result, beside the Model:
 * the Model plus the results is an instance's state. A result that changes
 * re-renders the instance. `h.queries`, `$.queries` in `update`, and
 * `queries` in `head` and `subscriptions` open the results, by
 * query name. Each query is added to `R`.
 *
 * An entry's `debounce` delays a fetch for changed args by a
 * `Duration.Input` on the Clock. Only a fetch waits: the first args at
 * mount, the server render, args whose cache entry is fresh or already being
 * fetched, and a change to `undefined` go through at once. Args that change
 * again restart the wait. A `queryMany` query's new keys wait each on their
 * own.
 *
 * When an entry's args change, the old args' fetch is interrupted unless
 * another watch, even one starting in the same update, a `get` or a prefetch
 * still needs it. A fetch in flight at unmount runs on and fills the cache.
 *
 * When an enabled `query` entry's args change, it keeps the last Success
 * with `waiting: true` until the new args have a result, including during
 * `debounce`. `$.queries`, `head` and `subscriptions` see the same result.
 * A kept infinite list reports `more: Loading`. Without a stored Success,
 * the result is `Initial`, waiting. A disabled query is `Initial`, not
 * waiting. Set `dropPrevious: true` on the entry to show `Initial` instead
 * when old results would mislead.
 *
 * An entry's `onChange` returns a message for `update`, or `undefined` to
 * skip dispatch without calling `update` or logging an `Update`. The callback
 * runs when a result is written, not when the args alone change. A `query`
 * entry's callback gets its result as `h.queries` opens it; a `queryMany`
 * entry's callback gets its entries
 * and the keys whose result changed. The result is written first, and the
 * message's `update` sees it in `$.queries`.
 *
 * An entry's `restore: false` keeps its result out of history, for a large
 * result such as a table. On Back the query reads the cache or fetches, as on
 * a fresh mount, so its `onChange` runs again. Server page state still holds
 * the result, and so can history if the user leaves before hydration decodes it.
 *
 * `head` returns the instance's head entries, typed by the component's
 * vocabulary: `Head.title`, `Head.titleTemplate` and `Head.reduce` on any
 * vocabulary, and `HtmlHead`'s on `Html`. It's a pure function of the
 * Model, the props and the queries' results, like a view. On every flush that
 * changed a view, the runtime folds the head of the placed tree, a child's
 * `fallback` content included, with the root vocabulary's merge (see
 * `Head`). A `Head.reduce` or `HtmlHead.reduce` entry maps the folded
 * head of the instance and everything its view placed: a layout derives an
 * `og:title` from the title that won, say. The root's result is final.
 *
 * `update` is a function over the whole message type, or a record with a
 * function for every `_tag` of the message, which gets a `$` for that tag's
 * member and the member. The record has no default key, so a component that wants a
 * catch-all uses the function form. `Def.update(tag, f)` is a slice for one
 * tag, and `Def.update(f)` or `Def.update(record)` an update function over the
 * whole message type.
 * `$.combine` runs update functions one after another. `Def.view(f)` is a
 * view, and `Def.fragment(f)` a view fragment that takes `h` and any other
 * arguments, such as a row.
 *
 * `slots` names the places a parent can fill with markup. The parent passes
 * `slots: { name: content }` when it declares the child, written with its own
 * `h`, and the view places each one with `h.slots.<name>`, once per render.
 * The content belongs to the parent: its handlers send the parent's
 * messages, its children's events and failures map to them, and it
 * resolves services where the parent declared the child. A parent's re-render patches only the content,
 * without running the child's view. Content the view doesn't place is not
 * mounted, and a slot placed again starts over. A definition with slots
 * finishes with `view`, not `parts`.
 *
 * **Gotchas**
 *
 * An instance whose `model` Schema, or a query's success, error or args
 * Schema, holds a `Schema.Redacted` anywhere never has its state written as
 * JSON. The server defers it and its subtree to the client, and logs a
 * warning once per component, and the Router keeps no history entry for it.
 * Keep a secret in a leaf component, or in a service, so the rest of the
 * page still hydrates and restores. When only history is the concern, clear
 * the field with `restore` instead: the server still sends it.
 *
 * **Example** (A counter)
 *
 * ```ts import.meta.vitest
 * import { Component, UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const CounterMessage = UiSchema.TaggedEnum({ ClickedIncrement: {}, ClickedDecrement: {} })
 *
 * const Counter = Component.define({
 *   name: "Counter",
 *   props: Schema.Struct({ initial: Schema.Number }),
 *   model: Schema.Struct({ count: Schema.Number }),
 *   message: CounterMessage
 * }).make({
 *   init: ($) => ({ count: $.props.initial }),
 *   update: ($, message) =>
 *     CounterMessage.match(message, {
 *       ClickedIncrement: () => ({ count: $.model.count + 1 }),
 *       ClickedDecrement: () => ({ count: $.model.count - 1 })
 *     }),
 *   view: (h, model) =>
 *     h.el(
 *       "div",
 *       h.el("button").on("click", CounterMessage.ClickedDecrement()).children("-"),
 *       h.el("span", String(model.count)),
 *       h.el("button").on("click", CounterMessage.ClickedIncrement()).children("+")
 *     )
 * })
 * ```
 *
 * **Example** (A page that loads its user, and the user's team)
 *
 * ```ts import.meta.vitest
 * import { Component, Query } from "@effect/ui"
 * import { Schema } from "effect"
 * import { AsyncResult } from "effect/reactivity"
 *
 * class GetUser extends Query.Service<GetUser>()("GetUser", {
 *   args: { id: Schema.String },
 *   success: Schema.Struct({ name: Schema.String, teamId: Schema.String }),
 *   error: Schema.Never,
 *   staleTime: "1 minute"
 * }) {}
 *
 * class GetTeam extends Query.Service<GetTeam>()("GetTeam", {
 *   args: { id: Schema.String },
 *   success: Schema.Struct({ title: Schema.String }),
 *   error: Schema.Never,
 *   staleTime: "1 minute"
 * }) {}
 *
 * const UserPage = Component.define({
 *   name: "UserPage",
 *   props: Schema.Struct({ id: Schema.String }),
 *   model: Schema.Struct({}),
 *   message: Schema.Never,
 *   queries: {
 *     user: { query: GetUser, args: ({ props }) => ({ id: props.id }) },
 *     // Disabled until the user has loaded.
 *     team: {
 *       query: GetTeam,
 *       args: ({ queries }) =>
 *         AsyncResult.isSuccess(queries.user) ? { id: queries.user.value.teamId } : undefined
 *     }
 *   }
 * }).make({
 *   init: () => ({}),
 *   update: ($) => $.model,
 *   view: (h) =>
 *     AsyncResult.match(h.queries.user, {
 *       onInitial: () => h.el("p", "Loading…"),
 *       onFailure: () => h.el("p", "No such user"),
 *       onSuccess: ({ value }) =>
 *         h.el("p", value.name, AsyncResult.isSuccess(h.queries.team) ? ` of ${h.queries.team.value.title}` : "")
 *     })
 * })
 * ```
 *
 * **Example** (A note page whose update is split into slices)
 *
 * ```ts import.meta.vitest
 * import { Component, UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const NotePageMessage = UiSchema.TaggedEnum({ UpdatedBody: { body: Schema.String }, ClickedSave: {} })
 *
 * const NotePageDef = Component.define({
 *   name: "NotePage",
 *   model: Schema.Struct({ body: Schema.String, edits: Schema.Number, error: Schema.NullOr(Schema.String) }),
 *   message: NotePageMessage
 * })
 *
 * // Over the whole message type, so `$.combine` takes them.
 * const touch = NotePageDef.update(($) => $.evolve({ edits: (edits) => edits + 1 }))
 * const validate = NotePageDef.update(($) => $.evolve({ error: $.model.body === "" ? "Empty" : null }))
 *
 * // `msg` is the UpdatedBody message.
 * const handleUpdatedBody = NotePageDef.update("UpdatedBody", ($, msg) =>
 *   $.combine(($) => $.evolve({ body: msg.body }), touch))
 *
 * // `h` first, then any other arguments.
 * const counter = NotePageDef.fragment((h, edits: number) => h.el("small", `${edits} edits`))
 *
 * const noteView = NotePageDef.view((h, model) => h.el("div", h.el("p", model.body), counter(h, model.edits)))
 *
 * export const NotePage = NotePageDef.make({
 *   init: () => ({ body: "", edits: 0, error: null }),
 *   update: {
 *     UpdatedBody: handleUpdatedBody,
 *     ClickedSave: ($) => $.combine(validate)
 *   },
 *   view: noteView
 * })
 * ```
 *
 * **Example** (A card whose title and body its parent fills)
 *
 * ```ts import.meta.vitest
 * import { Component } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const Card = Component.define({
 *   name: "Card",
 *   model: Schema.Boolean,
 *   message: Schema.Literal("ClickedToggle"),
 *   slots: ["title", "body"]
 * }).make({
 *   init: () => true,
 *   update: ($) => !$.model,
 *   view: (h, open) =>
 *     h.el("section", h.el("h2", h.slots.title), h.el("button").on("click", "ClickedToggle"), open && h.slots.body)
 * })
 *
 * export const Page = Component.define({
 *   name: "Page",
 *   model: Schema.Number,
 *   message: Schema.Literal("ClickedLike")
 * }).make({
 *   init: () => 0,
 *   update: ($) => $.model + 1,
 *   // The button is the page's, so a click sends the page's `ClickedLike`.
 *   view: (h, likes) =>
 *     Card(h, {
 *       key: "card",
 *       slots: { title: "Likes", body: h.el("button").on("click", "ClickedLike").children(`${likes} likes`) }
 *     })
 * })
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const define = options => {
  const shares = options.shares;
  const definition = {
    name: options.name,
    props: options.props ?? Schema.Struct({}),
    model: options.model,
    message: options.message,
    events: options.events ?? Schema.Never,
    receives: receivesOf(options.message, typeof shares === "object" ? shares.receives ?? [] : []),
    queries: options.queries,
    elements: options.elements,
    slots: options.slots ?? [],
    reads: options.reads,
    shares: typeof shares === "function" ? shares : shares?.value,
    sharesSchema: typeof shares === "function" ? undefined : shares?.schema,
    collects: shares !== undefined && typeof shares !== "function" && "collects" in shares ? shares.collects : undefined,
    sharedKey: shares?.key,
    restore: options.restore,
    init: init => init,
    // A slice is the function given, with `$` bound to the message it's called with.
    update: (...args) => {
      const update = toUpdateFn(args[args.length - 1]);
      return ($, msg) => update(makeUpdate($.model, $.props, $.queries, $.reads, msg, $["~self"], $.collected), msg);
    },
    subscriptions: subscriptions => subscriptions,
    view: view => view,
    fragment: fragment => fragment,
    logic: logic => {
      const component = finish(definition, {
        ...logic,
        view: empty
      });
      Object.defineProperty(component, "~logic", {
        value: logic
      });
      return component;
    },
    // The type of `reads` names the component in each `"self"` entry. The value keeps `"self"`, which `finish`
    // resolves once the component exists.
    make: rest => finish(definition, rest)
  };
  sharedReads.check(definition);
  return definition;
};
/**
 * Binds an element vocabulary into a component constructor, as
 * `Html.component` and `OpenTui.component` do. Each call is
 * `Component.define({ ...options, elements })`.
 *
 * **Example** (A host's component constructor)
 *
 * ```ts import.meta.vitest
 * import { Component } from "@effect/ui"
 * import { Html } from "@effect/ui/html"
 *
 * export const component: Component.Define<Html.Elements> = Component.withElements(Html.vocabulary)
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const withElements = elements => (options, extra) => options["~logic"] === undefined
// Forwarded `options` infer `SR` and `SK` as the whole intersections they're checked by, hence the casts.
? define({
  ...options,
  elements
}) : {
  make: rest => host(options, extra ?? {}, elements, rest)
};
const empty = () => View.text("");
// A Class has `fields` but no `Objects` AST, and a Record the reverse: only a Struct has both.
const isStruct = schema => schema.ast._tag === "Objects" && "fields" in schema;
const both = (a, b) => a && b ? $ => a($).concat(b($)) : a ?? b;
const merge = (logic, host) => {
  const both = logic.mapFields(fields => ({
    ...fields,
    ...host.fields
  }), {
    unsafePreserveChecks: true
  });
  return host.ast.checks ? both.check(...host.ast.checks) : both;
};
// A logic finished by a host: the logic's pieces run first, and the host's add to them.
const host = (logic, {
  message,
  model
}, elements, rest) => {
  const definition = logic.definition;
  const shared = logic["~logic"];
  const own = rest.update;
  // Reflect.ownKeys, so a symbol field counts too.
  const keys = model ? Reflect.ownKeys(model.fields) : [];
  const fields = keys.length > 0;
  if (fields && !(isStruct(definition.model) && isStruct(model))) {
    throw new Error(`${definition.name}: a host's Model fields need a Schema.Struct Model`);
  }
  // Restore only host fields from `source`, leaving dropped shared fields absent.
  // Preserve `next` by reference when no host field changed.
  const keep = (source, next) => {
    let out = next;
    for (const key of keys) {
      const has = Object.hasOwn(source, key);
      if (!Object.is(out[key], source[key]) || Object.hasOwn(out, key) !== has) {
        if (out === next) out = {
          ...next
        };
        if (has) out[key] = source[key];else delete out[key];
      }
    }
    return out;
  };
  const sharedUpdate = toUpdateFn(shared.update);
  const kept = fields ? ($, msg) => {
    const next = sharedUpdate($, msg);
    if (!isStep(next)) return keep($.model, next);
    const model = keep($.model, next.model);
    return model === next.model ? next : next.set(model);
  } : sharedUpdate;
  // The logic sees every message its Schema accepts first, even one the host's Schema accepts too.
  const isShared = message && Schema.is(definition.message);
  const init = rest.init;
  const restore = definition.restore;
  return finish({
    ...definition,
    elements,
    message: message ? Schema.Union([definition.message, message]) : definition.message,
    model: fields ? merge(definition.model, model) : definition.model,
    restore: fields && restore ? (model, props) => keep(model, restore(model, props)) : restore
  }, {
    init: init ? $ => {
      const a = toNext(shared.init($));
      const b = toNext(init($));
      return makeStep(keep(b.model, a.model), [...a.commands, ...b.commands], [...a.events, ...b.events], noEffects, noEffects, undefined);
    } : shared.init,
    update: ($, msg) => {
      // An own entry, so a tag such as "toString" doesn't find an inherited method.
      const after = typeof own === "function" ? own : own && Object.hasOwn(own, msg?._tag) ? own[msg._tag] : undefined;
      return !after ? kept($, msg) : isShared && !isShared(msg) ? after($, msg) : $.combine(kept, after);
    },
    view: rest.view,
    subscriptions: both(shared.subscriptions, rest.subscriptions),
    head: both(shared.head, rest.head)
  });
};
// The cases of `message` with one of `tags`, or `Schema.Never` without any.
const receivesOf = (message, tags) => tags.length === 0 ? Schema.Never : message.check(Schema.makeFilter(msg => Predicate.hasProperty(msg, "_tag") && tags.includes(msg._tag), {
  expected: `a message with one of the tags ${tags.join(", ")}`
}));
/**
 * Binds `queries` through `Query`, which an app with a query has loaded. Without it nothing in the
 * record can be a query: an empty record binds nothing, and any other fails `Query`'s first check.
 */
const bindQueries = (component, queries) => {
  if (queries === undefined) return undefined;
  if (queryCore.loaded !== undefined) {
    return queryCore.loaded.bind(component, queries);
  }
  if (typeof queries === "object" && queries !== null && Object.keys(queries).length === 0) return undefined;
  throw new Error(`${component}: queries must be a record of { query, args } or { queryMany, args } entries.`);
};
const finish = (definition, options) => {
  const bound = bindQueries(definition.name, definition.queries);
  const open = (model, props, results) => bound === undefined ? {} : bound.context(model, props, results).queries;
  const updateFn = toUpdateFn(options.update);
  const subscriptions = options.subscriptions;
  const head = options.head;
  const elements = definition.elements;
  const view = options.view;
  const parts = options.parts ?? (view === undefined ? () => ({}) : undefined);
  if (parts !== undefined && definition.slots.length > 0) {
    throw new Error(`${definition.name} declares slots, so it needs a view to place them and can't take parts`);
  }
  // Made once, so a slot forwarded as another's content is the same value on every render.
  const outlets = {};
  for (const name of definition.slots) outlets[name] = {
    _tag: "Outlet",
    name
  };
  if (definition.shares !== undefined && view !== undefined) {
    throw new Error(`${definition.name}: only a headless component can share state, so finish it without view`);
  }
  // Read once the component exists, since an entry for `"self"` names it.
  let reads = [];
  let unsupplied = {};
  const component = makeComponent(view === undefined ? HeadlessProto : Proto, {
    definition,
    props: definition.props,
    model: definition.model,
    message: definition.message,
    events: definition.events,
    receives: definition.receives,
    init: props => toNext(options.init(makeInit(props))),
    update: (model, msg, props, results, shared, collected) => toNext(updateFn(makeUpdate(model, props, open(model, props, results), shared === undefined ? unsupplied : typeof shared === "function" ? sharedReads.values(definition.name, reads, shared) : shared, msg, component, definition.collects === undefined ? undefined : collected ?? sharedReads.noReports), msg)),
    view: view === undefined ? undefined : View.readsPathLazily((model, props, running, results, path, shared, lazy) => {
      const h = View.makeHelper(props, elements, running, path ?? "/" + definition.name, lazy);
      if (definition.slots.length > 0) h.slots = outlets;
      if (bound !== undefined) {
        const context = bound.context(model, props, results);
        h.queries = context.queries;
        h.patched = context.patched;
      }
      if (reads.length > 0) {
        h.reads = sharedReads.values(definition.name, reads, shared);
      }
      const lazies = lazy?.lazy;
      lazies?.begin();
      try {
        const node = View.toNode(view(h, model));
        lazies?.end();
        return node;
      } catch (error) {
        // What a render that threw built isn't given again.
        if (lazy !== undefined) {
          lazy.lazy = undefined;
        }
        throw error;
      }
    }),
    parts: parts === undefined ? undefined : (model, props, context) => {
      const owner = context.owner;
      const p = {
        props,
        isRunning: (command, group) => context.running === undefined ? false : context.running(Command.nameOf(command), Command.groupKeyOf(command, group)),
        id: (name, key) => View.idOf(owner.path, name, key),
        part: (...args) => typeof args[0] === "function" ? View.makePart(owner, undefined, args[0]) : View.makePart(owner, typeof args[0] === "string" ? [args[0]] : args[0], args[1]),
        child: (component, options) => child.compose(owner, component, options)
      };
      if (bound !== undefined) {
        const opened = bound.context(model, props, context.queries);
        p.queries = opened.queries;
        p.patched = opened.patched;
      }
      if (reads.length > 0) {
        p.reads = sharedReads.values(definition.name, reads, context.shared);
      }
      if (definition.collects !== undefined) {
        p.collected = context.collected ?? sharedReads.noReports;
      }
      return parts(p, model);
    },
    subscriptions: subscriptions === undefined ? undefined : (model, props, results) => subscriptions({
      model,
      props,
      queries: open(model, props, results)
    }).filter(entry => !!entry),
    head: head === undefined ? undefined : (model, props, results) => head({
      model,
      props,
      queries: open(model, props, results)
    }),
    elements,
    layer: undefined,
    layerKeys: undefined,
    layerFailure: undefined,
    sharedLayer: undefined,
    layerOnServer: true,
    "~queries": bound
  });
  reads = sharedReads.readsOf(definition, component);
  unsupplied = sharedReads.unsupplied(definition.name, reads);
  return component;
};
const isKeyed = u => typeof u === "object" && u !== null && !Array.isArray(u) && !Layer.isLayer(u) && "key" in u;
const mergeAll = Layer.mergeAll;
const toLayer = layers => Array.isArray(layers) ? mergeAll(...layers) : layers;
/**
 * Provides services to a component and everything below it, like
 * `Effect.provide`.
 *
 * **When to use**
 *
 * Use to give a component its Command Layers and feature implementations where
 * the context they need lives: the page, the feature or the app. A test
 * provides fakes the same way.
 *
 * **Details**
 *
 * It returns the same component, with `R` changed to `Exclude<R, ROut> | RIn`.
 * A Layer passed as a value is built once per Env plus Layer identity,
 * reference-counted, and shared between the instances that resolve from it;
 * `{ local: true }` or a function of props builds once per instance, at mount.
 * A memoised Layer inside a shared one is built once per Env too: every
 * provide that resolves from that Env, or from an Env below it, gets the same
 * instance, and the last of them to unmount closes it. Provides in sibling
 * Envs build their own, so a service built for one never sees the other's
 * dependencies. As with nested `Effect.provide`, a provide reuses what an Env
 * above it built even where an Env between them provides a different
 * dependency; `Layer.fresh` builds it again. A stateful service belongs to
 * the component that owns its lifetime, usually the root: provide it there,
 * and the provides below that name it get that instance.
 * An array of Layers is merged once with `Layer.mergeAll`, so the elements
 * don't see each other. Nothing is rebuilt when props change: re-key instead.
 * Nested provides let the inner one win, and the inner one can use the outer
 * one's services.
 *
 * A keyed provide, `{ key, layer }`, selects the Layer again whenever the key
 * changes, and a key change remounts everything below the component. `key`
 * reads props and the Model, and `layer` gets only the key: anything the Layer
 * needs goes in the key. The key is read once per flush, before the view of an
 * instance whose Model or props changed, and compared with `Equal.equals`, so
 * an update that leaves it equal calls nothing and builds nothing. On a change
 * the component keeps its Model. Its in-flight Commands are interrupted, its
 * Subscriptions and queries restart, and its query results go back to their
 * initial value. The Commands issued in the flush that changed the key run
 * against the new services. The previous selection is released once the new
 * one has built, and a selection still building is interrupted.
 *
 * A key change doesn't clear the query cache. A cache entry is a query and its
 * args, whichever selection fetched it, so a query whose args are unchanged gets
 * the entry fetched under the old selection until its `staleTime` passes. A
 * query whose data depends on the selection takes the selection in its args.
 *
 * A failed build goes to `onFailure` or fails the instance, as at mount, with
 * no fallback to the previous selection. The Commands waiting for that build
 * are interrupted. A later key change builds again; an unchanged key doesn't
 * retry. Until then, a newly issued Command runs against the parent's
 * services, as after a failure at mount, so one that needs a selected service
 * fails the instance. Every Subscription and query on the instance waits for
 * the next selection, those that use only the parent's services included: work
 * that must keep running goes on a component above the provide.
 *
 * A keyed provide builds per instance and turns off sharing for every provide
 * on the component: share between instances with a `LayerMap`. On the server
 * the key is read from `init`'s Model; the client reads it from the Model it
 * hydrates or restores.
 *
 * Builds run in the background: the component renders from `init` at once and
 * its Commands and Subscriptions wait for the Layer. `onFailure` is required
 * when a provided Layer can fail, and the curried form can't take it.
 *
 * On the server, provided Layers are built under the render's budget. A Layer
 * that is always asynchronous there, such as a live connection, takes
 * `{ server: false }`: the server never builds it and renders the component
 * like one whose Layer missed the budget, and the client builds the instance
 * fresh.
 *
 * **Example** (Sharing Command Layers across rows, and a per-instance store)
 *
 * ```ts import.meta.vitest
 * import { Command, Component, UiSchema } from "@effect/ui"
 * import { Context, Effect, Layer, Schema } from "effect"
 *
 * const RowMessage = UiSchema.TaggedEnum({ ClickedSave: {} })
 *
 * class SaveTodo extends Command.Service<SaveTodo>()(
 *   "todos/SaveTodo",
 *   { args: { id: Schema.String }, success: Schema.Void }
 * ) {
 *   static readonly layer = this.toLayer(() => Effect.void)
 * }
 *
 * class EditorStore extends Context.Service<EditorStore, { readonly draft: string }>()("EditorStore") {
 *   static readonly layer = Layer.succeed(EditorStore, { draft: "" })
 * }
 *
 * const Row = Component.define({
 *   name: "Row",
 *   props: Schema.Struct({ id: Schema.String }),
 *   model: Schema.Struct({}),
 *   message: RowMessage
 * }).make({
 *   init: () => ({}),
 *   update: ($, message) =>
 *     RowMessage.match(message, {
 *       ClickedSave: () => $.run(SaveTodo.make({ id: $.props.id }).pipe(Command.asNoop))
 *     }),
 *   view: (h) => h.el("li", h.props.id)
 * })
 *
 * const RowLive = Component.provide(Row, [SaveTodo.layer])            // shared per Env
 * const Editor = Component.provide(Row, EditorStore.layer, { local: true }) // per instance
 * ```
 *
 * **Example** (A room switcher selecting its services by a Model field)
 *
 * ```ts import.meta.vitest
 * import { Command, Component, UiSchema } from "@effect/ui"
 * import { Context, Effect, Layer, LayerMap, Schema } from "effect"
 *
 * class Chat extends Context.Service<Chat, { readonly room: string }>()("Chat") {}
 *
 * class Rooms extends LayerMap.Service<Rooms>()("Rooms", {
 *   lookup: (room: string) => Layer.succeed(Chat, { room })
 * }) {}
 *
 * const RoomMessage = UiSchema.TaggedEnum({
 *   SelectedRoom: { room: Schema.String },
 *   CompletedJoinRoom: { room: Schema.String }
 * })
 *
 * class JoinRoom extends Command.Service<JoinRoom>()(
 *   "rooms/JoinRoom",
 *   { args: {}, success: RoomMessage }
 * ) {
 *   static readonly layer = this.toLayer(
 *     Chat.useSync((chat) => () => Effect.succeed(RoomMessage.CompletedJoinRoom({ room: chat.room })))
 *   )
 * }
 *
 * const RoomView = Component.define({
 *   name: "RoomView",
 *   model: Schema.Struct({ room: Schema.String, joined: Schema.String }),
 *   message: RoomMessage
 * }).make({
 *   init: ($) => $.set({ room: "lobby", joined: "" }).run(JoinRoom.make()),
 *   update: ($, message) =>
 *     RoomMessage.match(message, {
 *       // Selects the new room's Layer: JoinRoom runs against it.
 *       SelectedRoom: ({ room }) => $.evolve({ room }).run(JoinRoom.make()),
 *       CompletedJoinRoom: ({ room }) => $.evolve({ joined: room })
 *     }),
 *   view: (h, model) => h.el("p", model.joined)
 * })
 *
 * // Requires `Rooms`, provided above, so the rooms outlive a switch.
 * const Room = Component.provide(RoomView, {
 *   key: (_, model) => model.room,
 *   layer: (room) => JoinRoom.layer.pipe(Layer.provideMerge(Rooms.get(room)))
 * })
 * ```
 *
 * @stability experimental
 * @category composition
 * @since 0.1.0
 */
export const provide = (...args) => {
  const go = (component, given, options) => {
    const innerKeys = component.layerKeys;
    let layer;
    let outer;
    let layerKeys = innerKeys;
    if (isKeyed(given)) {
      // The provides are built as one Layer, so their keys are read together: this one's goes after the inner ones'.
      const at = innerKeys?.length ?? 0;
      const select = given.layer;
      outer = (_, keys) => select(keys[at]);
      layerKeys = [...(innerKeys ?? []), given.key];
    } else if (typeof given === "function") {
      const factory = given;
      outer = props => factory(props);
    } else {
      // Arrays are merged once, here, so a shared Layer keeps one identity.
      const value = toLayer(given);
      layer = value;
      outer = () => value;
    }
    const inner = component.layer;
    // Nested: the handler closest to the component is kept.
    const layerFailure = component.layerFailure ?? options?.onFailure;
    // A Layer value is shared by every instance resolving from one Env, if everything inside is too.
    const sharedLayer = layer !== undefined && options?.local !== true && (inner === undefined || component.sharedLayer !== undefined) ? component.sharedLayer === undefined ? layer : Layer.provideMerge(component.sharedLayer, layer) : undefined;
    return makeComponent(Proto, {
      ...component,
      layer: inner === undefined ? outer : (props, keys) => Layer.provideMerge(inner(props, keys), outer(props, keys)),
      layerKeys,
      layerFailure,
      sharedLayer,
      // Nested provides are built as one Layer, so one opt-out keeps all of them off the server.
      layerOnServer: component.layerOnServer && options?.server !== false,
      boot: layerRun.boot,
      "~render": layerKeys === undefined ? undefined : layerRun.reselect
    });
  };
  // A component is an object with the type id; a Layer, an array, a function or a keyed selection means the curried form.
  const curried = !isComponent(args[0]);
  return curried ? component => go(component, args[0], args[1]) : go(args[0], args[1], args[2]);
};
/**
 * Identifies a lazy component.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const LazyTypeId = "~@effect/ui/Component/Lazy";
/**
 * Returns `true` if `u` is a lazy component.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isLazy = internalLazy.isLazy;
/**
 * Declares a component whose module is loaded the first time one of its
 * children is rendered, so a bundler such as Vite puts it in a chunk of its
 * own.
 *
 * **When to use**
 *
 * Use when most visits never show a page or a panel, so its code, and the
 * code only it imports, stays out of the initial load.
 *
 * **Details**
 *
 * `load` returns the component, usually from `import()`. The props,
 * events, slots and requirements are read from its type, which TypeScript
 * erases, so the module is imported only when `load` runs. Nothing else in
 * the app may import the module statically, or the bundler keeps it in the
 * importing chunk.
 *
 * `name` stands in for the component's name in its children's paths, since
 * the paths are needed before the module arrives. It's the name a `Scene`
 * error or a log entry shows for the child.
 *
 * The first child rendered starts the load, which happens once per app. Until
 * it ends, the child shows its `fallback`, passed `Initial`, and the
 * parent's other content renders as usual. A child rendered after the module
 * loaded mounts at once, with no fallback. A load that fails shows the
 * fallback's `Failure` branch, and the next child that mounts loads again.
 * `onFailure` hears a failure of the child, not of the load. `preload`
 * starts the load without rendering, and `TestHost.settle` waits for a load
 * in flight.
 *
 * A lazy component called with the `s` of `h.keepAlive` is kept alive from
 * its first placement. While its module loads, its fallback is kept with it.
 *
 * Provide the services that only the loaded component uses with
 * `Component.provide` inside its module, so their Layers go into its chunk.
 * Its requirements that the module doesn't provide surface in the parent's.
 *
 * **Gotchas**
 *
 * - `load` must resolve to a component that isn't headless. Any other
 *   value fails the load, as does a `load` that throws.
 * - The server waits for the load and renders the component. During
 *   hydration, a child the server rendered keeps its server nodes, with no
 *   listeners yet, while the module loads, then adopts them without showing
 *   the fallback. `root.adopted` waits for the load. A child kept with
 *   `h.keepAlive` shows its fallback instead, then builds new nodes.
 * - A browser may keep a failed chunk request in its module map and fail
 *   every later load of it without a request. Reloading the page recovers:
 *   Vite reports such a failure with the `vite:preloadError` event.
 *
 * **Example** (A page loaded on its first visit)
 *
 * ```ts
 * import { Component } from "@effect/ui"
 *
 * const SettingsPage = Component.lazy(
 *   "SettingsPage",
 *   () => import("./pages/SettingsPage.ts").then((module) => module.SettingsPage)
 * )
 *
 * // In the parent's view, called as the component would be:
 * // SettingsPage(h, {
 * //   props: { user },
 * //   onEmit: { Saved: () => AppMessage.SavedSettings() },
 * //   fallback: (result) => h.p.children(result._tag === "Failure" ? "Couldn't load settings." : "Loading…")
 * // })
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const lazy = (name, load) => internalLazy.make(name, load, keeper);
//# sourceMappingURL=Component.js.map