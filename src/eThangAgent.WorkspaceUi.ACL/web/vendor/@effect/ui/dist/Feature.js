/**
 * Features are components a parent refers to by service instead of by value,
 * so the implementation can be swapped with a Layer.
 *
 * A feature service holds the contract: the Props and Events Schemas. Model
 * and Message belong to the implementation. The app provides an implementation
 * with `Todos.toLayer(TodoList)`, and a test or storybook provides a fake with
 * `Todos.toLayer(FakeTodos)`. A parent renders it with `Todos.render(h, ...)` and
 * requires `Todos` only: the implementation's requirements are closed where
 * the feature's Layer is built.
 *
 * **Example** (Declaring a feature and providing an implementation)
 *
 * ```ts import.meta.vitest
 * import { Component, Feature, UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const TodosProps = Schema.Struct({ filter: Schema.Literals(["all", "open"]) })
 * const TodosEvents = UiSchema.TaggedEnum({ Counted: { open: Schema.Number } })
 *
 * class Todos extends Feature.Service<Todos>()("Todos", { props: TodosProps, events: TodosEvents }) {}
 *
 * const TodoList = Component.define({
 *   name: "TodoList",
 *   props: TodosProps,
 *   model: Schema.Struct({}),
 *   message: Schema.Never,
 *   events: TodosEvents
 * }).make({
 *   init: () => ({}),
 *   update: ($) => $.model,
 *   view: (h) => h.el("ul")
 * })
 *
 * // The app picks the implementation. A test provides a fake the same way.
 * const TodosLive = Todos.toLayer(TodoList)
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
import * as Layer from "effect/Layer";
import * as Predicate from "effect/Predicate";
import * as Schema from "effect/Schema";
import * as Scope from "effect/Scope";
import * as child from "./internal/child.js";
/**
 * Identifies a feature service.
 *
 * @stability experimental
 * @category type ids
 * @since 0.1.0
 */
export const TypeId = "~@effect/ui/Feature";
/**
 * Returns `true` if `u` is a feature service.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isService = u => Predicate.hasProperty(u, TypeId);
/**
 * Declares a feature service from its Props and Events Schemas.
 *
 * **When to use**
 *
 * Use when a piece of UI should be swappable: the app provides the live
 * implementation and a test provides a fake. To load a component from a
 * chunk of its own, use `Component.lazy`.
 *
 * **Details**
 *
 * The class is a `Context.Service` with `props`, `events`, `render` and
 * `toLayer`. `name` is also the path segment of every instance of the
 * feature, so paths don't change when the implementation does. `toLayer(C)`
 * doesn't compile if `C`'s props or events don't fit the contract.
 *
 * **Example** (A feature with a fake for tests)
 *
 * ```ts import.meta.vitest
 * import { Component, Feature } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * class Todos extends Feature.Service<Todos>()("Todos", {
 *   props: Schema.Struct({ filter: Schema.Literals(["all", "open"]) })
 * }) {}
 *
 * const FakeTodos = Component.define({
 *   name: "FakeTodos",
 *   props: Todos.props,
 *   model: Schema.Struct({}),
 *   message: Schema.Never
 * }).make({
 *   init: () => ({}),
 *   update: ($) => $.model,
 *   view: (h) => h.el("p", "no todos")
 * })
 *
 * const TodosFake = Todos.toLayer(FakeTodos)
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const Service = () => (name, schemas) => {
  const Base = Context.Service()(`feature/${name}`);
  class FeatureService extends Base {
    static [TypeId] = {
      name
    };
    static props = schemas.props;
    static events = schemas.events ?? Schema.Never;
    static render(_h, options) {
      // `this` is the subclass the user declared, unless the method was detached.
      return child.make(isService(this) ? this : FeatureService, options);
    }
    static toLayer(component) {
      return Layer.effect(Base, Effect.map(Effect.context(), context => ({
        component: component,
        // The implementation's requirements are closed with the build site's
        // Context. The Layer's own Scope isn't part of that contract: the
        // runtime gives every instance its own.
        context: Context.omit(Scope.Scope)(context)
      })));
    }
  }
  return FeatureService;
};
//# sourceMappingURL=Feature.js.map