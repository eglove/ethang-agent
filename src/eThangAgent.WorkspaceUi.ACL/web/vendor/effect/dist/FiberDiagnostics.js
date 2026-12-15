/**
 * Tracks live fibers, their parents and waits, lifecycle events, and defects
 * from fibers that ended without an observed waiter.
 *
 * A `FiberDiagnostics` is a {@link Supervisor.Supervisor}. Install it with
 * `Effect.withSupervisor` around `main` to observe the main fiber and its
 * descendants. Then use:
 *
 * - {@link snapshot} to inspect live fibers in start order.
 * - {@link stats} to count fibers by state and observed lifecycle events.
 * - {@link watch} to report quiet periods.
 * - {@link settle} before checking which fibers a region left running.
 * - {@link unjoinedDefects} to inspect defects from fibers without waiters.
 *
 * Snapshots contain fibers and wait primitives; callers decide how to render
 * them. A fiber's `id` matches its log entries. Its `context` holds
 * `Effect.fn` frames (`References.CurrentStackFrame`), spans and log
 * annotations. Wait primitives may describe themselves through `toJSON`
 * (see `Inspectable`).
 *
 * **Reading a stall**
 *
 * {@link watch} reports that no observed fiber started, blocked, unblocked
 * or ended for at least `quietFor` of real time. A quiet period does not prove
 * a deadlock. Interpret the snapshot passed to `onStall`:
 *
 * | Snapshot once quiet | Interpretation |
 * |:--|:--|
 * | Any fiber `Running` | At least one fiber is not waiting. Computation and repeated yields may produce no lifecycle events. |
 * | None `Running`, some `Pending` | At least one fiber is waiting on an external operation, such as I/O, a live timer or a promise. It may still finish. |
 * | All `Blocked` | Fibers are waiting on known primitives. External callbacks or scheduled wake-ups may still unblock them. |
 *
 * For example: a `Stream.callback` producer or a `setTimeout` completing a
 * `Deferred` can unblock a fiber. A `Queue` or `Semaphore` wake-up may also
 * be scheduled already. Under `TestClock`, check `blockedOn` for a sleep
 * latch that needs the test clock to advance.
 *
 * **Example** (Listing the fibers of a program on a signal)
 *
 * ```ts
 * import { Context, Effect, Fiber, FiberDiagnostics, Formatter, References } from "effect"
 *
 * declare const main: Effect.Effect<void>
 *
 * const doing = (entry: FiberDiagnostics.FiberState): string => {
 *   switch (entry._tag) {
 *     case "Running":
 *       return "running"
 *     case "Pending":
 *       return "waits outside the program"
 *     case "Blocked":
 *       return Fiber.isFiber(entry.blockedOn)
 *         ? `waits for #${entry.blockedOn.id}`
 *         : `waits on ${Formatter.format(entry.blockedOn)}`
 *   }
 * }
 *
 * const describe = (entry: FiberDiagnostics.FiberState) => {
 *   const name = Context.get(entry.fiber.context, References.CurrentStackFrame)?.name ?? "unnamed"
 *   return `#${entry.fiber.id} ${name}: ${doing(entry)}`
 * }
 *
 * const diagnostics = FiberDiagnostics.makeUnsafe()
 * process.on("SIGUSR2", () => {
 *   console.error(FiberDiagnostics.snapshotUnsafe(diagnostics).map(describe).join("\n"))
 * })
 * Effect.runFork(Effect.withSupervisor(main, diagnostics))
 * ```
 *
 * **Gotchas**
 *
 * - It holds every live fiber, and so what each one waits on, until the
 *   fiber ends. A fiber blocked forever stays in {@link snapshot}, even when
 *   nothing else refers to it.
 * - A fiber's defect counts as unjoined when it ends with at least one `Die`
 *   and no observed fiber was blocked on it at that moment (`Fiber.join`,
 *   `await`, `joinAll`, `awaitAll`, `race`, or a concurrent `forEach`). Typed
 *   failures and interrupts never count.
 * - A join after the fiber died returns its stored exit without blocking, so
 *   it isn't seen and that defect is still listed. Waiting is also not
 *   handling: a fiber that was awaited and whose exit was then ignored is not
 *   listed.
 * - A defect in the region's own fiber is listed when its waiter is outside
 *   the observed region. Pass `{ except: exit.cause }` to
 *   {@link unjoinedDefects} to exclude defects already in the result.
 * - The most recent 100 unjoined defect entries are retained. Each holds
 *   `fiberId` and `cause`, not the fiber. Reads do not clear the entries.
 *
 * @stability experimental
 * @since 4.2.1
 */
import * as Cause from "./Cause.js";
import * as Duration from "./Duration.js";
import * as Effect from "./Effect.js";
import { dual } from "./Function.js";
import { PipeInspectableProto } from "./internal/core.js";
import { monotonicNowNanos } from "./internal/effect.js";
import * as Predicate from "./Predicate.js";
import { setImmediate } from "./Scheduler.js";
const TypeId = "~effect/FiberDiagnostics";
// -------------------------------------------------------------------------------------
// guards
// -------------------------------------------------------------------------------------
/**
 * Checks whether a value is a {@link FiberDiagnostics}.
 *
 * @stability experimental
 * @category guards
 * @since 4.2.1
 */
export const isFiberDiagnostics = u => Predicate.hasProperty(u, TypeId);
const maxDefects = 100;
const isAwaited = (live, fiber) => {
  for (const record of live.values()) {
    const blockedOn = record.blockedOn;
    if (blockedOn === undefined) continue;
    if (blockedOn === fiber) return true;
    if (blockedOn instanceof Set) {
      if (blockedOn.has(fiber)) return true;
    } else if (Array.isArray(blockedOn) && blockedOn.includes(fiber)) {
      return true;
    }
  }
  return false;
};
const Proto = {
  [TypeId]: TypeId,
  ...PipeInspectableProto,
  toJSON() {
    return {
      _id: "FiberDiagnostics",
      ...statsUnsafe(this)
    };
  },
  onStart(fiber, parent) {
    // An observed parent is still live when it forks.
    const seen = parent !== undefined && this.live.has(parent);
    this.live.set(fiber, {
      parent: seen ? parent : undefined,
      _tag: "Running",
      blockedOn: undefined
    });
    this.started++;
    this.changes++;
  },
  onEnd(fiber, exit) {
    if (!this.live.delete(fiber)) return;
    this.changes++;
    if (exit._tag === "Success" || !Cause.hasDies(exit.cause) || isAwaited(this.live, fiber)) return;
    if (this.defects.length === maxDefects) this.defects.shift();
    this.defects.push({
      fiberId: fiber.id,
      cause: exit.cause
    });
  },
  onBlock(fiber, blockedOn) {
    const record = this.live.get(fiber);
    if (record === undefined) return;
    record._tag = blockedOn === undefined ? "Pending" : "Blocked";
    record.blockedOn = blockedOn;
    this.changes++;
  },
  onUnblock(fiber) {
    const record = this.live.get(fiber);
    if (record === undefined || record._tag === "Running") return;
    record._tag = "Running";
    record.blockedOn = undefined;
    this.changes++;
  }
};
/**
 * Creates a {@link FiberDiagnostics}, to install like any Supervisor.
 *
 * **When to use**
 *
 * Use when no Effect runs yet, for example to install it around `main`.
 * Inside an Effect, use {@link make}.
 *
 * @stability experimental
 * @category constructors
 * @since 4.2.1
 */
export const makeUnsafe = () => {
  const self = Object.create(Proto);
  self.live = new Map();
  self.defects = [];
  self.started = 0;
  self.changes = 0;
  return self;
};
/**
 * Creates a {@link FiberDiagnostics}, to install like any Supervisor.
 *
 * **Example** (Finding the fibers a region left running)
 *
 * ```ts import.meta.vitest
 * import { Effect, FiberDiagnostics } from "effect"
 *
 * const program = Effect.gen(function*() {
 *   const diagnostics = yield* FiberDiagnostics.make()
 *   yield* Effect.withSupervisor(Effect.forkDetach(Effect.never), diagnostics)
 *   yield* FiberDiagnostics.settle(diagnostics)
 *   return (yield* FiberDiagnostics.snapshot(diagnostics)).length
 * })
 *
 * await Effect.runPromise(program) // => 1
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 4.2.1
 */
export const make = () => Effect.sync(makeUnsafe);
// -------------------------------------------------------------------------------------
// getters
// -------------------------------------------------------------------------------------
const impl = self => self;
/**
 * Returns the current live fibers and their states in start order.
 *
 * **When to use**
 *
 * Use when an Effect can't run: in a signal handler, a timer, or the
 * callback of a stuck program. Elsewhere, use {@link snapshot}.
 *
 * @stability experimental
 * @category getters
 * @since 4.2.1
 */
export const snapshotUnsafe = self => {
  const states = [];
  for (const [fiber, {
    _tag,
    blockedOn,
    parent
  }] of impl(self).live) {
    states.push(_tag === "Blocked" ? {
      _tag,
      fiber,
      parent,
      blockedOn: blockedOn
    } : {
      _tag,
      fiber,
      parent
    });
  }
  return states;
};
/**
 * Reads live fibers and their states in start order when executed.
 * See {@link FiberState}.
 *
 * **Example** (Finding what a fiber waits on)
 *
 * ```ts import.meta.vitest
 * import { Effect, FiberDiagnostics, Queue } from "effect"
 *
 * const program = Effect.gen(function*() {
 *   const diagnostics = yield* FiberDiagnostics.make()
 *   const queue = yield* Queue.make<number>()
 *   yield* Effect.withSupervisor(Effect.forkDetach(Queue.take(queue)), diagnostics)
 *   yield* Effect.yieldNow
 *   const [taker] = yield* FiberDiagnostics.snapshot(diagnostics)
 *   return taker._tag === "Blocked" && taker.blockedOn === queue
 * })
 *
 * await Effect.runPromise(program) // => true
 * ```
 *
 * @stability experimental
 * @category getters
 * @since 4.2.1
 */
export const snapshot = self => Effect.sync(() => snapshotUnsafe(self));
/**
 * Returns the current fiber and lifecycle event counts. See {@link Stats}.
 *
 * @stability experimental
 * @category getters
 * @since 4.2.1
 */
export const statsUnsafe = self => {
  const {
    changes,
    live,
    started
  } = impl(self);
  const counts = {
    Running: 0,
    Blocked: 0,
    Pending: 0
  };
  for (const record of live.values()) counts[record._tag]++;
  return {
    started,
    changes,
    running: counts.Running,
    blocked: counts.Blocked,
    pending: counts.Pending
  };
};
/**
 * Reads fiber and lifecycle event counts when executed. See {@link Stats}.
 *
 * @stability experimental
 * @category getters
 * @since 4.2.1
 */
export const stats = self => Effect.sync(() => statsUnsafe(self));
/**
 * Returns up to 100 recent causes from fibers that ended with defects
 * while no observed fiber was waiting on them.
 *
 * **Details**
 *
 * Each entry holds the fiber's `fiberId` and full `cause` (suitable for
 * `Cause.pretty`). `except` drops entries whose defects are all present in
 * the given cause, for example the exit of the main fiber, which has its own
 * report. Reads do not clear the list. A join after the fiber died isn't seen
 * (see the module documentation).
 *
 * @stability experimental
 * @category getters
 * @since 4.2.1
 */
export const unjoinedDefectsUnsafe = /*#__PURE__*/dual(args => isFiberDiagnostics(args[0]), (self, options) => {
  const defects = impl(self).defects;
  if (options?.except === undefined) return defects.slice();
  const held = new Set();
  for (const reason of options.except.reasons) if (Cause.isDieReason(reason)) held.add(reason.defect);
  return defects.filter(entry => entry.cause.reasons.some(reason => Cause.isDieReason(reason) && !held.has(reason.defect)));
});
/**
 * The causes of fibers that died with at least one defect while no fiber it
 * sees was waiting on them. See {@link unjoinedDefectsUnsafe}.
 *
 * **Example** (Finding a defect nobody joined)
 *
 * ```ts import.meta.vitest
 * import { Cause, Effect, FiberDiagnostics } from "effect"
 *
 * const program = Effect.gen(function*() {
 *   const diagnostics = yield* FiberDiagnostics.make()
 *   yield* Effect.withSupervisor(Effect.forkDetach(Effect.die("boom")), diagnostics)
 *   yield* FiberDiagnostics.settle(diagnostics)
 *   const defects = yield* FiberDiagnostics.unjoinedDefects(diagnostics)
 *   return defects.map((entry) => Cause.squash(entry.cause))
 * })
 *
 * await Effect.runPromise(program) // => ["boom"]
 * ```
 *
 * @stability experimental
 * @category getters
 * @since 4.2.1
 */
export const unjoinedDefects = /*#__PURE__*/dual(args => isFiberDiagnostics(args[0]), (self, options) => Effect.sync(() => unjoinedDefectsUnsafe(self, options)));
// -------------------------------------------------------------------------------------
// waiting
// -------------------------------------------------------------------------------------
// Uses the default scheduler's task queue and microtask fallback.
const nextTurn = /*#__PURE__*/Effect.callback(resume => Effect.sync(setImmediate(() => resume(Effect.void))));
const allBlocked = live => {
  for (const record of live.values()) if (record._tag !== "Blocked") return false;
  return true;
};
/**
 * Gives finishing fibers up to 10 scheduler turns before checking for fibers
 * a region left running.
 *
 * **Details**
 *
 * Returns when no observed fibers remain, or after a turn with no lifecycle
 * changes and all remaining fibers {@link Blocked}. Otherwise, it stops
 * after 10 turns, even if fibers are still {@link Running} or {@link Pending}.
 *
 * Each turn waits for a macrotask. On hosts that reject timer setup, such as
 * Cloudflare Workers at module load, it waits for a microtask instead.
 *
 * @stability experimental
 * @category waiting
 * @since 4.2.1
 */
export const settle = /*#__PURE__*/Effect.fnUntraced(function* (self) {
  const tracker = impl(self);
  for (let turn = 0; turn < 10 && tracker.live.size > 0; turn++) {
    const changes = tracker.changes;
    yield* nextTurn;
    if (tracker.changes === changes && allBlocked(tracker.live)) return;
  }
});
const monotonicNow = () => Number(monotonicNowNanos()) / 1_000_000;
/**
 * Calls `onStall` with a {@link snapshot} after at least `quietFor` of real
 * time with live fibers and no observed start, block, unblock or end event.
 *
 * **Details**
 *
 * Reports once per quiet period. Another lifecycle event allows a new
 * report after the next quiet period. Uses host timers independently of
 * Effect's scheduler and clock, and unrefs the timer where supported.
 * The timer stops when the scope closes.
 *
 * Quiet time alone does not prove a deadlock. See **Reading a stall** in
 * the module documentation. The host event loop must be able to run timers
 * for reports to arrive.
 *
 * **Example** (Listing fibers after a quiet period)
 *
 * ```ts
 * import { Effect, FiberDiagnostics } from "effect"
 *
 * declare const work: Effect.Effect<void>
 *
 * const program = Effect.gen(function*() {
 *   const diagnostics = yield* FiberDiagnostics.make()
 *   yield* FiberDiagnostics.watch(diagnostics, {
 *     quietFor: "30 seconds",
 *     onStall: (snapshot) => {
 *       for (const entry of snapshot) {
 *         console.error(`#${entry.fiber.id} ${entry._tag}`)
 *       }
 *     }
 *   })
 *   yield* Effect.withSupervisor(work, diagnostics)
 * }).pipe(Effect.scoped)
 * ```
 *
 * @stability experimental
 * @category waiting
 * @since 4.2.1
 */
export const watch = /*#__PURE__*/dual(2, (self, options) => Effect.asVoid(Effect.acquireRelease(Effect.sync(() => {
  const tracker = impl(self);
  const quietFor = Duration.toMillis(options.quietFor);
  let seen = tracker.changes;
  let since = monotonicNow();
  let stalled = false;
  const handle = setInterval(() => {
    const now = monotonicNow();
    if (tracker.changes !== seen) {
      seen = tracker.changes;
      since = now;
      stalled = false;
    } else if (!stalled && tracker.live.size > 0 && now - since >= quietFor) {
      stalled = true;
      options.onStall(snapshotUnsafe(self));
    }
  }, Math.max(10, Math.min(1000, quietFor / 4)));
  handle.unref?.();
  return handle;
}), handle => Effect.sync(() => clearInterval(handle)))));
//# sourceMappingURL=FiberDiagnostics.js.map