import * as Clock from "../Clock.js";
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import { dual } from "../Function.js";
import * as Hash from "../Hash.js";
import { findRecoverableError } from "../internal/effect.js";
import { Random } from "../internal/random.js";
import { buildFromOptions } from "../internal/schedule.js";
import * as Pull from "../Pull.js";
import * as Result from "../Result.js";
import * as Schedule from "../Schedule.js";
import * as Schema from "../Schema.js";
import * as DurableClock from "./DurableClock.js";
import * as DurableDeferred from "./DurableDeferred.js";
import * as internal from "./internal/activity.js";
import { makeHashDigest } from "./internal/crypto.js";
import { RetryingExecution } from "./internal/retry.js";
const TypeId = internal.TypeId;
/**
 * Creates a workflow activity from an effect, using the provided schemas to
 * encode successes and failures for durable execution.
 *
 * **Gotchas**
 *
 * Only completed activity results are memoized. If the activity suspends while
 * awaiting child workflows or a durable clock, its body runs again when the
 * parent workflow replays. Side effects before the suspension can repeat;
 * make those side effects idempotent.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = internal.make;
/**
 * Retries an effect while updating `CurrentAttempt` for each attempt.
 *
 * **Details**
 *
 * Without `schedule`, retries run immediately through `Effect.retry`.
 *
 * With `schedule`, delays use `DurableClock.sleep`, so long waits suspend the
 * workflow. `name` must identify the retry uniquely within the workflow and
 * defaults to a bare activity's name. Wrapped or plain effects must supply it.
 * Replay steps the schedule with recorded attempt times and seeded randomness.
 *
 * Under `Workflow.SuspendOnFailure`, failed attempts reach the retry policy
 * instead of suspending immediately. If the policy is exhausted and the error
 * escapes, the workflow suspends and `resume` replays the stored failures.
 *
 * **Gotchas**
 *
 * - Effects in a schedule (including `while`, `until`, `modifyDelay` and taps)
 *   rerun on replay. Keep them deterministic; read time from schedule metadata,
 *   not `Clock`.
 * - Replay skips random draws inside memoized activities, shifting later draws
 *   in the same schedule step.
 * - Changing a running workflow's policy can stop replay early or repeat
 *   completed waits.
 *
 * @stability unstable
 * @category error handling
 * @since 4.0.0
 */
export const retry = /*#__PURE__*/dual(2, (effect, options) => options.schedule ? retryDurable(effect, options, options.name ?? effect.name) : Effect.contextWith(context => {
  let attempt = 1;
  return Effect.suspend(() => Effect.provideService(effect, CurrentAttempt, attempt++)).pipe(Effect.provideService(RetryingExecution, Context.getOrUndefined(context, internal.InstanceTag)?.executionId), Effect.retry(options));
}));
const retryDurable = /*#__PURE__*/Effect.fnUntraced(function* (effect, options, name) {
  const instance = yield* internal.InstanceTag;
  // Separate seeds prevent skipped draws on replay from shifting later steps.
  const step = yield* Effect.provideService(Schedule.toStep(buildFromOptions(options)), Random, seededRandom(`${instance.executionId}/Activity.retry/${name}`));
  let meta = Schedule.CurrentMetadata.defaultValue();
  for (let attempt = 1;; attempt++) {
    const exit = yield* effect.pipe(Effect.provideService(CurrentAttempt, attempt), Effect.provideService(Schedule.CurrentMetadata, meta), Effect.provideService(RetryingExecution, instance.executionId), Effect.exit);
    if (Exit.isSuccess(exit)) return exit.value;
    const error = findRecoverableError(exit.cause);
    if (Result.isFailure(error)) return yield* Effect.failCause(error.failure);
    const key = `Activity.retry/${name}/${attempt}`;
    const now = yield* make({
      name: key,
      success: Schema.Number,
      execute: Clock.currentTimeMillis
    });
    const next = yield* step(now, error.success).pipe(Effect.provideService(Random, seededRandom(`${instance.executionId}/${key}`)), Pull.catchDone(() => Effect.succeed(undefined)));
    if (next === undefined) return yield* exit;
    const start = meta.attempt === 0 ? now : meta.start;
    meta = {
      input: error.success,
      output: next[0],
      duration: next[1],
      attempt,
      start,
      now,
      elapsed: now - start,
      elapsedSincePrevious: meta.attempt === 0 ? 0 : now - meta.now
    };
    yield* DurableClock.sleep({
      name: key,
      duration: next[1]
    });
  }
});
// Mulberry32 seeded with a hash of `seed`.
const seededRandom = seed => {
  let state = Hash.string(seed);
  const nextDoubleUnsafe = () => {
    state = state + 0x6D2B79F5 | 0;
    let t = Math.imul(state ^ state >>> 15, 1 | state);
    t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t;
    return ((t ^ t >>> 14) >>> 0) / 4294967296;
  };
  return {
    nextDoubleUnsafe,
    nextIntUnsafe: () => Math.floor(nextDoubleUnsafe() * (Number.MAX_SAFE_INTEGER - Number.MIN_SAFE_INTEGER + 1)) + Number.MIN_SAFE_INTEGER
  };
};
/**
 * Context reference containing the current activity retry attempt, defaulting
 * to `1`.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const CurrentAttempt = internal.CurrentAttempt;
/**
 * Computes a deterministic activity idempotency key from the current workflow
 * execution ID, the supplied name, and optionally the current attempt.
 *
 * @stability unstable
 * @category idempotency
 * @since 4.0.0
 */
export const idempotencyKey = /*#__PURE__*/Effect.fnUntraced(function* (name, options) {
  const instance = yield* internal.InstanceTag;
  let key = `${instance.executionId}`;
  if (options?.includeAttempt) {
    const attempt = yield* CurrentAttempt;
    key += `-${attempt}`;
  }
  key += `-${name}`;
  return yield* makeHashDigest(key);
});
/**
 * Runs a non-empty collection of activities as a durable race and returns the
 * first completed success or failure using unioned success and error schemas.
 *
 * @stability unstable
 * @category racing
 * @since 4.0.0
 */
export const raceAll = (name, activities) => DurableDeferred.raceAll({
  name: `Activity/${name}`,
  success: Schema.Union(activities.map(activity => activity.successSchema)),
  error: Schema.Union(activities.map(activity => activity.errorSchema)),
  effects: activities.map(activity => activity)
});
//# sourceMappingURL=Activity.js.map