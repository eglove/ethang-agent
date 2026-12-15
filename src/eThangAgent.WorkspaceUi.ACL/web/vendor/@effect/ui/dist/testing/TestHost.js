/**
 * Runtime tests: mount a component tree on a plain-object host, drive it, and
 * wait for it to settle.
 *
 * `TestHost` records what it's asked to do, implements every event behaviour
 * `h` promises (only the innermost element with a handler for an event gets
 * it), and records `onMount` work instead of running it: `Play.mounted`
 * sends what the body would have. Its
 * Layer swaps in a test scheduler that Commands, Subscriptions, Layer builds,
 * the render flush and the fibers of Layers built on top of it all go
 * through, so `settle` can drain everything, and provides
 * `MessageLog.memory`, so `root.log()` reads back what happened.
 *
 * Runtime tests are plain scoped Effects. An app's tests drive a tree on
 * `TestHost` through `Play` and `HtmlPlay`, which act as a user does and
 * settle on their own. Use `TestHost` directly to assert on what happens
 * between settles. One instance on its own is a `Story` or a `Scene`.
 *
 * **Example** (Counting on a TestHost)
 *
 * ```ts import.meta.vitest
 * import { Effect, Schema } from "effect"
 * import { Component, UiSchema } from "@effect/ui"
 * import { Locator, TestHost } from "@effect/ui/testing"
 *
 * const Msg = UiSchema.TaggedEnum({ ClickedIncrement: {} })
 *
 * const Counter = Component.define({
 *   name: "Counter",
 *   model: Schema.Number,
 *   message: Msg
 * }).make({
 *   init: () => 0,
 *   update: ($) => $.model + 1,
 *   view: (h, count) => h.el("button").on("click", Msg.ClickedIncrement()).children(String(count))
 * })
 *
 * const program = Effect.gen(function*() {
 *   const root = yield* TestHost.mount(Counter, {})
 *   Locator.fire(root.get(Locator.text("0")), "click")
 *   yield* TestHost.settle
 *   return root.text()
 * }).pipe(Effect.scoped, Effect.provide(TestHost.layer()))
 *
 * console.log(await Effect.runPromise(program)) // "1"
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Cause from "effect/Cause";
import * as Clock from "effect/Clock";
import * as Config from "effect/Config";
import * as Context from "effect/Context";
import * as Data from "effect/Data";
import * as Effect from "effect/Effect";
import * as Layer from "effect/Layer";
import * as Queue from "effect/Queue";
import * as Scheduler from "effect/Scheduler";
import * as Schema from "effect/Schema";
import * as Stream from "effect/Stream";
import * as Component from "../Component.js";
import * as Feature from "../Feature.js";
import * as controlled from "../internal/controlled.js";
import * as Executor from "../internal/executor.js";
import * as hostEvents from "../internal/hostEvents.js";
import * as runtime from "../internal/runtime.js";
import * as services from "../internal/services.js";
import { keyOf } from "../internal/shared.js";
import * as testCommits from "../internal/testCommits.js";
import * as MessageLog from "../MessageLog.js";
import * as Query from "../Query.js";
import * as Renderer from "../Renderer.js";
import * as Subscription from "../Subscription.js";
import * as View from "../View.js";
import * as Locator from "./Locator.js";
import * as TestQuery from "./TestQuery.js";
const noLookup = () => [];
const controlledProps = /*#__PURE__*/new Set(["value", "checked", "selected", "open"]);
/** `node` and its ancestors. */
const pathFrom = node => {
  const path = [];
  for (let at = node; at !== undefined; at = at.parent) {
    path.push(at);
  }
  return path;
};
const fireFrom = (along, node, event, payload) => {
  for (const entry of along(pathFrom(node))) {
    const handler = entry?.handlers[event];
    if (entry !== undefined && handler !== undefined) {
      return entry.dispatch(event, handler, payload);
    }
  }
  throw new Error(`TestHost: nothing handles "${event}" here or above`);
};
const makeElement = (tag, along = noLookup) => {
  const events = () => along(pathFrom(element))[0];
  const element = {
    _tag: "Element",
    tag,
    attrs: {},
    props: {},
    children: [],
    parent: undefined,
    get handlers() {
      return events()?.handlers ?? View.noFields;
    },
    get eventOptions() {
      return events()?.options ?? View.noFields;
    },
    get owners() {
      const found = events();
      return found === undefined ? View.noFields : runtime.eventOwners(found.handlers);
    },
    get dispatch() {
      return events()?.dispatch;
    },
    fire: (event, payload) => fireFrom(along, element, event, payload)
  };
  return element;
};
const makeText = (text, along) => {
  const node = {
    _tag: "Text",
    text,
    parent: undefined,
    fire: (event, payload) => fireFrom(along, node, event, payload)
  };
  return node;
};
const describe = node => node._tag === "Text" ? JSON.stringify(node.text) : `<${node.tag}>`;
const restoreControlled = node => {
  if (node._tag === "Text") return;
  controlled.restore(node);
  for (const child of node.children) restoreControlled(child);
};
const detach = node => {
  const parent = node.parent;
  if (parent === undefined) return;
  parent.children.splice(parent.children.indexOf(node), 1);
  node.parent = undefined;
};
/**
 * Makes a test host. `operations` lists what the renderer asked of it, which
 * `clearOperations` empties. `mounts` lists the live mounts it recorded.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const makeHost = () => {
  const mounts = new Set();
  let operations = [];
  let commits = 0;
  const listeners = new Set();
  const {
    along,
    connect,
    set
  } = hostEvents.make();
  return {
    operations: () => operations,
    clearOperations: () => {
      operations = [];
    },
    commits: () => commits,
    mounts: () => Array.from(mounts),
    onCommit: listener => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    createElement(tag) {
      operations.push(`create <${tag}>`);
      return makeElement(tag, along);
    },
    createText(text) {
      operations.push(`create ${JSON.stringify(text)}`);
      return makeText(text, along);
    },
    createContainer() {
      operations.push("create container");
      return makeElement("#container", along);
    },
    setText(node, text) {
      operations.push(`text ${describe(node)} -> ${JSON.stringify(text)}`);
      node.text = text;
    },
    setAttr(node, name, value) {
      const element = node;
      operations.push(`attr ${describe(node)} ${name}=${value === undefined ? "(removed)" : JSON.stringify(value)}`);
      if (value === undefined) delete element.attrs[name];else element.attrs[name] = value;
    },
    setProp(node, name, value) {
      const element = node;
      if (controlledProps.has(name)) controlled.want(element, name, value);
      // A no-op is skipped, as the browser host does for controlled properties.
      if (element.props[name] === value && name in element.props) return;
      operations.push(`prop ${describe(node)} ${name}`);
      if (value === undefined) delete element.props[name];else element.props[name] = value;
    },
    insertBefore(parent, node, ref) {
      operations.push(`insert ${describe(node)}${ref === undefined ? "" : ` before ${describe(ref)}`}`);
      const into = parent;
      detach(node);
      const index = ref === undefined ? into.children.length : into.children.indexOf(ref);
      into.children.splice(index < 0 ? into.children.length : index, 0, node);
      node.parent = into;
    },
    remove(node) {
      operations.push(`remove ${describe(node)}`);
      detach(node);
    },
    parentOf: node => node.parent,
    nextOf(node) {
      const parent = node.parent;
      return parent === undefined ? undefined : parent.children[parent.children.indexOf(node) + 1];
    },
    setEvents(node, handlers, dispatch, options) {
      set(node, {
        handlers,
        dispatch,
        options
      });
    },
    events: {
      connect,
      listen() {}
    },
    elements: "any",
    controlled: controlledProps,
    runsMounts: (running, send) => Effect.flatMap(Queue.unbounded(), results => {
      const mount = {
        path: running.path,
        node: running.node,
        get mount() {
          return running.mount;
        },
        answer: result => {
          Queue.offerUnsafe(results, result);
        }
      };
      mounts.add(mount);
      const once = Effect.flatMap(Queue.take(results), send);
      return Effect.ensuring(running.mount.stream ? Effect.forever(once) : once, Effect.sync(() => {
        mounts.delete(mount);
        Queue.shutdownUnsafe(results);
      }));
    }),
    commit: () => {
      commits++;
      for (const listener of Array.from(listeners)) listener();
    },
    head: () => {
      operations.push("head");
    }
  };
};
/**
 * A drain woken by the clock ran out of budget. What was queued stays queued,
 * and the next `settle` runs it and fails on this problem.
 *
 * @stability experimental
 * @category problems
 * @since 0.1.0
 */
export class DrainExhausted extends /*#__PURE__*/Data.TaggedClass("DrainExhausted") {}
/**
 * The `TestHost` service.
 *
 * @stability experimental
 * @category services
 * @since 0.1.0
 */
export const TestHost = /*#__PURE__*/Context.Service("@effect/ui/testing/TestHost");
const flushFrom = value => {
  if (value === "queued" || value === "first" || value === "last") return value;
  const seed = Number(value);
  return value !== "" && Number.isInteger(seed) ? {
    seed
  } : undefined;
};
/**
 * Provides `TestHost`, the `Renderer` for it, the test scheduler and a
 * `MessageLog.memory` log.
 *
 * **Details**
 *
 * `budget` is how many scheduler tasks `settle` and a clock wake run before
 * they give up (100,000 by default), and `logSize` the size of the log's ring
 * buffer, unbounded by default.
 *
 * `flush` is when a render flush runs among the scheduler's tasks: see
 * `Flush`. Without it, the config `EFFECT_UI_TEST_FLUSH` decides, which the
 * default `ConfigProvider` reads from the environment: `queued`, `first`,
 * `last`, or an integer for a seed. That runs a whole suite under another
 * policy without a change to its tests. Without either it's `"queued"`.
 *
 * The Layer owns settable `Query.Visibility` and `Query.Connectivity`, both
 * starting true, and collects the problems every mounted cache reports.
 *
 * It also provides a `Scheduler` to what is built and run on top of it, such
 * as an app's Layers and the fibers a test forks. Their tasks join the test
 * scheduler's queue, so `settle` runs them with the tree's, and the caller's
 * scheduler runs them when no `settle` does. A backend worker shared by every
 * root has published what a Command handed it by the time `settle` returns,
 * and a test can still await the backend directly.
 *
 * **Gotchas**
 *
 * A problem fails the test: `settle` fails with a `ProblemsError`, and the
 * Layer's Scope closes with one as a defect, unless `expectProblem` took it.
 * So does an unhandled child failure, with a `ChildFailed`, unless
 * `expectFailure` took it.
 *
 * Provide the host beneath the app's Layers, as in
 * `Backend.layer.pipe(Layer.provideMerge(TestHost.layer()))`. A Layer merged
 * beside it, as by `Layer.mergeAll`, runs its fibers on the default
 * scheduler, and `settle` can return before they do.
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const layer = options => Layer.effectContext(Effect.gen(function* () {
  const host = makeHost();
  // No config, or a provider that fails to read, is no setting.
  const flush = options?.flush ?? flushFrom(yield* Effect.orElseSucceed(Config.String("EFFECT_UI_TEST_FLUSH"), () => "")) ?? "queued";
  const executor = new Executor.TestExecutor(flush);
  const log = MessageLog.makeMemory({
    size: options?.logSize ?? Infinity
  });
  const trees = new Set();
  const budget = options?.budget ?? 100_000;
  let problems = [];
  let failures = [];
  let draining = false;
  // Re-entrant calls return at once: the outer drain runs what they would.
  const drain = n => {
    if (draining) return true;
    draining = true;
    try {
      return executor.drain(n);
    } finally {
      draining = false;
    }
  };
  const report = problem => {
    problems.push(problem);
  };
  const drainingClock = (clock, context) => {
    const run = Effect.runForkWith(context);
    const sleep = duration => Effect.callback(resume => {
      const fiber = run(clock.sleep(duration));
      let done = false;
      fiber.addObserver(() => {
        // Cancelled: the sleeper is gone, and nothing woke.
        if (done) return;
        done = true;
        resume(Effect.void);
        if (!drain(budget)) {
          report(new DrainExhausted({
            message: `[TestHost] a clock wake ran ${budget} tasks and work is still being scheduled.`
          }));
        }
      });
      return Effect.sync(() => {
        if (done) return;
        done = true;
        fiber.interruptUnsafe();
      });
    });
    return Object.assign(Object.create(clock), {
      sleep
    });
  };
  const service = {
    host,
    log,
    drain,
    busy: () => executor.size > 0,
    ran: () => executor.ran,
    pending: () => [...trees].flatMap(tree => tree.pending()),
    budget,
    register: tree => {
      trees.add(tree);
      return () => {
        trees.delete(tree);
      };
    },
    visibility: Query.makeSignal(true),
    connectivity: Query.makeSignal(true),
    problems: () => problems.slice(),
    report,
    expectProblem: tag => {
      const matched = problems.filter(problem => problem._tag === tag);
      if (matched.length === 0) {
        throw new Error("[TestHost] expected a " + tag + " problem, and the cache reported " + (problems.length === 0 ? "none" : problems.map(problem => problem._tag).join(", ")));
      }
      problems = problems.filter(problem => problem._tag !== tag);
      return matched;
    },
    failures: () => failures.slice(),
    expectFailure: path => {
      const matched = failures.filter(failure => failure.path === path);
      if (matched.length === 0) {
        throw new Error("[TestHost] expected " + path + " to fail, and " + (failures.length === 0 ? "no child failed" : failures.map(failure => failure.path).join(", ") + " failed"));
      }
      failures = failures.filter(failure => failure.path !== path);
      return matched;
    },
    drainingClock,
    trees: () => trees
  };
  yield* Effect.addFinalizer(() => Effect.suspend(() => failures.length > 0 ? Effect.die(new ChildFailed({
    failures
  })) : problems.length > 0 ? Effect.die(new TestQuery.ProblemsError({
    problems
  })) : Effect.void));
  return Context.make(TestHost, service).pipe(Context.add(services.Unhandled, failure => {
    failures.push(failure);
  }), Context.add(Renderer.Renderer, {
    host
  }), Context.add(Executor.CurrentExecutor, executor), Context.add(MessageLog.MessageLog, log), Context.add(Scheduler.Scheduler, executor.outside(yield* Scheduler.Scheduler)));
}));
/**
 * Mounts a component tree on the test host, for the life of the current
 * Scope.
 *
 * **Details**
 *
 * The first render happens at once. Commands, Subscriptions, fetches and
 * Layer builds wait for `settle`. The test host shows every vocabulary, so
 * any root mounts.
 *
 * The mount uses the host's `Query.Visibility`, `Query.Connectivity` and
 * problem collector even if a nearer provide overrides them. Its `Clock`
 * drains the test scheduler whenever a sleeper wakes, so `TestClock.adjust`
 * runs the awakened work without waiting for `settle`.
 * `frames` projects the tree after each commit for `root.frames()`, and
 * defaults to `root.text()`.
 *
 * `props` may be an Effect, such as `Router.props(AppRoute)` under
 * `Router.memory`, run once before `init`, as with `Renderer.mount`.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const mount = (component, props, options) => Effect.gen(function* () {
  const testHost = yield* TestHost;
  const container = makeElement("#root");
  const outer = yield* Effect.context();
  const project = options?.frames ?? (root => root.text());
  const frames = [];
  let testRoot;
  const frame = () => {
    if (testRoot === undefined) return;
    const next = project(testRoot);
    if (frames.length === 0 || frames[frames.length - 1] !== next) {
      frames.push(next);
    }
  };
  testCommits.onCommit.set(container, testHost.host.onCommit);
  const offCommit = testHost.host.onCommit(frame);
  yield* Effect.addFinalizer(() => Effect.sync(offCommit));
  const emitted = [];
  const root = yield* runtime.mount(component, props, container, {
    ...options,
    onEmit: event => emitted.push(event)
  }).pipe(Effect.provideService(Clock.Clock, testHost.drainingClock(Context.get(outer, Clock.Clock), outer)), Effect.provideService(Query.Visibility, testHost.visibility), Effect.provideService(Query.Connectivity, testHost.connectivity), Effect.provideService(Query.Problems, testHost.report));
  const neutral = yield* register(testHost, root, testHost.log, () => frames.slice(), emitted, container);
  testRoot = {
    ...neutral,
    container,
    text: () => Locator.textOf(container),
    all: locator => Locator.all(container, locator),
    query: locator => Locator.query(container, locator),
    get: locator => Locator.get(container, locator)
  };
  frame();
  return testRoot;
});
/**
 * Registers a mounted tree with `TestHost`, so `settle` waits for it and
 * fails when it crashes, and builds its host-neutral view over `log` and
 * the frames its host recorded.
 *
 * @internal
 */
export const register = (testHost, root, log, frames, emitted, container) => Effect.gen(function* () {
  const pending = () => [...runtime.pending(root).map(run => ({
    _tag: "Command",
    ...run
  })), ...root.cache.pending().map(fetch => ({
    _tag: "Fetch",
    path: root.path,
    ...fetch
  })), ...runtime.loads(root).map(load => ({
    _tag: "Load",
    ...load
  }))];
  const unregister = testHost.register({
    path: root.path,
    pending,
    crashed: root.crashed,
    container
  });
  yield* Effect.addFinalizer(() => Effect.sync(unregister));
  const entries = () => log.entries().filter(entry => entry.session === root.session);
  return {
    path: root.path,
    session: root.session,
    model: root.model,
    send: root.send,
    setProps: root.setProps,
    emitted,
    log: entries,
    pending,
    fetches: () => entries().filter(entry => entry._tag === "FetchStarted"),
    entry: (read, args) => root.cache.inspect(Query.defOf(read), args),
    head: () => runtime.headOf(root),
    frames
  };
});
/**
 * A root mounted on the host crashed. `settle` fails with it.
 *
 * @stability experimental
 * @category errors
 * @since 0.1.0
 */
export class RootCrashed extends /*#__PURE__*/Data.TaggedError("RootCrashed") {
  get message() {
    return `The root ${this.path} crashed:\n${Cause.pretty(this.cause)}`;
  }
}
/**
 * Children failed, and nothing handled them or took them with
 * `expectFailure`. `settle` fails with it.
 *
 * @stability experimental
 * @category errors
 * @since 0.1.0
 */
export class ChildFailed extends /*#__PURE__*/Data.TaggedError("ChildFailed") {
  get message() {
    return this.failures.map(failure => `${failure.path} failed in ${failure.in}: ${Cause.pretty(failure.cause)}`).join("\n");
  }
}
/**
 * `settle` ran out of budget: something keeps scheduling work.
 *
 * @stability experimental
 * @category errors
 * @since 0.1.0
 */
export class SettleError extends /*#__PURE__*/Data.TaggedError("SettleError") {}
/** Task count at the end of each host's last drain. */
const settledAt = /*#__PURE__*/new WeakMap();
const realTimer = name => {
  let fn = globalThis[name];
  while (true) {
    const next = fn?.clock?.[`_${name}`];
    if (typeof next !== "function" || next === fn) return fn.bind(globalThis);
    fn = next;
  }
};
// Unwrap Sinon fake timers so settling does not require advancing the fake clock.
const setTimeout = /*#__PURE__*/realTimer("setTimeout");
const clearTimeout = /*#__PURE__*/realTimer("clearTimeout");
/** @internal */
export const nextMacrotask = /*#__PURE__*/Effect.callback(resume => {
  const handle = setTimeout(() => resume(Effect.void), 0);
  return Effect.sync(() => clearTimeout(handle));
});
/**
 * Runs everything the test scheduler holds, and what that schedules, until
 * nothing is left.
 *
 * **Details**
 *
 * After tasks run on the test scheduler, `settle` waits for one macrotask
 * with no further tasks. This gives resolved Promises and zero-delay timers
 * a chance to resume Subscriptions and Layer fibers on the host's Scheduler.
 * Pending Commands and fetches get up to three quiet macrotasks; a `Component.lazy`
 * load is waited for until it settles.
 *
 * If no tasks have run since `settle` last drained the host and no Command,
 * fetch or load is pending, `settle` returns without a macrotask wait.
 *
 * A fiber blocked on a Queue or `TestClock` does not prevent settling. Advance
 * `TestClock` to wake sleeping fibers. Commands and fetches that have not
 * returned remain in `pending()`.
 *
 * Fibers on the host's Scheduler share the tree's task budget: see `layer`.
 * After draining, `settle` undoes edits the Model refused on each tree
 * registered by `mount`.
 *
 * **Gotchas**
 *
 * Except for lazy loads, `settle` does not wait indefinitely for Promises or
 * real timers. Drive work that outlasts the macrotask grace from the test.
 *
 * A tree mounted with `Renderer.mount` directly isn't registered: `settle`
 * runs its work, but doesn't wait for its runs and fetches, report its crash
 * or restore its controlled properties.
 *
 * When the budget runs out, `settle` fails with a `SettleError` holding the
 * log's tail and what is pending. A crashed root fails it with `RootCrashed`,
 * an unhandled child failure with `ChildFailed` and a query problem with
 * `ProblemsError`, unless `expectFailure` or `expectProblem` took it.
 *
 * @stability experimental
 * @category combinators
 * @since 0.1.0
 */
export const settle = /*#__PURE__*/Effect.gen(function* () {
  const testHost = yield* TestHost;
  yield* drainAll(testHost);
  for (const tree of testHost.trees()) {
    // After the flush, so an accepted edit isn't undone.
    if (tree.container !== undefined) restoreControlled(tree.container);
    const cause = tree.crashed();
    if (cause !== undefined) {
      return yield* new RootCrashed({
        path: tree.path,
        cause
      });
    }
  }
  const failures = testHost.failures();
  if (failures.length > 0) return yield* new ChildFailed({
    failures
  });
  const problems = testHost.problems();
  if (problems.length > 0) {
    return yield* new TestQuery.ProblemsError({
      problems
    });
  }
});
const drainAll = /*#__PURE__*/Effect.fnUntraced(function* (testHost) {
  // Count tasks run by the scheduler during waits against the same budget.
  const limit = testHost.ran() + testHost.budget;
  let quiet = 0;
  while (true) {
    const ran = testHost.ran();
    if (testHost.busy()) {
      quiet = 0;
      if (!testHost.drain(limit - ran)) return yield* exhausted(testHost);
      continue;
    }
    // Pending work may be waiting on either TestClock or a Promise; both get grace.
    const pending = testHost.pending();
    const grace = pending.length > 0 ? 3 : ran === (settledAt.get(testHost) ?? 0) ? 0 : 1;
    if (quiet >= grace) break;
    yield* nextMacrotask;
    if (testHost.ran() > limit) return yield* exhausted(testHost);
    if (testHost.ran() !== ran) quiet = 0;else if (!pending.some(pending => pending._tag === "Load")) quiet++;
  }
  settledAt.set(testHost, testHost.ran());
});
const exhausted = testHost => {
  const log = testHost.log.entries().slice(-20);
  const pending = testHost.pending();
  return new SettleError({
    message: [`TestHost.settle ran ${testHost.budget} tasks and work is still being scheduled.`, "Last log entries:", formatLog(log), "Pending:", pending.length === 0 ? "  (none)" : pending.map(describePending).join("\n")].join("\n"),
    pending,
    log
  });
};
const describePending = pending => pending._tag === "Command" ? `  ${pending.path} ${pending.name} (${pending.status})` : pending._tag === "Load" ? `  ${pending.path} load ${pending.name}` : `  ${pending.path} fetch ${pending.query} ${pending.logKey} (${pending.status}, ${pending.trigger})`;
/**
 * Sets the host's `Query.Visibility`, which every mount on it reads. It
 * starts true. Going from false to true, while online, refetches every
 * watched entry that is stale or whose interval elapsed.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const setVisible = visible => TestHost.useSync(testHost => testHost.visibility.set(visible));
/**
 * Sets the host's `Query.Connectivity`, which every mount on it reads. It
 * starts true. Going from false to true, while visible, refetches every
 * watched entry that is stale or whose interval elapsed.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const setOnline = online => TestHost.useSync(testHost => testHost.connectivity.set(online));
/**
 * Returns the problems reported on this host that no `expectProblem` took.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const problems = /*#__PURE__*/TestHost.useSync(testHost => testHost.problems());
/**
 * Takes every reported problem with the given tag, so it no longer fails
 * `settle` or the test, and returns them.
 *
 * **Gotchas**
 *
 * Dies when no problem with that tag was reported.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const expectProblem = tag => TestHost.useSync(testHost => testHost.expectProblem(tag));
/**
 * Takes every unhandled child failure at `path`, so it no longer fails
 * `settle` or the test, and returns them.
 *
 * **Details**
 *
 * Call it when a test fails a child on purpose and its parent gives it
 * neither `onFailure` nor a `fallback` that renders: the step or `settle`
 * after the failure fails with `ChildFailed`, and later ones pass once it's
 * taken. A fallback that throws is a failure `in` `"fallback"`.
 *
 * A root's crash is `RootCrashed`, not a child failure, and neither is a
 * failed `Component.lazy` load.
 *
 * **Gotchas**
 *
 * Dies when no child failed at `path`.
 *
 * @stability experimental
 * @category testing
 * @since 0.1.0
 */
export const expectFailure = path => TestHost.useSync(testHost => testHost.expectFailure(path));
const summary = value => {
  if (typeof value === "object" && value !== null && "_tag" in value) {
    return String(value._tag);
  }
  try {
    const json = JSON.stringify(MessageLog.structural(value));
    return json.length > 60 ? json.slice(0, 57) + "..." : json;
  } catch {
    return String(value);
  }
};
/**
 * Formats log entries one per line, for test failures.
 *
 * @stability experimental
 * @category formatting
 * @since 0.1.0
 */
export const formatLog = entries => entries.map(entry => "  " + formatEntry(entry)).join("\n");
/**
 * Formats log entries as a timeline: each fact on its own line, in the order
 * they happened, with the entries that follow from it indented under it.
 *
 * **Details**
 *
 * A fact is an entry without `causedBy`: a message from a DOM event, a
 * Command's result, a Subscription, `root.send` or `root.setProps`, a query
 * result, a Layer build or a run ending. The entries under it are what the
 * tree did about it, in the order they were logged: the messages its `update`
 * sent on, the props, mounts and unmounts of its render, the runs it stopped
 * and the fetches its render started. See `MessageLog.Base`.
 *
 * An entry is listed under its fact even when the flush that logged it ran
 * after later facts, so its number can be higher than the next fact's. An
 * entry whose fact isn't among `entries`, as when a ring buffer dropped it,
 * is listed as a fact, with `(after #n)` naming the missing one.
 *
 * **Example** (Printing what a click did)
 *
 * ```ts
 * import { TestHost } from "@effect/ui/testing"
 *
 * declare const root: TestHost.TestRoot<unknown, unknown, unknown>
 *
 * console.log(TestHost.formatTimeline(root.log()))
 * // #7 /Parent Update Inc (dispatch)
 * //     #8 /Parent/Child[child] PropsChanged
 * // #9 /Parent/Child[child] Update Read (dom click)
 * ```
 *
 * @stability experimental
 * @category formatting
 * @since 0.1.0
 */
export const formatTimeline = entries => {
  const facts = new Map();
  for (const entry of entries) {
    if (entry.causedBy === undefined || !facts.has(entry.causedBy)) {
      facts.set(entry.seq, []);
    } else facts.get(entry.causedBy).push(entry);
  }
  const lines = [];
  for (const entry of entries) {
    const followed = facts.get(entry.seq);
    if (followed === undefined) continue;
    lines.push(formatEntry(entry) + (entry.causedBy === undefined ? "" : ` (after #${entry.causedBy})`));
    for (const consequence of followed) {
      lines.push("    " + formatEntry(consequence));
    }
  }
  return lines.join("\n");
};
const formatEntry = entry => {
  const head = `#${entry.seq}${"path" in entry ? ` ${entry.path}` : ""} ${entry._tag}`;
  switch (entry._tag) {
    case "Update":
      {
        const source = entry.source;
        const from = source._tag === "DomEvent" ? `dom ${source.name}` : source._tag === "Command" ? `command ${source.name}` : source._tag === "Subscription" ? `subscription ${source.key}` : source._tag === "Query" ? `query ${source.name}` : source._tag === "Emit" ? `emit from ${source.path}` : source._tag === "Failure" ? `failure of ${source.path}` : source._tag === "Send" ? `send from ${source.path}` : source._tag === "Shared" ? `shared ${source.name} from ${source.path}` : source._tag === "Collected" ? "collected" : source._tag === "Mount" ? `mount ${source.name}` : "dispatch";
        const commands = entry.commands.length === 0 ? "" : ` -> ${entry.commands.map(c => c.name).join(", ")}`;
        const events = entry.events.length === 0 ? "" : ` events ${entry.events.map(summary).join(", ")}`;
        const sends = entry.sends.length === 0 ? "" : ` sends ${entry.sends.map(send => `${keyOf(send.owner).name} ${summary(send.message)}`).join(", ")}`;
        return `${head} ${summary(entry.message)} (${from})${commands}${events}${sends}`;
      }
    case "Mounted":
      return `${head}${entry.commands.length === 0 ? "" : ` -> ${entry.commands.map(c => c.name).join(", ")}`}`;
    case "Failed":
      return `${head} in ${entry.in}${entry.name === undefined ? "" : ` (${entry.name})`}${entry.update === undefined ? "" : ` of ${summary(entry.update.message)}`}: ${entry.cause.toString().split("\n")[0]}`;
    case "SubscriptionStarted":
    case "SubscriptionStopped":
      return `${head} ${entry.key}`;
    case "CommandEnded":
      return `${head} ${entry.name}${entry.silent ? " (silent)" : ""}${entry.waitEnded === undefined ? "" : ` (wait ${entry.waitEnded})`}`;
    case "MountEnded":
      return `${head} ${entry.name} (${entry.reason})${entry.silent ? " (silent)" : ""}`;
    case "MountStarted":
    case "CommandStarted":
      return `${head} ${entry.name}`;
    case "CommandInterrupted":
      return `${head} ${entry.name} (${entry.reason})`;
    case "CommandAwaiting":
      return `${head} ${entry.name} on ${entry.entries.map(awaited => `${awaited.query} ${awaited.logKey}`).join(", ")}`;
    case "CommandDropped":
      return `${head} ${entry.name} (${entry.reason})`;
    case "SendDropped":
      return `${head} ${entry.owner}`;
    case "FetchStarted":
      return `${head} ${entry.query} ${entry.logKey} (${entry.trigger}${entry.restart ? ", restart" : ""})`;
    default:
      return head;
  }
};
/**
 * Stands in for a feature in a `Play` or a runtime test: it renders a `<stub>` element
 * with a `data-stub` attribute naming the feature, records the props it gets,
 * and emits what the test sends.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const stub = feature => {
  const name = feature[Feature.TypeId].name;
  const seen = [];
  const listeners = new Set();
  const Emit = Schema.TaggedStruct("~@effect/ui/TestHost/Emit", {
    events: feature.events
  });
  const component = Component.define({
    name,
    props: feature.props,
    model: Schema.Number,
    message: Emit,
    events: feature.events
  }).make({
    init: () => 0,
    update: ($, message) => $.set($.model + 1).emit(message.events),
    view: h => {
      if (seen.length === 0 || seen[seen.length - 1] !== h.props) {
        seen.push(h.props);
      }
      return h.el("stub").attr("data-stub", name);
    },
    subscriptions: () => [Subscription.make("stub", Stream.callback(queue => Effect.acquireRelease(Effect.sync(() => {
      const listener = events => {
        Queue.offerUnsafe(queue, Emit.make({
          events
        }));
      };
      listeners.add(listener);
      return listener;
    }), listener => Effect.sync(() => listeners.delete(listener)))))]
  });
  return {
    layer: feature.toLayer(component),
    props: () => seen,
    emit: events => {
      for (const listener of listeners) listener(events);
    }
  };
};
//# sourceMappingURL=TestHost.js.map