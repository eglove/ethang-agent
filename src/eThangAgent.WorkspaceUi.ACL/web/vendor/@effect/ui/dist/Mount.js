/**
 * Mounts are the work an element starts with its host node, such as drawing
 * on a canvas or measuring a box.
 *
 * A mount is a definition: `Mount.make(name, { args }, run)` takes a name, an
 * `args` Schema and a body, and returns a factory. A view calls the factory
 * with the args and gives the result to an element's `onMount`. The runtime
 * runs the body once the element is committed, and a test names the mount by
 * its definition without running anything.
 *
 * The body gets the host node, the args and a Stream of the args, and ends
 * with its own result. The view maps that result to a message with
 * `Mount.map`. When there is nothing to report, return `Component.noop`.
 * It sends no message, but the log still records when the body starts and
 * ends. Use `Mount.makeStream` for a mount that reports as it goes, such as
 * a widget that sends events. Its body is a Stream of results.
 *
 * **Example** (A mount that follows its args)
 *
 * ```ts import.meta.vitest
 * import { Component, Mount } from "@effect/ui"
 * import { Effect, Schema, Stream } from "effect"
 *
 * declare const draw: (canvas: HTMLCanvasElement, points: ReadonlyArray<number>) => void
 *
 * const DrawChart = Mount.make(
 *   "DrawChart",
 *   { args: { points: Schema.Array(Schema.Number) } },
 *   (canvas: HTMLCanvasElement, _args, changes) =>
 *     Stream.runForEach(changes, ({ points }) => Effect.sync(() => draw(canvas, points))).pipe(
 *       Effect.as(Component.noop)
 *     )
 * )
 *
 * // In a view: `h.canvas.onMount(DrawChart({ points: model.points }))`
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Effect from "effect/Effect";
import { dual } from "effect/Function";
import * as Pipeable from "effect/Pipeable";
import * as Predicate from "effect/Predicate";
import * as Schema from "effect/Schema";
import * as Stream from "effect/Stream";
import * as mountArgs from "./internal/mountArgs.js";
import * as mountRun from "./internal/mountRun.js";
/**
 * Identifies an issued mount.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const TypeId = "~@effect/ui/Mount";
/**
 * Identifies a mount definition.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const DefinitionTypeId = "~@effect/ui/Mount/Definition";
const identity = result => result;
const Proto = {
  [TypeId]: {
    _Msg: identity,
    _R: identity,
    _Node: identity,
    _Source: identity
  },
  "~args": {
    make: mountArgs.make,
    publish: mountArgs.publish,
    close: mountArgs.close,
    changes: mountArgs.changes
  },
  "~sameArgs"(that) {
    return sameArgs(this, that);
  },
  "~attach"(rec) {
    mountRun.attach(this, rec);
  },
  "~detach"(rec) {
    mountRun.detach(rec);
  },
  pipe() {
    return Pipeable.pipeArguments(this, arguments);
  }
};
const makeIssued = fields => Object.assign(Object.create(Proto), fields);
/**
 * Returns `true` if `u` is an issued mount.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isMount = u => Predicate.hasProperty(u, TypeId);
/**
 * Returns `true` if `u` is a mount definition.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isDefinition = u => Predicate.hasProperty(u, DefinitionTypeId);
/**
 * Defines a mount.
 *
 * **When to use**
 *
 * Use when work needs an element's host node, such as focusing or measuring
 * it, or handing it to an imperative library such as a chart or a map.
 *
 * **Details**
 *
 * Takes an optional `args` Schema and returns a factory that takes the args
 * struct and issues the mount: `h.canvas.onMount(DrawChart({ points }))`. The body
 * runs once per element, after it's committed (or just before, with
 * `beforeCommit`), in a Scope that closes when the element goes. It gets:
 *
 * - `node`, the host node. Annotate it with the node the body needs, and
 *   `onMount` then rejects an element that renders to another kind of node.
 *   Left unannotated it's `unknown`, and the mount goes on any element.
 * - `args`, the args the element had when the mount started.
 * - `changes`, a Stream that starts with the current args and gives each new
 *   one, when a render's args differ by the Schema's equivalence. A reader
 *   that falls behind gets only the latest.
 *
 * Mount startup, publishing new args to `changes` and Scope closure run
 * synchronously with their triggering commit until the work waits or reaches
 * `Scheduler.MaxOpsBeforeYield` steps. If a required Layer is still being
 * built, the body starts once that Layer is ready.
 *
 * The body ends with its own result, which a view maps to a message with
 * `map`. When there is nothing to report, return `Component.noop`: the log
 * records `MountEnded` with `silent: true` instead of an `Update`. The body's
 * requirements join those of the component that renders it.
 *
 * **Gotchas**
 *
 * Args with no real Schema, such as a callback or a class instance, need
 * `Schema.declare` or `Schema.Any`. They then compare by identity and show
 * in the log as a placeholder.
 *
 * **Example** (A mount with a result)
 *
 * ```ts import.meta.vitest
 * import { Mount, UiSchema } from "@effect/ui"
 * import { Effect, Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ CompletedMeasure: { width: Schema.Number } })
 *
 * const Measure = Mount.make("Measure", {}, (node: HTMLElement) =>
 *   Effect.sync(() => node.getBoundingClientRect().width))
 *
 * // In a view
 * const measure = Measure().pipe(Mount.map((width) => Message.CompletedMeasure({ width })))
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (name, options, run) => define(name, options, false, (node, args, changes, send) => Effect.flatMap(run(node, args, changes), send));
/**
 * Defines a mount that sends a result for each value of a Stream, for as long
 * as its element lives.
 *
 * **When to use**
 *
 * Use when the work behind a host node reports more than once, such as a
 * chart's clicks, a map's moves or an editor's changes.
 *
 * **Details**
 *
 * As `make`, but the body returns a Stream. Each value goes through the
 * `map` of the latest render and is sent to the component, and a value
 * mapped to `Component.noop` sends nothing. The Stream runs in the mount's
 * Scope, so a listener it adds with `Stream.callback` is removed when the
 * element goes. When the Stream ends, the mount sends nothing more.
 *
 * In a story, each `mounted` step sends one value.
 *
 * **Example** (A widget's events)
 *
 * ```ts import.meta.vitest
 * import { Mount, UiSchema } from "@effect/ui"
 * import { Effect, Queue, Schema, Stream } from "effect"
 *
 * interface Editor {
 *   readonly onChange: (f: (text: string) => void) => () => void
 * }
 * declare const createEditor: (node: HTMLElement, text: string) => Editor
 *
 * const Message = UiSchema.TaggedEnum({ ChangedText: { text: Schema.String } })
 *
 * const AttachEditor = Mount.makeStream(
 *   "AttachEditor",
 *   { args: { text: Schema.String } },
 *   (node: HTMLElement, { text }) =>
 *     Stream.callback<string>((queue) =>
 *       Effect.acquireRelease(
 *         Effect.sync(() => createEditor(node, text).onChange((text) => Queue.offerUnsafe(queue, text))),
 *         (unsubscribe) => Effect.sync(unsubscribe)
 *       )
 *     )
 * )
 *
 * // In a view
 * const editor = AttachEditor({ text: "" }).pipe(Mount.map((text) => Message.ChangedText({ text })))
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const makeStream = (name, options, run) => define(name, options, true, (node, args, changes, send) => Stream.runForEach(run(node, args, changes), send));
const define = (name, options, stream, run) => {
  const argsSchema = Schema.isSchema(options.args) ? options.args : Schema.Struct(options.args ?? {});
  const factory = (args = {}) => makeIssued({
    name,
    args,
    argsSchema,
    stream,
    run,
    resolve: identity,
    paint: options.paint,
    beforeCommit: options.beforeCommit
  });
  Object.defineProperty(factory, "name", {
    value: name
  });
  return Object.assign(factory, {
    [DefinitionTypeId]: DefinitionTypeId,
    args: argsSchema
  });
};
/**
 * Maps what a mount ends with.
 *
 * **When to use**
 *
 * Use to turn a mount's own result into the component's message, in a view.
 *
 * **Details**
 *
 * The name and args are kept, so the log and tests still see the original
 * mount, and a story's `mounted` step still takes the definition's own
 * result. The runtime applies the map of the latest render when the mount
 * ends, so a value the map closes over is current.
 *
 * @stability experimental
 * @category mapping
 * @since 0.1.0
 */
export const map = /*#__PURE__*/dual(2, (self, f) => {
  const resolve = self.resolve;
  return makeIssued({
    ...self,
    resolve: result => f(resolve(result))
  });
});
/**
 * Whether two issued mounts are one mount with the same args: the same name,
 * and args equal by the args Schema's equivalence. The runtime and a story
 * both decide "changed" with it.
 *
 * @internal
 */
export const sameArgs = (self, that) => {
  if (self.name !== that.name) return false;
  if (self.args === that.args) return true;
  // `Schema.toEquivalence` keeps the equivalence it derives for a schema.
  return Schema.toEquivalence(self.argsSchema)(self.args, that.args);
};
//# sourceMappingURL=Mount.js.map