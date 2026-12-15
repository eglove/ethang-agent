import * as Context from "effect/Context";
import { TaggedClass } from "effect/Data";
import * as Duration from "effect/Duration";
import * as Effect from "effect/Effect";
import { dual } from "effect/Function";
import * as Layer from "effect/Layer";
import * as Pipeable from "effect/Pipeable";
import * as Predicate from "effect/Predicate";
import * as Schema from "effect/Schema";
import * as Stream from "effect/Stream";
import * as Tracer from "effect/Tracer";
import * as commandRun from "./internal/commandRun.js";
import * as internalNoop from "./internal/noop.js";
import { canonical, spanContextOf } from "./internal/queryCore.js";
import { onCommit } from "./internal/services.js";
/**
 * Identifies a Command value.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const TypeId = "~@effect/ui/Command";
/**
 * Identifies a Command definition: a factory from `make` or a `Service` class.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const DefinitionTypeId = "~@effect/ui/Command/Definition";
/**
 * Identifies a Command issued by a `Service` whose body can fail, before
 * `match` has mapped its two channels to messages.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const UnmatchedTypeId = "~@effect/ui/Command/Unmatched";
/**
 * The coordinates of a Command run's trace span: enough to continue the same
 * trace in a later Command with `Command.withParentSpan`, without holding
 * any span or fiber open in between.
 *
 * **Details**
 *
 * Plain data backed by a `Schema`, so a component can store it in its Model
 * or pass it in a message. `sampled` travels with the ids so a child of an
 * unsampled root stays unsampled. `Tracer.Span` and `Tracer.ExternalSpan`
 * match this shape as well.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const SpanContext = /*#__PURE__*/Schema.Struct({
  traceId: Schema.String,
  spanId: Schema.String,
  sampled: Schema.Boolean
});
const identity = result => result;
const variance = {
  _Msg: _ => _,
  _Source: _ => _,
  _SourceE: _ => _
};
function pipe() {
  return Pipeable.pipeArguments(this, arguments);
}
function run(inst, seq, index, message) {
  commandRun.issue(inst, this, {
    seq: typeof seq === "number" ? seq : -1,
    index
  }, message, cleanupFailed);
}
// Written out rather than spread from `Proto`: a bundler keeps a spread, and with it the runner.
const Proto = {
  [TypeId]: variance,
  pipe,
  "~run": run
};
const UnmatchedProto = {
  [TypeId]: variance,
  pipe,
  "~run": run,
  [UnmatchedTypeId]: {
    _A: _ => _,
    _E: _ => _,
    _R: _ => _
  }
};
const noSpan = {
  traceId: "00000000000000000000000000000000",
  spanId: "0000000000000000",
  sampled: false
};
/** The span the work runs in, or an unsampled placeholder outside any trace. */
const currentSpan = /*#__PURE__*/Effect.map(/*#__PURE__*/Effect.context(), context => {
  const span = Context.getOrUndefined(context, Tracer.ParentSpan);
  return span === undefined ? noSpan : spanContextOf(span);
});
/** `effect` and `stream` are the work with `resolve` and `reject` applied. An unmatched Command keeps its failure. */
const makeIssued = (fields, unmatched = false) => {
  const {
    reject,
    resolve,
    work
  } = fields;
  const plain = resolve === identity && reject === undefined;
  let effect;
  let stream;
  if (fields._tag === "Effect") {
    effect = plain ? work : Effect.flatMap(currentSpan, span => {
      const mapped = Effect.map(work, value => resolve(value, span));
      return reject === undefined ? mapped : Effect.catch(mapped, error => Effect.sync(() => reject(error, span)));
    });
  } else {
    stream = plain ? work : Stream.unwrap(Effect.map(currentSpan, span => {
      const mapped = Stream.map(work, value => resolve(value, span));
      return reject === undefined ? mapped : Stream.catch(mapped, error => Stream.sync(() => reject(error, span)));
    }));
  }
  return Object.assign(Object.create(unmatched ? UnmatchedProto : Proto), fields, {
    effect,
    stream
  });
};
const noTargets = [];
const argsSchemaOf = args => Schema.isSchema(args) ? args : Schema.Struct(args ?? {});
/** The group of an args struct, or of a pick of its `group` fields. The codec is built on first use. */
const makeGroup = (name, schema, group) => {
  if (group.length === 0) return () => undefined;
  const fields = {};
  for (const field of group) {
    if (!Object.hasOwn(schema.fields, field)) {
      throw new Error(`${name}: the group field "${field}" isn't one of its args`);
    }
    fields[field] = schema.fields[field];
  }
  const pickSchema = Schema.Struct(fields);
  let encode;
  return args => {
    if (encode === undefined) {
      encode = Schema.encodeUnknownSync(Schema.toCodecJson(pickSchema));
    }
    const picked = {};
    const source = args ?? {};
    for (const field of group) {
      if (Object.hasOwn(source, field)) picked[field] = source[field];
    }
    return {
      key: canonical(encode(picked)),
      schema: pickSchema,
      picked
    };
  };
};
const define = (name, options, unmatched, issue) => {
  const stream = options.stream === true;
  const mode = options.mode ?? "concurrent";
  const group = options.group ?? [];
  const commit = options[onCommit] ? {
    [onCommit]: true
  } : undefined;
  const argsSchema = argsSchemaOf(options.args);
  const groupOf = makeGroup(name, argsSchema, group);
  return {
    [DefinitionTypeId]: DefinitionTypeId,
    stream,
    mode,
    group,
    args: argsSchema,
    "~group": groupOf,
    make(args = {}) {
      const source = groupOf(args);
      return makeIssued({
        _tag: stream ? "Stream" : "Effect",
        name,
        args,
        mode,
        groupKey: source?.key,
        "~group": source,
        argsSchema,
        parentSpan: undefined,
        afterRefetch: undefined,
        resolve: identity,
        reject: undefined,
        ...commit,
        ...issue(args)
      }, unmatched);
    }
  };
};
/**
 * Returns `true` if `u` is a Command.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isCommand = u => Predicate.hasProperty(u, TypeId);
/**
 * Returns `true` if `u` is a Command issued by a `Service` whose body can
 * fail, before `match`.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isUnmatched = u => Predicate.hasProperty(u, UnmatchedTypeId);
/**
 * Returns `true` if `u` is a Command definition: a factory from `make` or a
 * `Service` class.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isDefinition = u => Predicate.hasProperty(u, DefinitionTypeId);
/**
 * The name of a Command definition: the factory's name, or the service's key.
 *
 * @stability experimental
 * @category accessors
 * @since 0.1.0
 */
export const nameOf = definition => Context.isKey(definition) ? definition.key : definition.name;
/**
 * The group key a definition's `group` pick addresses, or `undefined` for
 * every run of it.
 *
 * @internal
 */
export const groupKeyOf = (definition, group) => group === undefined ? undefined : definition["~group"](group)?.key;
/**
 * Defines a Command that needs nothing beyond the framework services.
 *
 * **When to use**
 *
 * Use to wrap an Effect that only needs the runtime's own services (`Scope`, a
 * host's refs) or none at all, such as a random roll or focusing an element.
 * Anything that reaches another service is a `Service`.
 *
 * **Details**
 *
 * Takes an optional `args` Schema and returns a definition whose `make`
 * method takes the args struct and issues a Command. Story tests can inspect
 * its `args` without running the Effect. The body can't fail. Its requirements may only
 * be framework services, which are removed from `R`. A body that requires
 * anything else doesn't compile. The error names those services and points to
 * `Command.Service`. With `stream: true` the body returns a `Stream`
 * instead. A `make` Command declares nothing about the query cache.
 *
 * **Gotchas**
 *
 * `Effect.tryPromise(() => fetch(...))` compiles with `R = never`, but a
 * Command written that way can't be faked. Put I/O behind a `Service`.
 *
 * **Example** (A Command that only needs the runtime)
 *
 * ```ts import.meta.vitest
 * import { Command, UiSchema } from "@effect/ui"
 * import { Effect, Random, Schema } from "effect"
 *
 * const DieMessage = UiSchema.TaggedEnum({ ClickedRoll: {}, CompletedRollDie: { n: Schema.Number } })
 *
 * const RollDie = Command.make("RollDie", { args: { sides: Schema.Number } }, ({ sides }) =>
 *   Random.nextIntBetween(1, sides).pipe(Effect.map((n) => DieMessage.CompletedRollDie({ n }))))
 *
 * // In a component: `$.run(RollDie.make({ sides: 6 }))`, pending in a story as { name: "RollDie", args: { sides: 6 } }
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (name, options, run) => ({
  name,
  ...define(name, options, false, args => ({
    service: undefined,
    invalidates: noTargets,
    optimistic: noTargets,
    writes: undefined,
    work: run(args)
  }))
});
/**
 * Defines a Command whose implementation is a service.
 *
 * **When to use**
 *
 * Use when a Command needs a non-framework service, such as a store or HTTP
 * client, including mutations of data a query reads.
 *
 * **Details**
 *
 * Takes a key (the Command's name in logs and stories) and options, all
 * optional: `args` (none by default), `success` and `error` (`Schema.Never`
 * by default). Set `success` to the Message Schema of the component that
 * consumes the result. Without it, or with `success: Component.Noop`, every
 * run is silent and the body may return anything, with no
 * `Effect.as(Component.noop)`. Attach the body
 * with `toLayer`, passing a function or an Effect that runs once per Layer
 * build to capture its dependencies; components then require only this class,
 * and tests can fake it with `X.toLayer(fn)`.
 *
 * The body may use framework services on each call without them appearing in
 * the Layer's requirements. When one component consumes the result, the body
 * returns that component's message and handles a typed failure with
 * `Effect.match`. A library or shared Command returns its own result
 * instead, and the issue site maps it: `Command.match` when `error` isn't
 * `Schema.Never`, since `make` then issues an `Unmatched` Command, and
 * `Command.map` or `Command.asNoop` when it can't fail.
 *
 * The options declare what a run does to the query cache, from the args:
 * `invalidates` (optional), `optimistic` patches, live from issue, and
 * `writes` of the success. The runtime applies them when the run's fiber
 * exits, before its message is sent.
 *
 * To invalidate queries using `reactivityKeys`, wrap the handler's mutation
 * with `Reactivity.mutation(keys)` so keys publish only on success. Pick
 * either `Reactivity.mutation` or `invalidates` per query to avoid redundant
 * refetches.
 *
 * Every run is owned by the instance that issued it and ends with it,
 * whatever its kind or mode. A save that must outlive a page is issued by a
 * component that outlives it, such as the layout, so its result and its
 * failure reach an `update`.
 *
 * **Example** (Defining, issuing and faking a Command service)
 *
 * ```ts import.meta.vitest
 * import { Command, UiSchema } from "@effect/ui"
 * import { Effect, Schema } from "effect"
 * import { KeyValueStore } from "effect/persistence"
 *
 * const Message = UiSchema.TaggedEnum({
 *   ClickedSave: {},
 *   SucceededSaveTodo: {},
 *   FailedSaveTodo: { reason: Schema.String }
 * })
 *
 * class SaveTodo extends Command.Service<SaveTodo>()("todos/SaveTodo", {
 *   args: { id: Schema.String, title: Schema.String },
 *   success: Message,
 *   mode: "queue",
 *   group: ["id"]
 * }) {
 *   static readonly layer = this.toLayer(Effect.gen(function*() {
 *     const kv = yield* KeyValueStore.KeyValueStore
 *     return ({ id, title }) =>
 *       kv.set(`todo/${id}`, title).pipe(
 *         Effect.match({
 *           onSuccess: () => Message.SucceededSaveTodo(),
 *           onFailure: (e) => Message.FailedSaveTodo({ reason: e.message })
 *         })
 *       )
 *   }))
 * }
 *
 * // Issue: `$.run` takes the Command as is
 * const command = SaveTodo.make({ id: "1", title: "Buy milk" })
 * // Live: provide `SaveTodo.layer`, which requires `KeyValueStore`
 * // Test: a fake that needs nothing
 * const Fake = SaveTodo.toLayer(() => Effect.succeed(Message.SucceededSaveTodo()))
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const Service = () => (key, options = {}) => {
  const Base = Context.Service()(key);
  const {
    error = Schema.Never,
    invalidates,
    optimistic,
    stream,
    success = internalNoop.noopSchema,
    writes
  } = options;
  const service = Base;
  const silent = internalNoop.isNoopSchema(success);
  class CommandService extends Base {
    static success = success;
    static error = error;
    static toLayer(build) {
      return Effect.isEffect(build) ? Layer.effect(Base, build) : Layer.succeed(Base, build);
    }
  }
  return Object.assign(CommandService, define(key, options, true, args => ({
    service: CommandService,
    invalidates: invalidates?.(args) ?? noTargets,
    optimistic: optimistic?.(args) ?? noTargets,
    writes: writes === undefined ? undefined : value => writes(value, args),
    // Silenced here rather than in `toLayer`, so a `Layer.succeed` fake is too.
    work: stream ? Stream.unwrap(Effect.map(service, run => silent ? Stream.as(run(args), internalNoop.noop) : run(args))) : Effect.flatMap(service, run => silent ? Effect.as(run(args), internalNoop.noop) : run(args))
  })));
};
/**
 * Maps the message a Command produces.
 *
 * **When to use**
 *
 * Use when issuing a Command that can't know its caller's messages, such as
 * `Router.replace` or a shared `UploadFile` Command that returns a URL. A
 * Command whose body can fail takes `match` instead.
 *
 * **Details**
 *
 * The name, args and options are kept, so the log and story tests still see
 * the original Command, and a story's `resolve` step still takes the
 * definition's own success (the `Source` type parameter). The data-first form
 * returns an `Interrupt` unchanged; the pipeable form only takes issued
 * Commands.
 *
 * The mapping's second argument is the run's `SpanContext`, for a later
 * Command that continues its trace through `withParentSpan`.
 *
 * **Gotchas**
 *
 * The pipeable form infers one `Source` and one `R` for its input, so it maps
 * one Command, or a union whose branches share them, and keeps them exact.
 * For a union of Commands with different sources or requirements, use the
 * data-first form, `Command.map(input, f)`, which keeps each branch's own.
 *
 * **Example** (Mapping a shared Command into a component's message)
 *
 * ```ts import.meta.vitest
 * import { Command, UiSchema } from "@effect/ui"
 * import { Effect, Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ CompletedUploadFile: { url: Schema.String } })
 *
 * const UploadFile = Command.make("UploadFile", { args: { name: Schema.String } }, ({ name }) =>
 *   Effect.succeed(`https://cdn/${name}`))
 *
 * const upload = UploadFile.make({ name: "photo.png" }).pipe(
 *   Command.map((url) => Message.CompletedUploadFile({ url }))
 * )
 * ```
 *
 * @stability experimental
 * @category mapping
 * @since 0.1.0
 */
export const map = /*#__PURE__*/dual(2, (self, f) => {
  if (self._tag === "Interrupt") return self;
  const {
    reject,
    resolve
  } = self;
  return makeIssued({
    ...self,
    resolve: (result, span) => f(resolve(result, span), span),
    reject: reject === undefined ? undefined : (error, span) => f(reject(error, span), span)
  });
});
/**
 * Replaces each message a Command produces with the supplied value.
 *
 * **When to use**
 *
 * Use when the component needs a fixed message rather than the Command's
 * result: `command.pipe(Command.as(message))` is shorthand for
 * `command.pipe(Command.map(() => message))`.
 *
 * **Details**
 *
 * Keeps the original name, args, options, source type and requirements, just
 * like `map`. Stream Commands emit the same supplied value for each element.
 * Apply `match` first to a Command whose body can fail. After `match`, both
 * mapped channels are replaced. The data-first form leaves an `Interrupt`
 * unchanged; the pipeable form only accepts issued Commands.
 *
 * **Gotchas**
 *
 * For a union with different source types or requirements, use the data-first
 * form, `Command.as(input, message)`, to preserve each branch's types.
 *
 * @see map
 * @stability experimental
 * @category mapping
 * @since 0.1.0
 */
export const as = /*#__PURE__*/dual(2, (self, message) => map(self, () => message));
/**
 * Makes a Command send nothing when it finishes.
 *
 * **When to use**
 *
 * Use when a Command's result doesn't matter to the component, such as a
 * navigation or a focus, instead of adding a no-op variant to its Message. It's shorthand for `Command.as(Component.noop)`.
 * A `Command.Service` that never reports anything omits `success` instead.
 *
 * **Details**
 *
 * Every result is replaced with `Component.noop`, so the run ends with no
 * message and `CommandEnded` records it as `silent`. A Stream Command's
 * elements are all silenced. It keeps the name, args, options, source type
 * and requirements, like `as`, and leaves an `Interrupt` unchanged.
 *
 * **Gotchas**
 *
 * It takes issued Commands only, never an `Unmatched` one, so a typed failure
 * can't be dropped by accident. After `match` it silences both channels: to
 * keep the failure message, write
 * `match({ onSuccess: () => Component.noop, onFailure })`. On a navigation
 * Command it also hides a `"blocked"` outcome.
 *
 * **Example** (Tracking an event without a message)
 *
 * ```ts import.meta.vitest
 * import { Command } from "@effect/ui"
 * import { Effect, Schema } from "effect"
 *
 * const Track = Command.make("Track", { args: { event: Schema.String } }, () => Effect.succeed(200))
 *
 * const track = Track.make({ event: "opened" }).pipe(Command.asNoop)
 * ```
 *
 * @see as
 * @stability experimental
 * @category mapping
 * @since 0.1.0
 */
export const asNoop = self => as(self, internalNoop.noop);
/**
 * Maps both channels of a Command whose body can fail to messages.
 *
 * **When to use**
 *
 * Use when issuing a library or shared `Command.Service` whose body has a
 * typed error: `$.run` rejects the `Unmatched` Command its `make` returns.
 * A Command that one component consumes handles the error in its body
 * instead.
 *
 * **Details**
 *
 * `onSuccess` maps the body's success, or each element of a Stream Command,
 * and `onFailure` the typed failure, which ends a Stream Command. A defect or
 * an interrupt isn't mapped. A Command whose body can't fail takes `map`, and
 * `match` on it doesn't compile. Both mappings get the run's `SpanContext`
 * as their second argument, as with `map`.
 *
 * In a `Story` or `Scene` the mapping runs in the test: `resolve` takes the
 * body's success and `fail` its typed error. A Stream Command takes `next`
 * for each element and `end` when it completes.
 *
 * **Example** (Mapping a shared Command that can fail)
 *
 * ```ts import.meta.vitest
 * import { Command, UiSchema } from "@effect/ui"
 * import { Effect, Schema } from "effect"
 *
 * class SaveFailed extends Schema.TaggedError<SaveFailed>()("SaveFailed", { reason: Schema.String }) {}
 *
 * const Message = UiSchema.TaggedEnum({ SucceededSaveTodo: {}, FailedSaveTodo: { reason: Schema.String } })
 *
 * class SaveTodo extends Command.Service<SaveTodo>()("todos/SaveTodo", {
 *   args: { title: Schema.String },
 *   success: Schema.Void,
 *   error: SaveFailed
 * }) {
 *   static readonly layer = this.toLayer(({ title }) =>
 *     title === "" ? Effect.fail(new SaveFailed({ reason: "empty" })) : Effect.void
 *   )
 * }
 *
 * const saveTodo = (title: string) =>
 *   SaveTodo.make({ title }).pipe(Command.match({
 *     onSuccess: () => Message.SucceededSaveTodo(),
 *     onFailure: (error) => Message.FailedSaveTodo({ reason: error.reason })
 *   }))
 * ```
 *
 * @stability experimental
 * @category mapping
 * @since 0.1.0
 */
export const match = /*#__PURE__*/dual(2, (self, options) => makeIssued({
  ...self,
  resolve: options.onSuccess,
  reject: options.onFailure
}));
/**
 * Holds a Command's success message until the entries its run invalidated
 * have refetched, or until `budget` runs out.
 *
 * **When to use**
 *
 * Use when `update` needs the refetched data with the success: a "save, then
 * show the saved row" flow whose refetch would otherwise land a render after
 * the message.
 *
 * **Details**
 *
 * It applies to an issued or unmatched Effect-kind `Service` Command, on
 * either side of `match` and `map`. A Stream Command or a `make` Command
 * doesn't compile. A second application replaces the first.
 *
 * - The wait covers entries invalidated by the run that have a watcher,
 *   from any instance, when success applies the invalidation. It excludes
 *   entries stored fresh by the run's `writes` and open streams it only
 *   patched. A watcher that comes later doesn't join.
 * - An entry's wait ends when it has no refetch in flight and none owed,
 *   whether the refetch succeeds, fails or dies. The wait ends on the
 *   slowest entry, and the budget is the upper bound.
 * - `budget` is a `Duration.Input`: `"Infinity"` waits with no bound, zero
 *   doesn't wait, and a bare number is milliseconds. The clock is the
 *   Effect `Clock`, started when invalidation is applied. A run cut by the
 *   budget, by `switch` or by `Command.interrupt` delivers its success at
 *   once, and its refetches run on.
 * - A typed failure is delivered at once. An interrupt before the body
 *   succeeds sends nothing. If the issuing instance closes during the wait,
 *   the message is dropped.
 * - `h.isRunning` stays true through the wait. Under `queue` the next run
 *   starts when the body exits, and messages keep issue order.
 * - Each awaited entry emits when it settles, so its query's result is
 *   written before the success, in one render, for the last entry to
 *   settle. Two entries settling apart can briefly show a patched row next
 *   to the refetched one.
 *
 * **Example** (Waiting for a rename's refetch)
 *
 * ```ts import.meta.vitest
 * import { Command, UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ CompletedRenameUser: {} })
 *
 * class RenameUser extends Command.Service<RenameUser>()("RenameUser", {
 *   args: { id: Schema.String, name: Schema.String },
 *   success: Schema.Void
 * }) {}
 *
 * const rename = RenameUser.make({ id: "1", name: "Ada" }).pipe(
 *   Command.map(() => Message.CompletedRenameUser()),
 *   Command.afterRefetch("5 seconds")
 * )
 * ```
 *
 * @stability experimental
 * @category mapping
 * @since 0.1.0
 */
export const afterRefetch = /*#__PURE__*/dual(2, (self, budget) => makeIssued({
  ...self,
  afterRefetch: Duration.fromInputUnsafe(budget)
}, UnmatchedTypeId in self));
/**
 * Runs a Command as a child of an earlier span context, continuing its trace
 * without keeping any span or fiber open across the gap.
 *
 * **When to use**
 *
 * Use when one user workflow spans several Commands separated by user
 * interaction, such as a preflight check followed by a confirmation click.
 * Store the first run's `SpanContext` (from the second argument of `map` or
 * `match`) in the Model, then pass it to the follow-up Command.
 *
 * **Details**
 *
 * Works on issued and unmatched Commands of both `"Effect"` and `"Stream"`
 * kinds, on either side of `match` and `map`. Passing `null`, `undefined`
 * or the all-zero span a mapping gets outside any trace is a no-op. Sets
 * `parentSpan` on the issued Command, so a Story test can assert it.
 *
 * **Example** (Continuing a preflight trace after confirmation)
 *
 * ```ts import.meta.vitest
 * import { Command } from "@effect/ui"
 * import { Effect, Schema } from "effect"
 *
 * const Release = Command.make("Release", { args: { id: Schema.String } }, () => Effect.void)
 *
 * const parent: Command.SpanContext = {
 *   traceId: "00000000000000000000000000000001",
 *   spanId: "0000000000000001",
 *   sampled: true
 * }
 *
 * const command = Release.make({ id: "1" }).pipe(Command.withParentSpan(parent))
 * command.parentSpan // => parent
 * ```
 *
 * @stability experimental
 * @category mapping
 * @since 0.1.0
 */
export const withParentSpan = /*#__PURE__*/dual(2, (self, span) => {
  if (span == null || span.traceId === noSpan.traceId || span.spanId === noSpan.spanId) return self;
  return makeIssued({
    ...self,
    parentSpan: spanContextOf(span)
  }, UnmatchedTypeId in self);
});
/**
 * Issues a Command that interrupts the running and queued runs of another one.
 *
 * **When to use**
 *
 * Use to handle a user-driven cancel, such as a "Cancel upload" button, from
 * `update`.
 *
 * **Details**
 *
 * It produces no message. An interrupted run dispatches nothing and is logged
 * as `CommandInterrupted` when its fiber exits. Until then it holds its group:
 * a `queue` or `switch` run issued after the interrupt starts once the
 * interrupted run's cleanup has finished. With a pick of the Command's `group`
 * fields, only the runs of that group are interrupted. Without one, every run
 * of the Command the instance has is.
 *
 * **Example** (Cancelling an upload)
 *
 * ```ts import.meta.vitest
 * import { Command } from "@effect/ui"
 * import { Effect, Schema } from "effect"
 *
 * const UploadFile = Command.make("UploadFile", {
 *   args: { name: Schema.String },
 *   group: ["name"]
 * }, ({ name }) => Effect.succeed(`https://cdn/${name}`))
 *
 * // In `update`: `$.run(Command.interrupt(UploadFile, { name: "photo.png" }))`
 * const cancel = Command.interrupt(UploadFile, { name: "photo.png" })
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const interrupt = (definition, ...group) => {
  const source = group[0] === undefined ? undefined : definition["~group"](group[0]);
  return Object.assign(Object.create(Proto), {
    _tag: "Interrupt",
    name: nameOf(definition),
    groupKey: source?.key,
    "~group": source
  });
};
/**
 * A server-side `update` issued a Command. No Command runs on the server, so
 * it was dropped, and the log has a `CommandDropped` entry with reason
 * `"server"` for the same `path`. It is reported every time.
 *
 * **Details**
 *
 * Data the server renders comes from a query: a query fetched by the
 * server's per-request cache. `init`'s Commands are dropped silently, since
 * the client runs them when it adopts the Model.
 *
 * @stability experimental
 * @category problems
 * @since 0.1.0
 */
export class ServerCommandIssued extends /*#__PURE__*/TaggedClass("ServerCommandIssued") {}
/**
 * A run that was stopped died before its fiber exited, such as in an
 * `Effect.onInterrupt` cleanup or an uninterruptible part of its body.
 *
 * **Details**
 *
 * A stopped run delivers nothing, so the defect can't reach `update`, and it
 * doesn't fail the instance or the run that replaced it. It's reported every
 * time, and the log has the run's `CommandInterrupted` entry.
 *
 * @stability experimental
 * @category problems
 * @since 0.1.0
 */
export class CleanupFailed extends /*#__PURE__*/TaggedClass("CleanupFailed") {}
function cleanupFailed(path, command, cause) {
  return new CleanupFailed({
    path,
    command,
    cause,
    message: `[@effect/ui] ${path}'s Command ${command} was stopped, and it died before its fiber exited.`
  });
}
//# sourceMappingURL=Command.js.map