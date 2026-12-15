/**
 * Observes the lifecycles of fibers: when each one starts, blocks, unblocks
 * and ends, and what a blocked fiber waits on.
 *
 * A Supervisor only observes. Use it to know which fibers a part of a program
 * started and what each one is doing, for example in a test runner that
 * reports the fibers a test left running, or a diagnostic dump of a program
 * that hangs.
 *
 * **Installing a Supervisor**
 *
 * A fiber reports to the Supervisor in its context when it is created, for
 * its whole life. So where a Supervisor is installed decides which fibers it
 * sees:
 *
 * - `Effect.withSupervisor(effect, supervisor)` runs the effect in a new child
 *   fiber and sees that fiber and everything it forks. Use it around `main`.
 * - `Supervisor.layer(supervisor)` sees the root fibers of a built
 *   `ManagedRuntime` and what they fork. Under `Layer.launch`, a platform
 *   `runMain`, or a `ManagedRuntime` that is not built yet, the root fiber
 *   exists before the layer, so only forks are seen.
 * - `Effect.provideService(Supervisor.Supervisor, supervisor)` and
 *   `Effect.provide(layer)` inside a fiber see only the fibers forked inside
 *   the region, never the fiber already running it.
 *
 * `withSupervisor` and `layer` add to the Supervisor in place, which is
 * called first; adding one already in place changes nothing. Providing the
 * reference directly replaces it, and providing `undefined` opts a region's
 * forks out.
 *
 * **What a blocked fiber waits on**
 *
 * `onBlock` receives the object the fiber waits on. A defined value is an
 * Effect wait primitive (such as a `Deferred`, `Queue`, or another fiber),
 * which an external callback may still complete. `undefined` means an
 * untracked external wait, such as I/O, a live timer or a promise.
 * The objects are:
 *
 * - `Deferred.await`: the Deferred.
 * - Queue take, offer and await: the Queue.
 * - `PubSub` publish (back-pressure): the PubSub. `PubSub` take: the
 *   Subscription.
 * - `Latch` await: the Latch.
 * - `Semaphore`, `PartitionedSemaphore`: the semaphore.
 * - `Pool` get: the Pool.
 * - `Fiber.await`, `Fiber.join`: the fiber.
 * - `Fiber.awaitAll`, `Fiber.joinAll`: an array of the fibers.
 * - `Effect.race` and its variants, a concurrent `Effect.forEach` (and what is
 *   built on it), `RequestResolver.fromEffect`: the `Set` of fibers it forked.
 * - A transaction's retry: an array of the `TxRef`s it read. `TxQueue`,
 *   `TxDeferred` and the other Tx structures show up as their `TxRef`s.
 * - `Effect.never`: `Effect.never` itself.
 * - A `TestClock` sleep: the Latch of that sleep (see `TestClock.stateUnsafe`).
 * - `Effect.callback`: its `blockedOn` option.
 * - `Effect.promise`, `Effect.tryPromise`, a sleep on the live clock, and
 *   anything else: `undefined`.
 *
 * A collection means "these fibers" (or "these refs"), not whether the wait
 * completes on one of them or on all of them. It is full when `onBlock` is
 * called. Narrow with the guards `Deferred.isDeferred`, `Queue.isQueue`,
 * `PubSub.isPubSub`, `PubSub.isSubscription`, `Latch.isLatch`,
 * `Semaphore.isSemaphore`, `PartitionedSemaphore.isPartitionedSemaphore`,
 * `Pool.isPool`, `Fiber.isFiber`, `TxRef.isTxRef`, with `Array.isArray` and
 * `instanceof Set`, and by identity for `Effect.never`. More waits may be
 * labelled in later versions.
 *
 * **Example** (Keeping a weak set of live fibers)
 *
 * ```ts import.meta.vitest
 * import { Effect, Fiber, Supervisor } from "effect"
 *
 * // WeakRefs let fibers that block forever be collected; the WeakMap keeps
 * // per-fiber state without pinning the fiber or what it waits on
 * const live = new Set<WeakRef<Fiber.Fiber<unknown, unknown>>>()
 * const refs = new WeakMap<Fiber.Fiber<unknown, unknown>, WeakRef<Fiber.Fiber<unknown, unknown>>>()
 * const waitingOn = new WeakMap<Fiber.Fiber<unknown, unknown>, object | undefined>()
 * const registry = new FinalizationRegistry<WeakRef<Fiber.Fiber<unknown, unknown>>>((ref) => live.delete(ref))
 *
 * const tracker: Supervisor.Supervisor = {
 *   onStart: (fiber) => {
 *     const ref = new WeakRef(fiber)
 *     live.add(ref)
 *     refs.set(fiber, ref)
 *     registry.register(fiber, ref)
 *   },
 *   onEnd: (fiber) => {
 *     const ref = refs.get(fiber)
 *     if (ref !== undefined) live.delete(ref)
 *   },
 *   onBlock: (fiber, blockedOn) => waitingOn.set(fiber, blockedOn),
 *   onUnblock: (fiber) => waitingOn.delete(fiber)
 * }
 *
 * const program = Effect.gen(function*() {
 *   yield* Effect.forkChild(Effect.never)
 *   yield* Effect.yieldNow
 *   return Array.from(live, (ref) => ref.deref()).filter((fiber) => fiber !== undefined).length
 * })
 *
 * await Effect.runPromise(Effect.withSupervisor(program, tracker)) // => 2
 * ```
 *
 * @stability experimental
 * @since 4.1.2
 */
import * as Context from "./Context.js";
import { constUndefined, dual } from "./Function.js";
import { withFiber } from "./internal/core.js";
import * as effect from "./internal/effect.js";
import { SupervisorKey } from "./internal/fiberCachedKeys.js";
import * as Layer from "./Layer.js";
import { hasProperty } from "./Predicate.js";
/**
 * The {@link Supervisor} the fibers created in this context report to; none
 * by default.
 *
 * **Details**
 *
 * A fiber reads it once, when it is created. Providing a value directly
 * replaces the Supervisor in place, and providing `undefined` opts the
 * region's forks out; use {@link layer} or `Effect.withSupervisor` to add one
 * instead. Inside a region with several Supervisors, it holds their
 * combination, so keep your own reference to your Supervisor if you need it.
 *
 * @stability experimental
 * @category references
 * @since 4.1.2
 */
export const Supervisor = /*#__PURE__*/Context.Reference(SupervisorKey, {
  defaultValue: constUndefined
});
const CombinedTypeId = "~effect/Supervisor/Combined";
class Combined {
  [CombinedTypeId] = CombinedTypeId;
  members;
  constructor(members) {
    this.members = members;
  }
  onStart(fiber, parent) {
    for (const member of this.members) member.onStart(fiber, parent);
  }
  onEnd(fiber, exit) {
    for (const member of this.members) member.onEnd(fiber, exit);
  }
  onBlock(fiber, blockedOn) {
    for (const member of this.members) member.onBlock(fiber, blockedOn);
  }
  onUnblock(fiber) {
    for (const member of this.members) member.onUnblock(fiber);
  }
}
const membersOf = supervisor => hasProperty(supervisor, CombinedTypeId) ? supervisor.members : [supervisor];
/**
 * Combines two Supervisors into one that calls `outer`, then `inner`, on
 * every hook.
 *
 * **When to use**
 *
 * Use to install several Supervisors at once, for example at a root with
 * `Effect.runForkWith`.
 *
 * **Details**
 *
 * Supervisors are compared by identity, and each one is called once even
 * when `outer` and `inner` overlap: `combine(a, a)` is `a`, and when every
 * Supervisor of `inner` is already part of `outer`, the result is `outer`.
 *
 * @stability experimental
 * @category combinators
 * @since 4.1.2
 */
export const combine = /*#__PURE__*/dual(2, (outer, inner) => {
  const members = membersOf(outer);
  const added = membersOf(inner).filter(member => !members.includes(member));
  return added.length === 0 ? outer : new Combined([...members, ...added]);
});
/**
 * A layer that adds `supervisor` to the Supervisor in place.
 *
 * **Details**
 *
 * The Supervisor in place, if any, is still called first. Under a built
 * `ManagedRuntime` the root fibers are observed; under `Layer.launch`, a
 * platform `runMain`, or `Effect.provide` inside a fiber, only the fibers
 * forked after the layer is built are. Use `Effect.withSupervisor` around
 * `main` to observe the main fiber. To replace the Supervisor in place
 * instead, use `Layer.succeed(Supervisor.Supervisor)(supervisor)`. Unlike
 * `Logger.layer`, adding is the default.
 *
 * @stability experimental
 * @category layers
 * @since 4.1.2
 */
export const layer = supervisor => Layer.effect(Supervisor, withFiber(fiber => {
  const current = fiber.getRef(Supervisor);
  return effect.succeed(current === undefined ? supervisor : combine(current, supervisor));
}));
//# sourceMappingURL=Supervisor.js.map