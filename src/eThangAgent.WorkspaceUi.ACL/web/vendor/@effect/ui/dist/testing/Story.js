import * as search from "../internal/explore.js";
import * as replay from "../internal/replay.js";
import * as cursor from "../internal/steps.js";
import * as engine from "../internal/story.js";
import * as runner from "../internal/storyCheck.js";
class StepsImpl extends cursor.Cursor {
  project(state) {
    return {
      ...cursor.baseRecord(state),
      model: state.model,
      results: state.results,
      queries: state.queries
    };
  }
  send(message) {
    return this.act("send", "message", state => engine.dispatch(state, typeof message === "function" ? message(state.model) : message));
  }
  get model() {
    return this.state.model;
  }
  get results() {
    return this.state.results;
  }
  get queries() {
    return this.state.queries();
  }
}
/**
 * Starts a story: `init` with `props`, as a cursor in a scope. The test
 * calls steps on the cursor and reads the record from it.
 *
 * **Details**
 *
 * When the scope closes with a success, the end check runs: it fails on
 * anything pending, kept or exempt included, on a query with no result
 * unless `keepPending` named it, and on any event or send not acknowledged.
 * When the scope closes with a failure the end check doesn't run, so a
 * failed test reports only its own failure. `it.effect` from
 * `@effect/vitest` provides the scope, which closes at the end of the test.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (component, props) => cursor.scoped(make, () => new StepsImpl("Story", cursor.initial(component, props)));
/**
 * The cursor after `init`. Its steps follow the acknowledgement rule, but
 * nothing checks what's pending or unacknowledged at the end.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const start = (component, props) => new StepsImpl("Story", cursor.initial(component, props));
/**
 * Returns an Effect that runs generated stories for a component and props.
 * A failing story is shrunk and reported as a defect with a replay token.
 *
 * **Generated steps**
 *
 * Each story starts with `start`. Steps either send a message or settle one
 * piece of pending work: a Command, an `afterRefetch` wait, a query load or a
 * load more. Settlements with no eligible work are skipped. Before sending,
 * the runner uses `keepPending` so messages can arrive while work is pending.
 * Query entries under a live optimistic patch cannot settle.
 *
 * Command results default to the `Service`'s `success` and `error` Schemas;
 * query results use the query's Schemas. A `Command.make` Command needs a
 * `commands` entry with a success generator or the run fails when selecting
 * its outcomes. `Schema.Never` outcomes are not generated. Work with no
 * available outcome stays pending. Use `messages: Schema.Never` to generate
 * only settlements.
 *
 * An infinite query loads one page on a cold load. A refetch loads as many
 * pages as it holds, unless `next` ends the list first.
 *
 * **Checks and failures**
 *
 * After `init` and each applied step, the runner checks the Model's Schema,
 * runs `transition` on each `update` call in order, runs `invariant`, then
 * validates and acknowledges events and sends using the `events` and
 * `receives` Schemas. A step that throws also fails the run. `init` isn't an
 * `update` call, so `transition` never sees the initial Model.
 *
 * The failure report includes Story steps, the Model, pending Commands and a
 * `replay` token. Shrinking removes steps and shrinks messages generated from
 * a Schema or Arbitrary. Command and query results, and messages generated
 * by a function, are sampled by seed; their values do not shrink.
 *
 * **Choosing generators**
 *
 * Defaults allow any value in the Schemas. If a Command's `success` is the
 * whole message Schema, it can resolve with any message. The default message
 * generator can also send a completion message without a pending Command.
 * Narrow `messages` and `commands` to the interactions you want to test.
 *
 * Reports identify Commands by name, not by their variable names.
 * `effect/Arbitrary` is unstable; replay tokens may not survive a release.
 *
 * **Example** (Check that the saving flag matches pending saves)
 *
 * ```ts import.meta.vitest
 * import { Command, Component, UiSchema } from "@effect/ui"
 * import { Story } from "@effect/ui/testing"
 * import { Effect, Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ ClickedSave: {}, CompletedSave: {} })
 *
 * class Save extends Command.Service<Save>()("todos/Save", {
 *   success: Message
 * }) {}
 *
 * const Editor = Component.define({
 *   name: "Editor",
 *   model: Schema.Struct({ saving: Schema.Boolean }),
 *   message: Message
 * }).make({
 *   init: () => ({ saving: false }),
 *   update: ($, message) =>
 *     Message.match(message, {
 *       ClickedSave: () =>
 *         $.model.saving ? $.model : $.set({ saving: true }).run(Save.make()),
 *       CompletedSave: () => ({ saving: false })
 *     }),
 *   view: (h) => h.el("button").on("click", Message.ClickedSave()).children("save")
 * })
 *
 * Story.check(Editor, {}, {
 *   messages: Message.cases.ClickedSave,
 *   commands: [[Save, { success: Message.cases.CompletedSave }]],
 *   invariant: (story) => story.model.saving === (story.pending.length > 0)
 * }).pipe(Effect.runPromise)
 * ```
 *
 * @stability experimental
 * @category checking
 * @since 0.1.0
 */
export const check = (component, props, options) => runner.check(check, component, component => start(component, props), options);
/**
 * Explores stories up to `depth` moves using the supplied component, props,
 * messages and Command results. Returns `{ states, closed }` on success,
 * or throws with a shortest failing path as Story steps.
 *
 * **Details**
 *
 * A move sends one of `messages`, or settles a running Command with one of
 * its listed results: `resolve` for each `success`, `fail` for each
 * `error`. An `afterRefetch` wait ends with `waitExpired`. Before sending
 * a message, the search calls `keepPending` for blocking Commands and
 * unloaded queries, allowing messages to arrive while Commands run. As in
 * a written Story, only the oldest run with the same name and args settles.
 *
 * After `init` and every move, the Model is checked against its Schema,
 * then `transition` runs on each `update` call in order, then `invariant`,
 * then events and sends are checked against their Schemas and acknowledged.
 * A move that throws fails too. `transition` never sees `init`. Rules should
 * read only what they are given: outside state defeats the merging below.
 *
 * Moves run breadth first, messages as listed, then pending Commands oldest
 * first. With deterministic inputs and component logic, the first failure
 * is a shortest one and is the same on every run.
 * Two records that agree on the Model, the query results and the pending
 * Commands, each with the messages its results deliver, share the rest of
 * the search. Plain objects and arrays match their copies, with the same own
 * properties in the same order and the same sharing of references. This
 * merging applies only to records without opaque objects, functions or
 * accessors. A record containing a `Date`, an `Option` or a class instance
 * merges only with one containing the same objects, which may use more of
 * the state budget. Comparing plain data with an external constant by
 * reference can hide a failing path; avoid such comparisons in components
 * tested with `explore`.
 *
 * Running out of the `states` budget throws, so a pass covers the whole
 * depth bound. `closed: true` means no further moves reach new records;
 * `closed: false` means the search reached its depth limit without closure.
 *
 * **Gotchas**
 *
 * A Command with no `commands` entry fails the search naming it, unless it
 * is a silent `Command.Service`, which settles with `Component.noop`.
 * A stream Command fails the search when it is issued. Queries stay
 * unloaded, and props, subscriptions and `shared` don't change.
 *
 * **Example** (Results match the query)
 *
 * ```ts import.meta.vitest
 * import { Command, Component, UiSchema } from "@effect/ui"
 * import { Story } from "@effect/ui/testing"
 * import { Effect, Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({
 *   Typed: { text: Schema.String },
 *   GotResults: { query: Schema.String }
 * })
 *
 * const Search = Command.make(
 *   "search/Search",
 *   { args: { text: Schema.String }, mode: "switch" },
 *   ({ text }) => Effect.succeed(Message.GotResults({ query: text }))
 * )
 *
 * const SearchBox = Component.define({
 *   name: "SearchBox",
 *   model: Schema.Struct({
 *     query: Schema.String,
 *     results: Schema.NullOr(Schema.String)
 *   }),
 *   message: Message
 * }).make({
 *   init: () => ({ query: "", results: null }),
 *   update: ($, message) =>
 *     Message.match(message, {
 *       Typed: ({ text }) =>
 *         $.set({ ...$.model, query: text }).run(Search.make({ text })),
 *       GotResults: ({ query }) => ({ ...$.model, results: query })
 *     }),
 *   view: (h, model) => h.el("p").children(model.query)
 * })
 *
 * const explored = Story.explore(SearchBox, {}, {
 *   messages: [Message.Typed({ text: "a" }), Message.Typed({ text: "ab" })],
 *   commands: [[Search, {
 *     success: ({ text }) => [Message.GotResults({ query: text })]
 *   }]],
 *   invariant: (story) =>
 *     story.pending.length > 0 || story.model.results === null ||
 *     story.model.results === story.model.query,
 *   depth: 6
 * })
 * console.log(explored.closed) // true
 * ```
 *
 * @stability experimental
 * @category exploring
 * @since 0.1.0
 */
export const explore = (component, props, options) => search.explore(explore, state => new StepsImpl("Story", state), component, props, options);
/**
 * The parts of a headless component for a Model and props: the plain values
 * a consumer's closure would read.
 *
 * **Details**
 *
 * Given a Scene's record, a reader of shared state reads what the scene's
 * `shared` steps gave, or else each owner's default, as the scene's view
 * does.
 *
 * For a component that builds on another with `p.child`, the parts are the
 * ones the consumer gets. Each child it declares gives the parts of its
 * `init` Model, or, given a Scene's record, of the Model `givenChild` set.
 *
 * @stability experimental
 * @category queries
 * @since 0.1.0
 */
export const parts = (component, record) => {
  const state = cursor.stateOf.get(record);
  const model = state !== undefined ? state.model : record.model;
  return engine.rootParts(component, model, record.props, state ?? record);
};
/**
 * One instance's head entries for a Model and props, or for the Model,
 * props and queries of a story's or a scene's record: what its `head` option returns, or none without one.
 * The entries are typed by the component's vocabulary. The fold across the
 * tree is a `Play`'s.
 *
 * **Details**
 *
 * Given a component, every query result is empty: each query opens at the
 * args it returns for the Model and props, as on a first render. The props
 * may be left out when the component takes none.
 *
 * **Example** (A page's title)
 *
 * ```ts import.meta.vitest
 * import { Schema } from "effect"
 * import { Component, Head } from "@effect/ui"
 * import { Story } from "@effect/ui/testing"
 *
 * const Person = Component.define({
 *   name: "Person",
 *   model: Schema.Struct({ name: Schema.String }),
 *   message: Schema.Never
 * }).make({
 *   init: () => ({ name: "Ada" }),
 *   update: ($) => $.model,
 *   head: ({ model }) => [Head.title(model.name)],
 *   view: (h, model) => h.el("h1", model.name)
 * })
 *
 * Story.head(Person, { name: "Grace" }) // => [Head.title("Grace")]
 * ```
 *
 * @stability experimental
 * @category queries
 * @since 0.1.0
 */
export const head = (self, model, props) => {
  if (!("pending" in self)) {
    return self.head?.(model, props ?? {}, undefined) ?? [];
  }
  const state = cursor.stateOf.get(self);
  if (state === undefined) {
    throw new Error("Story.head: the record didn't come from a Story or a Scene");
  }
  return state.component.head?.(state.model, state.props, state.results) ?? [];
};
/**
 * Re-runs a logged session of one component, purely, and reports the first
 * place it doesn't reproduce.
 *
 * **Details**
 *
 * The replay starts at the oldest surviving `Mounted` or `Update` entry for
 * the path (the first one logged for a component with this name, unless
 * `path` is given), takes its Model, and re-runs every following message with
 * the props and query results it was recorded with, so every `update` sees
 * `$.queries` as it did when it ran, whichever entries the log still holds.
 * Commands are compared, never run. Models and events are compared with
 * `Schema.toEquivalence`, and Commands by their Wire encoding.
 *
 * The props and results are tracked with the Model, so the result is the state
 * the instance ended with. They start from the first entry's: a `Mounted`
 * entry's or an `Update` entry's recorded props and results. Each later
 * `PropsChanged` entry sets the props and each `QueryChanged` entry writes
 * its result, so props from the parent and loads that settled after the last
 * message are in the result too.
 *
 * A path that mounted more than once is replayed instance by instance, each
 * from its own entries, and the result is the state of the last one.
 *
 * It takes live entries or Wire frames. A Wire value sent as a placeholder,
 * such as a truncated Model, can't be decoded, and the error names the entry.
 *
 * A headless component, such as an owner of shared state, replays the same
 * way. Its type doesn't carry its Model or messages, so they're `unknown`.
 *
 * @stability experimental
 * @category replay
 * @since 0.1.0
 */
export const fromLog = (component, entries, options) => replay.replayLog("Story.fromLog", component, entries, options);
//# sourceMappingURL=Story.js.map