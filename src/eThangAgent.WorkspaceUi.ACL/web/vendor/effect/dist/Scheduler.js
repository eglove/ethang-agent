/**
 * Controls how runnable Effect fiber tasks are dispatched.
 *
 * A scheduler decides how tasks are queued, when queued tasks run, and when a
 * fiber should pause so other work can continue. This module includes the
 * scheduler service reference, the default `MixedScheduler`, dispatcher types
 * for queued tasks, and references for tuning or disabling automatic scheduler
 * yields.
 *
 * @stability stable
 * @since 2.0.0
 */
import * as Context from "./Context.js";
import { defaultMaxOpsBeforeYield, defaultPreventSchedulerYield, MaxOpsBeforeYieldKey, PreventSchedulerYieldKey, SchedulerKey } from "./internal/fiberCachedKeys.js";
let defaultScheduler;
/**
 * The scheduler of fibers whose context provides none. `Scheduler` resolves to
 * the same instance, so a fiber and `Context.get` agree on the scheduler in use.
 *
 * @internal
 */
export const getDefaultScheduler = () => defaultScheduler ??= new MixedScheduler();
/**
 * Context reference for the scheduler used by the Effect runtime.
 *
 * **When to use**
 *
 * Use when you need to replace scheduling behavior globally in tests or runtime
 * setup, such as forcing deterministic task dispatch.
 *
 * **Details**
 *
 * The default value creates a `MixedScheduler`. Provide this service to
 * customize execution mode, task dispatching, or yield behavior.
 *
 * @stability stable
 * @category services
 * @since 2.0.0
 */
export const Scheduler = /*#__PURE__*/Context.shareDefaultValue(/*#__PURE__*/Context.Reference(SchedulerKey, {
  defaultValue: () => new MixedScheduler()
}), getDefaultScheduler);
const setMicrotask = f => {
  let cancelled = false;
  Promise.resolve().then(() => {
    if (!cancelled) f();
  });
  return () => {
    cancelled = true;
  };
};
// Browsers clamp nested `setTimeout(f, 0)` calls to 4ms, so a fiber that
// yields repeatedly would wait that long on every yield. The Prioritized Task
// Scheduling API queues an unclamped task, in FIFO order with other tasks of
// the same priority.
const postTask = (scheduler, f) => {
  let cancelled = false;
  scheduler.postTask(() => {
    if (cancelled) return;
    try {
      f();
    } catch (error) {
      // A throw here would reject the promise `postTask` returns and be
      // reported as an unhandled rejection. Rethrow it from a timer, so it is
      // an uncaught error as it is with `setTimeout`.
      setTimeout(() => {
        throw error;
      }, 0);
    }
  });
  return () => {
    cancelled = true;
  };
};
let channel;
const makeChannel = () => {
  const tasks = [];
  const {
    port1,
    port2
  } = new MessageChannel();
  port1.onmessage = () => tasks.shift()();
  return {
    postTask(task) {
      port2.postMessage(0);
      tasks.push(task);
    }
  };
};
const setTimer = typeof globalThis.setImmediate === "function" ? f => {
  // @ts-ignore
  const timer = globalThis.setImmediate(f);
  // @ts-ignore
  return () => globalThis.clearImmediate(timer);
} : f => {
  const scheduler = globalThis.scheduler;
  if (typeof scheduler?.postTask === "function") return postTask(scheduler, f);
  // Pages and dedicated workers have `onmessage`; Cloudflare Workers do not, and
  // stay on timers, which are unclamped there and throw in global scope to
  // trigger the microtask fallback in `setImmediate` below.
  if ("onmessage" in globalThis && typeof MessageChannel === "function") {
    return postTask(channel ??= makeChannel(), f);
  }
  const timer = setTimeout(f, 0);
  return () => clearTimeout(timer);
};
/**
 * Schedules `f` for the next macrotask and returns a cancellation function.
 *
 * Falls back to a microtask if the host rejects timer setup, as Cloudflare
 * Workers can at module load.
 *
 * @internal
 */
export const setImmediate = f => {
  try {
    return setTimer(f);
  } catch {
    return setMicrotask(f);
  }
};
/**
 * Provides a scheduler implementation that batches queued tasks and dispatches them by
 * priority.
 *
 * **When to use**
 *
 * Use when you need the default runtime scheduler directly, including a
 * scheduler that batches queued work by priority and preserves FIFO order within
 * each priority.
 *
 * **Details**
 *
 * `MixedScheduler` supports synchronous and asynchronous execution modes, uses
 * operation counts to decide when fibers should yield, and is the default
 * scheduler implementation.
 *
 * **Gotchas**
 *
 * On Cloudflare Workers, request-owned scheduler timers can be discarded,
 * leaving shared fibers suspended. Use `new MixedScheduler("sync")` for the
 * whole application; see `HttpRouter.toWebHandler` for a recipe.
 * Sync mode does not yield to the event loop: CPU-heavy work delays other
 * requests, and I/O-polling loops can exhaust the CPU limit. It does not fix
 * request-owned timers (such as `Effect.sleep`) or request-bound async contexts.
 *
 * @stability stable
 * @category models
 * @since 2.0.0
 */
export class MixedScheduler {
  executionMode;
  setImmediate;
  constructor(executionMode = "async", setImmediateFn) {
    this.executionMode = executionMode;
    this.setImmediate = setImmediateFn ?? (executionMode === "sync" ? setMicrotask : setImmediate);
  }
  /**
   * Returns whether the fiber has reached its operation budget and should yield.
   *
   * **When to use**
   *
   * Use to decide whether a fiber should yield after consuming its current
   * operation budget.
   *
   * @since 2.0.0
   */
  shouldYield(fiber) {
    return fiber.currentOpCount >= fiber.cache.maxOpsBeforeYield;
  }
  /**
   * Creates a dispatcher that schedules work through this scheduler.
   *
   * **When to use**
   *
   * Use when you need a standalone dispatcher from a scheduler instance, for
   * example in tests that enqueue tasks and then flush them deterministically.
   *
   * @since 4.0.0
   */
  makeDispatcher() {
    return new MixedSchedulerDispatcher(this.setImmediate);
  }
}
class MixedSchedulerDispatcher {
  // Sorted by priority, each bucket holding its tasks in FIFO order
  buckets = [];
  running = undefined;
  setImmediate;
  constructor(setImmediateFn) {
    this.setImmediate = setImmediateFn;
  }
  /**
   * @since 2.0.0
   */
  scheduleTask(task, priority) {
    const buckets = this.buckets;
    let index = 0;
    while (index < buckets.length && buckets[index][0] < priority) index++;
    if (index === buckets.length) {
      buckets.push([priority, [task]]);
    } else if (buckets[index][0] === priority) {
      buckets[index][1].push(task);
    } else {
      buckets.splice(index, 0, [priority, [task]]);
    }
    this.running ??= this.setImmediate(this.afterScheduled);
  }
  /**
   * @since 2.0.0
   */
  afterScheduled = () => {
    this.running = undefined;
    this.runTasks();
  };
  /**
   * @since 2.0.0
   */
  runTasks() {
    const buckets = this.buckets;
    this.buckets = [];
    for (let i = 0; i < buckets.length; i++) {
      const toRun = buckets[i][1];
      for (let j = 0; j < toRun.length; j++) {
        toRun[j]();
      }
    }
  }
  /**
   * @since 2.0.0
   */
  flush() {
    while (this.buckets.length > 0) {
      this.running?.();
      this.running = undefined;
      this.runTasks();
    }
  }
}
/**
 * Context reference that controls the maximum number of operations a fiber
 * can perform before yielding control back to the scheduler.
 *
 * **When to use**
 *
 * Use to tune scheduler fairness for CPU-bound fibers by changing the scheduler
 * operation budget that triggers a yield.
 *
 * **Details**
 *
 * The default value is `2048` operations, which balances performance and
 * fairness by helping prevent long-running fibers from monopolizing the
 * execution thread.
 *
 * @see {@link PreventSchedulerYield} for bypassing scheduler yield checks entirely rather than tuning the operation budget
 *
 * @stability stable
 * @category services
 * @since 4.0.0
 */
export const MaxOpsBeforeYield = /*#__PURE__*/Context.Reference(MaxOpsBeforeYieldKey, {
  defaultValue: () => defaultMaxOpsBeforeYield
});
/**
 * Context reference that controls whether the runtime should bypass scheduler
 * yield checks. When set to `true`, the fiber run loop won't call
 * `Scheduler.shouldYield`.
 *
 * **When to use**
 *
 * Use to bypass scheduler yield checks for controlled runtime workloads where
 * cooperative yielding should be disabled.
 *
 * **Gotchas**
 *
 * Setting this reference to `true` can let long-running fibers monopolize the
 * JavaScript thread.
 *
 * @see {@link MaxOpsBeforeYield} for tuning yield frequency without disabling yield checks
 * @see {@link Scheduler} for providing custom scheduler yield behavior
 *
 * @stability stable
 * @category services
 * @since 4.0.0
 */
export const PreventSchedulerYield = /*#__PURE__*/Context.Reference(PreventSchedulerYieldKey, {
  defaultValue: () => defaultPreventSchedulerYield
});
//# sourceMappingURL=Scheduler.js.map