/**
 * A test harness for `@effect/ui/Query` with controllable host
 * signals, fetch records, read-only entry views, and problem collection.
 * Uses the public cache Layer.
 *
 * Stale times, idle times and intervals use the `Clock`, so
 * `TestClock.adjust` drives them.
 *
 * **Example** (Asserting on what the cache fetched)
 *
 * ```ts import.meta.vitest
 * import { Effect, Layer, Schema } from "effect"
 * import { Query } from "@effect/ui"
 * import { TestQuery } from "@effect/ui/testing"
 *
 * class GetUser extends Query.Service<GetUser>()("users/GetUser", {
 *   args: { id: Schema.String },
 *   success: Schema.String,
 *   error: Schema.Never,
 *   staleTime: "30 seconds"
 * }) {
 *   static readonly layer = this.toLayer(({ id }) => Effect.succeed(`user-${id}`))
 * }
 *
 * const program = Effect.gen(function*() {
 *   yield* GetUser.get({ id: "1" })
 *   yield* GetUser.get({ id: "1" })
 *   return yield* TestQuery.fetches
 * }).pipe(Effect.provide(Layer.merge(GetUser.layer, TestQuery.layer())))
 *
 * await Effect.runPromise(program) // => [{ query: "users/GetUser", logKey: `{"id":"1"}`, trigger: "get", restart: false, stored: true }]
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Context from "effect/Context";
import * as Data from "effect/Data";
import * as Effect from "effect/Effect";
import * as Layer from "effect/Layer";
import * as Query from "../Query.js";
/**
 * The defect a `TestQuery` Scope closes with when the cache reported problems
 * the test didn't take with `expectProblem`.
 *
 * @stability experimental
 * @category errors
 * @since 0.1.0
 */
export class ProblemsError extends /*#__PURE__*/Data.TaggedError("ProblemsError") {
  get message() {
    return "The cache reported " + this.problems.length + " problem(s) the test didn't expect:\n" + this.problems.map(problem => "  " + problem._tag + ": " + problem.message).join("\n");
  }
}
/**
 * The `TestQuery` service.
 *
 * @stability experimental
 * @category services
 * @since 0.1.0
 */
export const TestQuery = /*#__PURE__*/Context.Service("@effect/ui/testing/TestQuery");
/**
 * Layer that provides `Query.Cache` for a test, together with `TestQuery`.
 *
 * **Details**
 *
 * The cache is the one `Query.layer` builds, with the same options. Its
 * `Query.Visibility` and `Query.Connectivity` are settable and start true,
 * and its problems go to the collector instead of the console.
 *
 * **Gotchas**
 *
 * A reported problem fails the test: the Layer's Scope closes with a
 * `ProblemsError` defect unless `expectProblem` took every problem first.
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const layer = options => {
  const cacheLayer = Query.layer(options);
  return Layer.unwrap(Effect.sync(() => {
    const visibility = Query.makeSignal(true);
    const connectivity = Query.makeSignal(true);
    let problems = [];
    const fetches = [];
    const harness = Layer.effect(TestQuery, Effect.gen(function* () {
      const cache = Query.internals(yield* Query.Cache);
      const off = cache.onFetch(event => fetches.push({
        query: event.query,
        logKey: event.logKey,
        trigger: event.trigger,
        restart: event.restart,
        stored: event.stored,
        ...(event.page === undefined ? undefined : event.cursor === undefined ? {
          page: event.page
        } : {
          page: event.page,
          cursor: event.cursor
        })
      }));
      yield* Effect.addFinalizer(() => Effect.suspend(() => {
        off();
        return problems.length === 0 ? Effect.void : Effect.die(new ProblemsError({
          problems
        }));
      }));
      return {
        setVisible: visibility.set,
        setOnline: connectivity.set,
        fetches: () => fetches.slice(),
        entry: (read, args) => cache.inspect(Query.defOf(read), args),
        problems: () => problems.slice(),
        expectProblem: tag => {
          const matched = problems.filter(problem => problem._tag === tag);
          if (matched.length === 0) {
            throw new Error("[TestQuery] expected a " + tag + " problem, and the cache reported " + (problems.length === 0 ? "none" : problems.map(problem => problem._tag).join(", ")));
          }
          problems = problems.filter(problem => problem._tag !== tag);
          return matched;
        }
      };
    }));
    return Layer.provideMerge(harness, cacheLayer).pipe(Layer.provide(Layer.mergeAll(Layer.succeed(Query.Visibility, visibility), Layer.succeed(Query.Connectivity, connectivity), Layer.succeed(Query.Problems, problem => {
      problems.push(problem);
    }))));
  }));
};
/**
 * Sets `Query.Visibility` for the test cache.
 *
 * **Details**
 *
 * Going from false to true, with the cache online, refetches every watched
 * entry that is stale or whose interval elapsed while it was hidden.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const setVisible = visible => TestQuery.useSync(query => query.setVisible(visible));
/**
 * Sets `Query.Connectivity` for the test cache.
 *
 * **Details**
 *
 * Going from false to true, with the cache visible, refetches every watched
 * entry that is stale or whose interval elapsed while it was offline.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const setOnline = online => TestQuery.useSync(query => query.setOnline(online));
/**
 * Returns every fetch the test cache started so far, in order.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const fetches = /*#__PURE__*/TestQuery.useSync(query => query.fetches());
/**
 * Returns a query-only view of one entry, or `undefined` when the cache has no
 * entry for the query and arguments. It doesn't create the entry or keep it
 * alive.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const entry = (read, args) => TestQuery.useSync(query => query.entry(read, args));
/**
 * Returns reported problems not yet consumed by `expectProblem`.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const problems = /*#__PURE__*/TestQuery.useSync(query => query.problems());
/**
 * Removes and returns every reported problem with the given tag, preventing
 * those problems from failing the test.
 *
 * **Gotchas**
 *
 * Dies when the cache reported no problem with that tag.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const expectProblem = tag => TestQuery.useSync(query => query.expectProblem(tag));
//# sourceMappingURL=TestQuery.js.map