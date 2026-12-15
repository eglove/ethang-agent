/**
 * Shares scoped resources across fibers.
 *
 * A `Pool<A, E>` acquires resource-backed values with a scoped effect, lets
 * fibers borrow them with `get`, can invalidate broken values, and releases all
 * acquired values when the pool scope closes. This module includes fixed-size
 * pools, pools that resize with a time-to-live policy, custom strategy pools,
 * per-item concurrency limits, and runtime state types used by pool strategies.
 *
 * @stability stable
 * @since 2.0.0
 */
import { Clock } from "./Clock.js";
import * as Context from "./Context.js";
import * as Duration from "./Duration.js";
import * as Effect from "./Effect.js";
import * as Fiber from "./Fiber.js";
import { constant, dual, identity } from "./Function.js";
import * as core from "./internal/core.js";
import * as internal from "./internal/effect.js";
import { pipeArguments } from "./Pipeable.js";
import { hasProperty } from "./Predicate.js";
import * as Queue from "./Queue.js";
import * as Scope from "./Scope.js";
import * as Semaphore from "./Semaphore.js";
const TypeId = "~effect/Pool";
const Acquire = /*#__PURE__*/Symbol();
const AcquireContext = /*#__PURE__*/Symbol();
const PoolClock = /*#__PURE__*/Symbol();
const Failures = /*#__PURE__*/Symbol();
const ResizePending = /*#__PURE__*/Symbol();
const Acquiring = /*#__PURE__*/Symbol();
const ReturnLease = /*#__PURE__*/Symbol();
/**
 * Returns `true` if the specified value is a `Pool`, `false` otherwise.
 *
 * **When to use**
 *
 * Use to validate unknown values at runtime boundaries before treating them as
 * `Pool` values.
 *
 * **Details**
 *
 * This predicate narrows the input to `Pool<unknown, unknown>`.
 *
 * @stability stable
 * @category guards
 * @since 2.0.0
 */
export const isPool = u => hasProperty(u, TypeId);
/**
 * Makes a new pool of the specified fixed size.
 *
 * **When to use**
 *
 * Use when you need a fixed-size pool with no growth or shrinkage.
 *
 * **Details**
 *
 * The pool is returned in a `Scope`, which governs the lifetime of the pool.
 * When the pool is shutdown because the `Scope` is closed, the individual
 * items allocated by the pool will be released in some unspecified order.
 *
 * By setting the `concurrency` parameter, you can control the level of concurrent
 * access per pool item. By default, the number of permits is set to `1`.
 *
 * `targetUtilization` determines when to create new pool items. It is a value
 * between 0 and 1, where 1 means only create new pool items when all the existing
 * items are fully utilized.
 *
 * A `targetUtilization` of 0.5 will create new pool items when the existing items are
 * 50% utilized.
 *
 * @see {@link makeWithTTL} for pools with min/max sizes and a TTL-based shrinking policy
 * @see {@link makeWithStrategy} for pools with a custom resizing and reclamation strategy
 * @stability stable
 * @category constructors
 * @since 2.0.0
 */
export const make = options => makeWithStrategy({
  ...options,
  min: options.size,
  max: options.size,
  strategy: strategyNoop
});
/**
 * Creates a scoped pool with minimum and maximum sizes and a time-to-live
 * policy for shrinking unused excess items.
 *
 * **When to use**
 *
 * Use to create an elastic scoped pool that can grow up to a maximum size and
 * later reclaim unused excess items.
 *
 * **Details**
 *
 * The returned pool requires `Scope`; when that scope is closed, allocated
 * items are released in an unspecified order. `concurrency` controls how many
 * fibers may use each pool item at once and defaults to `1`.
 *
 * `targetUtilization` controls when new items are created and is clamped by the
 * pool implementation. A value of `1` waits until existing items are fully
 * utilized before creating more items.
 *
 * `timeToLiveStrategy` defaults to `"usage"`, which expires idle, unreserved
 * excess items after `timeToLive` since their last borrower released them
 * (or acquisition if never borrowed). Items that only become excess or
 * unreserved after that deadline are retired within `timeToLive` of becoming
 * eligible.
 * `"creation"` measures from item creation instead.
 *
 * **Example** (Creating a connection pool)
 *
 * ```ts import.meta.vitest
 * import { Duration, Effect, Pool } from "effect"
 *
 * interface Connection {
 *   readonly execute: (sql: string) => Effect.Effect<ReadonlyArray<string>>
 *   readonly close: Effect.Effect<void>
 * }
 *
 * const acquireDBConnection = Effect.acquireRelease(
 *   Effect.succeed({
 *     execute: (sql) => Effect.succeed([`executed: ${sql}`]),
 *     close: Effect.void
 *   } satisfies Connection),
 *   (connection) => connection.close
 * )
 *
 * const program = Effect.scoped(
 *   Effect.flatMap(
 *     Pool.makeWithTTL({
 *       acquire: acquireDBConnection,
 *       min: 10,
 *       max: 20,
 *       timeToLive: Duration.seconds(60)
 *     }),
 *     (pool) => Effect.flatMap(Pool.get(pool), (connection) => connection.execute("select 1"))
 *   )
 * )
 *
 * await Effect.runPromise(program) // => ["executed: select 1"]
 * ```
 *
 * @stability stable
 * @category constructors
 * @since 2.0.0
 */
export const makeWithTTL = options => Effect.flatMap(options.timeToLiveStrategy === "creation" ? strategyCreationTTL(options.timeToLive) : strategyUsageTTL(options.timeToLive), strategy => makeWithStrategy({
  ...options,
  strategy
}));
/**
 * Creates a scoped pool using a custom resizing and reclamation strategy.
 *
 * **When to use**
 *
 * Use to build a pool whose item lifecycle is controlled by an explicit
 * `Strategy`, such as custom background resizing, replacement, or reclamation.
 *
 * **Details**
 *
 * The returned pool requires `Scope`; closing the scope shuts down the pool and
 * releases allocated items.
 *
 * @see {@link make} for fixed-size pools without custom resizing or reclamation
 * @see {@link makeWithTTL} for min/max pools that shrink excess items with a TTL policy
 * @see {@link Strategy} for the custom strategy contract consumed by this constructor
 *
 * @stability stable
 * @category constructors
 * @since 4.0.0
 */
export const makeWithStrategy = options => Effect.uninterruptibleMask(Effect.fnUntraced(function* (restore) {
  const services = yield* Effect.context();
  // A child scope keeps the pool usable in later finalizers of the outer scope
  const scope = Scope.forkUnsafe(Context.get(services, Scope.Scope));
  const acquire = Effect.updateContext(options.acquire, input => Context.merge(services, input));
  const concurrency = options.concurrency ?? 1;
  const config = {
    acquire,
    concurrency,
    isFixed: options.min === options.max,
    minSize: options.min,
    maxSize: options.max,
    strategy: options.strategy,
    targetUtilization: Math.min(Math.max(options.targetUtilization ?? 1, 0.1), 1)
  };
  const state = {
    scope,
    isShuttingDown: false,
    usage: 0,
    resizeSemaphore: Semaphore.makeUnsafe(1),
    items: new Set(),
    availableHead: undefined,
    availableTail: undefined,
    invalidated: new Set(),
    waiters: new Set()
  };
  const self = {
    [TypeId]: TypeId,
    [Acquire]: options.acquire,
    [AcquireContext]: services,
    [PoolClock]: yield* Clock,
    [Failures]: 0,
    [ResizePending]: false,
    [Acquiring]: 0,
    config,
    state,
    pipe() {
      return pipeArguments(this, arguments);
    }
  };
  yield* Scope.addFinalizer(scope, shutdown(self));
  if (config.minSize > 0) {
    yield* Effect.tap(Effect.forkDetach(restore(resize(self)), {
      startImmediately: true
    }), fiber => Scope.addFinalizer(scope, Fiber.interrupt(fiber)));
  }
  if (options.strategy !== strategyNoop) {
    yield* Effect.tap(Effect.forkDetach(restore(options.strategy.run(self))), fiber => Scope.addFinalizer(scope, Fiber.interrupt(fiber)));
  }
  return self;
}));
const shutdown = /*#__PURE__*/Effect.fnUntraced(function* (self) {
  if (self.state.isShuttingDown) return;
  self.state.isShuttingDown = true;
  const size = self.state.items.size;
  const semaphore = Semaphore.makeUnsafe(size);
  for (const item of self.state.items) {
    if (item.refCount > 0) {
      item.finalizer = Effect.tap(item.finalizer, semaphore.release(1));
      self.state.invalidated.add(item);
      yield* semaphore.take(1);
    } else {
      self.state.items.delete(item);
      removeAvailable(self, item);
      self.state.invalidated.delete(item);
      yield* item.finalizer;
    }
  }
  if (self.state.waiters.size > 0) {
    const waiters = Array.from(self.state.waiters);
    self.state.waiters.clear();
    for (const notify of waiters) notify();
  }
  yield* semaphore.take(size);
});
/**
 * Retrieves an item from the pool in a scoped effect.
 *
 * **When to use**
 *
 * Use to borrow a pooled resource for the lifetime of the current scope so it
 * is automatically returned when that scope closes.
 *
 * **Details**
 *
 * The returned effect waits for an available item when the pool is at capacity.
 * If acquiring a new item fails, the effect fails with the acquisition error.
 *
 * **Gotchas**
 *
 * Retrying a failed `get` can repeat the acquisition attempt.
 *
 * @see {@link invalidate} for removing an unhealthy item from future reuse
 *
 * @stability stable
 * @category getters
 * @since 2.0.0
 */
export const get = self => core.withFiber(fiber => {
  const state = self.state;
  if (state.isShuttingDown) return internal.interrupt;
  if (state.waiters.size === 0 && state.availableHead?.exit._tag === "Success") {
    state.usage++;
    if (self.config.isFixed || targetSize(self) <= activeSize(self)) {
      return leaseItem(self, state.availableHead, fiber);
    }
    state.usage--;
  }
  return getSlowWith(self, leaseItemWith);
});
/**
 * Borrows an item while an effect runs and returns it when the effect exits.
 *
 * **When to use**
 *
 * Use when an item is needed by one effect. Unlike `Effect.scoped` with
 * {@link get}, this avoids allocating a scope and registering a finalizer.
 *
 * **Example** (Running a single operation with a pooled item)
 *
 * ```ts import.meta.vitest
 * import { Effect, Pool } from "effect"
 *
 * const program = Effect.scoped(
 *   Effect.flatMap(
 *     Pool.make({ acquire: Effect.succeed("resource"), size: 2 }),
 *     (pool) => Pool.use(pool, (item) => Effect.succeed(item.length))
 *   )
 * )
 *
 * await Effect.runPromise(program) // => 8
 * ```
 *
 * @see {@link get} for borrowing an item for the lifetime of a scope
 *
 * @stability stable
 * @category combinators
 * @since 4.0.0
 */
export const use = /*#__PURE__*/dual(2, (self, f) => core.withFiber(fiber => {
  const state = self.state;
  if (state.isShuttingDown) return internal.interrupt;
  if (state.waiters.size === 0 && state.availableHead?.exit._tag === "Success") {
    state.usage++;
    if (self.config.isFixed || targetSize(self) <= activeSize(self)) {
      return useItem(self, state.availableHead, f, fiber);
    }
    state.usage--;
  }
  return getSlowWith(self, (self, item, fiber, restore) => useItem(self, item, f, fiber, restore));
}));
// Count the lease and install its release in the same step.
const useItem = (self, item, f, fiber, restore) => {
  leaseItemBookkeeping(self, item);
  internal.onExitUnsafe(fiber, item[ReturnLease]);
  let body;
  try {
    body = f(item.exit.value);
  } catch (defect) {
    return core.exitDie(defect);
  }
  return restore !== undefined ? restore(body) : body;
};
const getSlowWith = (self, lease) => internal.uninterruptibleMask(restore => {
  const state = self.state;
  state.usage++;
  const waiter = makeWaiter();
  const wait = internal.flatMap(internal.onError(restore(waitForItem(self, waiter)), () => core.withFiber(fiber => {
    state.usage--;
    // Only a woken waiter is still registered here: one cancelled while
    // asleep already left. It passes its wake on, so the capacity it was
    // woken for is not stranded.
    if (state.waiters.delete(waiter)) wakeWaiters(self, fiber, 1);
    return internal.void;
  })), () => loop);
  const step = core.withFiber(fiber => {
    if (state.isShuttingDown) {
      state.usage--;
      return internal.interrupt;
    }
    // A borrower that has not waited yet queues behind the borrowers already
    // waiting. Waiters keep their place until they take an item, so this
    // also holds while a woken waiter has yet to run.
    if (state.waiters.size > 0 && !state.waiters.has(waiter)) {
      return wait;
    }
    // Replace failed slots only when the pool cannot grow.
    const item = firstHealthyAvailable(self) ?? (targetSize(self) <= activeSize(self) ? state.availableHead : undefined);
    if (item === undefined) {
      return wait;
    }
    if (item.exit._tag === "Failure") {
      // A failure kept since the last check is this borrower's; `wait` delivers it.
      if (waiter.failures !== self[Failures]) return wait;
      removeFailedItem(self, item);
      return loop;
    }
    state.waiters.delete(waiter);
    return lease(self, item, fiber, restore);
  });
  const loop = internal.suspend(() => {
    if (state.isShuttingDown) {
      state.usage--;
      return internal.interrupt;
    }
    const impl = self;
    waiter.failures = impl[Failures];
    // A pending resize has yet to read the target, so it will count this
    // borrower. A running one may not.
    if (impl[ResizePending] || targetSize(self) <= activeSize(self)) return step;
    impl[ResizePending] = true;
    return internal.flatMap(Effect.forkIn(Effect.interruptible(resize(self, impl[Failures])), state.scope), () => step);
  });
  return loop;
});
const leaseItemBookkeeping = (self, item) => {
  item.refCount++;
  if (item.refCount >= self.config.concurrency) {
    removeAvailable(self, item);
  }
};
const removeFailedItem = (self, item) => {
  self.state.items.delete(item);
  self.state.invalidated.delete(item);
  removeAvailable(self, item);
};
const leaseItem = (self, item, fiber) => {
  leaseItemBookkeeping(self, item);
  const scope = Context.getUnsafe(fiber.context, Scope.Scope);
  const returnLease = item[ReturnLease];
  if (scope.state._tag === "Closed") {
    internal.onExitUnsafe(fiber, returnLease);
  } else {
    internal.scopeAddFinalizerUnsafe(scope, {}, returnLease);
  }
  return item.exit;
};
const leaseItemWith = (self, item, fiber) => leaseItem(self, item, fiber);
// Builds `[ReturnLease]`. It returns the effect left to run: the wake of a
// waiting borrower, the invalidation of an invalidated item, or `void`.
const makeReturnLease = (self, item) => {
  // An effect, because the wake is scheduled on the dispatcher of the fiber
  // that returns the lease.
  const wake = core.withFiberSucceed(fiber => wakeWaiters(self, fiber, 1));
  return () => {
    const state = self.state;
    item.refCount--;
    state.usage--;
    if (item.refCount === 0) {
      item.idleSince = self[PoolClock].currentTimeMillisUnsafe();
    }
    if (state.invalidated.has(item)) {
      return invalidatePoolItem(self, item);
    }
    // Every release frees one slot, so it can admit one waiter. Reacting only
    // to the saturated-to-unsaturated transition strands the rest: several
    // leases returning at once would wake a single waiter and leave the others
    // asleep against an item that has capacity for them. `addAvailable` is
    // idempotent, so re-adding an available item is free.
    if (item.refCount < self.config.concurrency) {
      addAvailableFront(self, item);
      if (state.waiters.size > 0) return wake;
    }
    return internal.void;
  };
};
const firstHealthyAvailable = self => {
  let item = self.state.availableHead;
  while (item !== undefined && item.exit._tag === "Failure") item = item.availableNext;
  return item;
};
// The failure count when each kept failure was recorded.
const failedAt = /*#__PURE__*/new WeakMap();
// The first kept failure recorded after `failures`.
const firstFailureAfter = (self, failures) => {
  let item = self.state.availableHead;
  while (item !== undefined && (failedAt.get(item) ?? 0) <= failures) item = item.availableNext;
  return item;
};
const makeWaiter = () => {
  const waiter = failure => {
    const resume = waiter.resume;
    if (resume === undefined) return;
    waiter.resume = undefined;
    resume(failure ?? internal.void);
  };
  waiter.resume = undefined;
  waiter.failures = 0;
  return waiter;
};
const waitForItem = (self, waiter) => internal.callbackNoSignal(resume => {
  const state = self.state;
  if (state.isShuttingDown || state.waiters.size === 0 && firstHealthyAvailable(self) !== undefined) {
    return resume(internal.void);
  }
  if (waiter.failures !== self[Failures]) {
    // An acquisition failed since the last check: take the kept failure, or
    // check the pool again.
    const failed = firstFailureAfter(self, waiter.failures);
    if (failed === undefined) return resume(internal.void);
    removeFailedItem(self, failed);
    return resume(failed.exit);
  }
  waiter.resume = resume;
  // Re-adding a registered waiter keeps its position.
  state.waiters.add(waiter);
  return internal.sync(() => {
    // Cancelled while asleep: leave at once, so no wake or failure is spent
    // on it. Cancelled after a wake: stay until the wake is passed on.
    if (waiter.resume !== undefined) {
      waiter.resume = undefined;
      state.waiters.delete(waiter);
    }
  });
}, self);
const wakeWaiters = (self, fiber, count) => {
  const waiters = self.state.waiters;
  if (waiters.size === 0) return;
  fiber.currentDispatcher.scheduleTask(() => {
    // Walk the live set, so a waiter that leaves during the walk does not use
    // up a wake. Skip waiters already woken, and stop once nothing is left to
    // take.
    let remaining = count;
    for (const notify of waiters) {
      if (remaining <= 0 || self.state.availableHead === undefined) break;
      if (notify.resume === undefined) continue;
      remaining--;
      notify();
    }
  }, 0);
};
const firstSleepingWaiter = self => {
  for (const notify of self.state.waiters) {
    if (notify.resume !== undefined) return notify;
  }
  return undefined;
};
// The borrower a failed acquisition is delivered to: the first one asleep,
// unless a healthy item can serve it instead.
const failureRecipient = self => firstHealthyAvailable(self) === undefined ? firstSleepingWaiter(self) : undefined;
// Reservations prevent reuse without extending the lifetime of borrowed items.
const reservations = /*#__PURE__*/new WeakMap();
/** Adds a freshly acquired item, which has no use behind it, at the back. */
const addAvailable = (self, item) => {
  if (item.isAvailable || reservations.has(item)) return;
  item.isAvailable = true;
  item.availablePrevious = self.state.availableTail;
  item.availableNext = undefined;
  if (self.state.availableTail !== undefined) {
    self.state.availableTail.availableNext = item;
  } else {
    self.state.availableHead = item;
  }
  self.state.availableTail = item;
};
/**
 * Returns a released item at the front, so the next borrow gets the one used
 * most recently. Borrowers take from the front, so the list runs warmest
 * first.
 *
 * Sending it to the back instead spreads a sequence of borrows evenly over
 * every item the pool has open. For a pool of connections that means none of
 * them is ever the hot one - each borrow lands on a peer that has been sitting
 * idle, losing whatever warmth it had - and it means `timeToLive` never
 * reclaims anything, because a pool that grew for one burst keeps every item
 * equally fresh forever. Under saturation the two orders agree, since every
 * item is checked out either way.
 */
const addAvailableFront = (self, item) => {
  if (item.isAvailable || reservations.has(item)) return;
  item.isAvailable = true;
  item.availablePrevious = undefined;
  item.availableNext = self.state.availableHead;
  if (self.state.availableHead !== undefined) {
    self.state.availableHead.availablePrevious = item;
  } else {
    self.state.availableTail = item;
  }
  self.state.availableHead = item;
};
const removeAvailable = (self, item) => {
  if (!item.isAvailable) return;
  item.isAvailable = false;
  if (item.availablePrevious !== undefined) {
    item.availablePrevious.availableNext = item.availableNext;
  } else {
    self.state.availableHead = item.availableNext;
  }
  if (item.availableNext !== undefined) {
    item.availableNext.availablePrevious = item.availablePrevious;
  } else {
    self.state.availableTail = item.availablePrevious;
  }
  item.availablePrevious = undefined;
  item.availableNext = undefined;
};
/**
 * Invalidates the specified item so the pool can remove it and reallocate the
 * item, lazily if needed.
 *
 * **When to use**
 *
 * Use to prevent a pooled item from being reused after it becomes unsuitable,
 * such as a stale connection or a resource that failed a health check.
 *
 * **Gotchas**
 *
 * The item is matched with strict equality. Passing an equivalent but different
 * object instance does nothing.
 *
 * @see {@link get} for retrieving scoped items from the pool
 *
 * @stability stable
 * @category combinators
 * @since 2.0.0
 */
export const invalidate = /*#__PURE__*/dual(2, (self, item) => Effect.suspend(() => {
  if (self.state.isShuttingDown) return Effect.void;
  for (const poolItem of self.state.items) {
    if (poolItem.exit._tag === "Success" && poolItem.exit.value === item) {
      poolItem.disableReclaim = true;
      return Effect.uninterruptible(invalidatePoolItem(self, poolItem));
    }
  }
  return Effect.void;
}));
/**
 * Reserves a leased item for exclusive use until the scope closes. This
 * removes the item's remaining capacity from the pool but does not wait
 * for existing leases to finish. It has no effect when per-item concurrency is
 * `1` or the pool does not contain the item.
 *
 * @see {@link get} for acquiring an item
 *
 * @stability stable
 * @category combinators
 * @since 4.0.0
 */
export const reserve = /*#__PURE__*/dual(2, (self, item) => Effect.asVoid(Effect.acquireRelease(Effect.sync(() => {
  if (self.config.concurrency === 1) return undefined;
  for (const poolItem of self.state.items) {
    if (poolItem.exit._tag !== "Success" || poolItem.exit.value !== item) continue;
    const existing = reservations.get(poolItem);
    if (existing === undefined) self.state.usage += self.config.concurrency - 1;
    reservations.set(poolItem, (existing ?? 0) + 1);
    removeAvailable(self, poolItem);
    return poolItem;
  }
  return undefined;
}), poolItem => core.withFiber(fiber => {
  if (poolItem === undefined) return internal.void;
  const remaining = (reservations.get(poolItem) ?? 1) - 1;
  if (remaining > 0) {
    reservations.set(poolItem, remaining);
    return internal.void;
  }
  reservations.delete(poolItem);
  self.state.usage -= self.config.concurrency - 1;
  if (!self.state.isShuttingDown && self.state.items.has(poolItem) && !self.state.invalidated.has(poolItem) && poolItem.refCount < self.config.concurrency) {
    addAvailableFront(self, poolItem);
    wakeWaiters(self, fiber, self.config.concurrency - poolItem.refCount);
  }
  return internal.void;
}))));
/**
 * Returns a snapshot of how many items are idle, in use, or being acquired
 * and how many borrowers are waiting.
 *
 * **When to use**
 *
 * Use to sample pool occupancy for metrics, such as connection counts for a
 * database driver.
 *
 * **Details**
 *
 * - `idle` and `used` count only successfully acquired items.
 * - `acquiring` counts acquisition effects from start until success, failure,
 *   or interruption. Queued acquisitions that have not started and reclaimed
 *   items do not count.
 * - An item is used while it has a borrower or a reservation, otherwise idle.
 * - An invalidated item counts as used until its last borrower returns it.
 *
 * **Gotchas**
 *
 * The replacement for an invalidated item is acquired while the old one is
 * still borrowed, so `idle + used + acquiring` can briefly exceed `max`. A
 * borrower that has been woken but has not yet taken its item is not counted
 * as pending. `pending` and `acquiring` are independent: a borrower waiting
 * on an acquisition contributes to both.
 *
 * `idle + used + acquiring === 0` means the pool holds and is opening no items,
 * not that every release finalizer has finished.
 *
 * @see {@link Stats} for the snapshot fields
 *
 * @stability unstable
 * @category getters
 * @since 4.0.0
 */
export const stats = self => Effect.sync(() => {
  let idle = 0;
  let used = 0;
  for (const item of self.state.items) {
    if (item.exit._tag !== "Success") continue;
    if (item.refCount > 0 || reservations.has(item)) used++;else idle++;
  }
  return {
    idle,
    used,
    acquiring: self[Acquiring],
    pending: self.state.waiters.size,
    min: self.config.minSize,
    max: self.config.maxSize
  };
});
const invalidatePoolItem = (self, poolItem) => Effect.suspend(() => {
  if (!self.state.items.has(poolItem)) {
    return Effect.void;
  } else if (poolItem.refCount === 0) {
    self.state.items.delete(poolItem);
    removeAvailable(self, poolItem);
    self.state.invalidated.delete(poolItem);
    return Effect.asVoid(Effect.flatMap(poolItem.finalizer, () => Effect.forkIn(Effect.interruptible(resize(self)), self.state.scope, {
      startImmediately: true
    })));
  }
  self.state.invalidated.add(poolItem);
  removeAvailable(self, poolItem);
  // An invalidated item stops counting towards the pool's active size, so the
  // pool is now below target and has to top itself back up. Waiting for the
  // last lease to be returned would strand anybody already queued: the item
  // they are waiting for is never coming back.
  return Effect.asVoid(Effect.forkIn(Effect.interruptible(resize(self)), self.state.scope, {
    startImmediately: true
  }));
});
// `failures` is the failure count when a borrower requested the resize or the
// previous pass ran. Startup and invalidation refills omit it.
const resize = (self, failures) => self.state.resizeSemaphore.withPermits(1)(resizeLoop(self, failures));
const resizeLoop = (self, failures) => Effect.suspend(() => {
  const impl = self;
  // The target read below counts every borrower so far.
  impl[ResizePending] = false;
  const active = activeSize(self);
  const target = targetSize(self);
  if (active >= target) return Effect.void;
  // After a failure, stop unless a borrower is asleep. The bump makes a
  // borrower that relied on this resize, but has not slept yet, check again.
  if (failures !== undefined && impl[Failures] !== failures && firstSleepingWaiter(self) === undefined) {
    impl[Failures]++;
    return Effect.void;
  }
  const toAcquire = target - active;
  // Wake waiters as each item arrives. Waiting for the whole batch would
  // leave acquired items idle behind a slow acquisition, with every borrower
  // queued behind the waiters.
  const acquireOne = Effect.tap(self.config.strategy === strategyNoop ? allocate(self) : Effect.flatMap(self.config.strategy.reclaim(self), item => item ? Effect.sync(() => {
    // A reclaimed item rejoins circulation like a released one.
    if (self.state.items.has(item) && !self.state.invalidated.has(item)) addAvailableFront(self, item);
    return item;
  }) : allocate(self)), item => core.withFiber(fiber => {
    // A new item can only serve as many waiters as it has slots.
    if (item.exit._tag === "Success") wakeWaiters(self, fiber, self.config.concurrency);
    return internal.void;
  }));
  return Effect.andThen(toAcquire === 1 ? acquireOne : Effect.replicateEffect(acquireOne, toAcquire, {
    concurrency: toAcquire,
    discard: true
  }), resizeLoop(self, impl[Failures]));
});
const allocate = self => internal.uninterruptibleMask(restore => core.withFiber(fiber => {
  const impl = self;
  const scope = internal.scopeMakeUnsafe();
  const previousContext = fiber.context;
  fiber.setContext(Context.add(impl[AcquireContext], Scope.Scope, scope));
  let acquiring = true;
  impl[Acquiring]++;
  const use = Effect.flatMap(Effect.exit(impl[Acquire]), exit => {
    // Publish completion and the item without yielding between them.
    acquiring = false;
    impl[Acquiring]--;
    const item = {
      exit,
      finalizer: Effect.ignoreCause(Scope.close(scope, exit), {
        log: "Unhandled",
        message: "Unhandled error in pool finalizer"
      }),
      refCount: 0,
      idleSince: impl[PoolClock].currentTimeMillisUnsafe(),
      disableReclaim: false,
      isAvailable: false,
      availablePrevious: undefined,
      availableNext: undefined,
      release: undefined,
      [ReturnLease]: undefined
    };
    item[ReturnLease] = makeReturnLease(self, item);
    item.release = constant(internal.suspend(item[ReturnLease]));
    const onAcquire = Effect.suspend(() =>
    // A borrower may have removed the item before the callback runs.
    self.state.items.has(item) ? self.config.strategy.onAcquire(item) : Effect.void);
    if (exit._tag === "Success") {
      self.state.items.add(item);
      addAvailable(self, item);
      return self.config.strategy === strategyNoop ? Effect.succeed(item) : Effect.as(onAcquire, item);
    }
    impl[Failures]++;
    // Deliver a waiting borrower its own failure; otherwise retain the slot.
    const waiter = failureRecipient(self);
    if (waiter !== undefined) {
      waiter(exit);
    } else {
      failedAt.set(item, impl[Failures]);
      self.state.items.add(item);
      addAvailable(self, item);
      // Wake one sleeper to take or replace the failure. Wakes from a
      // healthy item beside it may not reach that sleeper.
      wakeWaiters(self, fiber, 1);
    }
    // Do not let cleanup delay a replacement acquisition.
    return Effect.as(Effect.forkIn(Effect.andThen(item.finalizer, onAcquire), self.state.scope, {
      startImmediately: true
    }), item);
  });
  return internal.onExitPrimitive(restore(use), exit => {
    fiber.setContext(previousContext);
    if (acquiring) impl[Acquiring]--;
    return exit._tag === "Failure" ? internal.scopeCloseUnsafe(scope, exit) : undefined;
  }, true);
}));
const targetSize = self => {
  if (self.state.isShuttingDown) return 0;
  if (self.config.isFixed) return self.config.minSize;
  const utilization = self.state.usage / self.config.targetUtilization;
  const target = Math.ceil(utilization / self.config.concurrency);
  return Math.min(Math.max(self.config.minSize, target), self.config.maxSize);
};
const activeSize = self => {
  return self.state.items.size - self.state.invalidated.size;
};
// -----------------------------------------------------------------------------
// Strategy
// -----------------------------------------------------------------------------
const strategyNoop = {
  run: _ => Effect.void,
  onAcquire: _ => Effect.void,
  reclaim: _ => Effect.undefined
};
const strategyCreationTTL = /*#__PURE__*/Effect.fnUntraced(function* (ttl) {
  const clock = yield* Clock;
  const queue = yield* Queue.unbounded();
  const ttlMillis = Duration.toMillis(Duration.fromInputUnsafe(ttl));
  const creationTimes = new WeakMap();
  return identity({
    run: pool => {
      const process = item => Effect.suspend(() => {
        if (!pool.state.items.has(item) || pool.state.invalidated.has(item)) {
          return Effect.void;
        }
        const now = clock.currentTimeMillisUnsafe();
        const created = creationTimes.get(item);
        const remaining = ttlMillis - (now - created);
        return remaining > 0 ? Effect.delay(process(item), remaining) : invalidatePoolItem(pool, item);
      });
      return Queue.take(queue).pipe(Effect.tap(process), Effect.forever({
        disableYield: true
      }));
    },
    onAcquire: item => Effect.suspend(() => {
      creationTimes.set(item, clock.currentTimeMillisUnsafe());
      return Queue.offer(queue, item);
    }),
    reclaim: _ => Effect.undefined
  });
});
const strategyUsageTTL = /*#__PURE__*/Effect.fnUntraced(function* (ttl) {
  const clock = yield* Clock;
  const ttlMillis = Duration.toMillis(Duration.fromInputUnsafe(ttl));
  return identity({
    run: pool => Effect.suspend(() => {
      const now = clock.currentTimeMillisUnsafe();
      let wakeAt = now + ttlMillis;
      const hasExcess = activeSize(pool) > targetSize(pool);
      let oldest;
      for (const item of pool.state.items) {
        if (item.refCount > 0 || pool.state.invalidated.has(item)) continue;
        const deadline = item.idleSince + ttlMillis;
        if (deadline > now) {
          wakeAt = Math.min(wakeAt, deadline);
        } else if (hasExcess && !reservations.has(item) && (oldest === undefined || item.idleSince < oldest.idleSince)) {
          oldest = item;
        }
      }
      return oldest === undefined ? clock.sleep(Duration.millis(wakeAt - now)) : invalidatePoolItem(pool, oldest);
    }).pipe(Effect.forever({
      disableYield: true
    })),
    onAcquire: _ => Effect.void,
    reclaim: _ => Effect.undefined
  });
});
//# sourceMappingURL=Pool.js.map