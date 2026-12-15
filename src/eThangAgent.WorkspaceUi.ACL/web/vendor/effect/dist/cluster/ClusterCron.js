/**
 * Runs recurring cron jobs through cluster sharding.
 *
 * This module turns a `Cron.Cron` schedule into a `Layer` that coordinates one
 * recurring job across a cluster. It registers a singleton for the initial
 * scheduling step and a persisted entity message for each run. This is useful
 * for distributed maintenance work where the job should be owned by the cluster
 * rather than by every runner independently.
 *
 * With `calculateNextRunFromPrevious`, every run is processed by a single
 * entity per cron job, so runs never overlap and are caught up in order. The
 * scheduled time of the current run is available through
 * `CurrentScheduledTime`.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Cause from "../Cause.js";
import * as Context from "../Context.js";
import * as Cron from "../Cron.js";
import * as DateTime from "../DateTime.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import * as Fiber from "../Fiber.js";
import * as Layer from "../Layer.js";
import * as PrimaryKey from "../PrimaryKey.js";
import * as Rpc from "../rpc/Rpc.js";
import * as Schedule from "../Schedule.js";
import * as Schema from "../Schema.js";
import * as ClusterSchema from "./ClusterSchema.js";
import { Persisted, Uninterruptible } from "./ClusterSchema.js";
import * as DeliverAt from "./DeliverAt.js";
import * as Entity from "./Entity.js";
import * as Singleton from "./Singleton.js";
/**
 * Service tag for the scheduled time of the cron run currently executing.
 *
 * **When to use**
 *
 * Use to read the time the current run was scheduled for, inside the
 * `execute` effect of `make`.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class CurrentScheduledTime extends /*#__PURE__*/Context.Service()("effect/cluster/ClusterCron/CurrentScheduledTime") {}
/**
 * Service tag and entity annotation for the effective schedule of a cron job.
 *
 * **When to use**
 *
 * Use to read a job's effective schedule inside the `execute` effect of `make`,
 * or read it from `entity.protocol.annotations` with `Context.getOption` when
 * inspecting registered cron entities.
 *
 * @stability unstable
 * @category services
 * @since 4.1.5
 */
export class CronSchedule extends /*#__PURE__*/Context.Service()("effect/cluster/ClusterCron/CronSchedule") {}
/**
 * Creates a layer that runs a cron job through the cluster sharding system.
 *
 * **Details**
 *
 * The job is scheduled as persisted entity messages, with an initial singleton
 * scheduling step and optional controls for shard group, next-run calculation,
 * and skipping stale scheduled runs.
 *
 * A run that fails or dies is logged and not retried, and the next run is
 * scheduled as usual. To retry typed failures, apply `Effect.retry` inside
 * `execute` with your own stopping policy.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = options => {
  const fromPrevious = options.calculateNextRunFromPrevious === true;
  const cronSchedule = {
    cron: options.cron,
    calculateNextRunFromPrevious: fromPrevious,
    skipIfOlderThan: Duration.fromInputUnsafe(options.skipIfOlderThan ?? "1 day")
  };
  const scheduleContext = Context.make(CronSchedule, cronSchedule);
  const nextRun = after => DateTime.fromDateUnsafe(Cron.next(cronSchedule.cron, after));
  const CronEntity = Entity.make(`ClusterCron/${options.name}`, [Rpc.make("run", {
    payload: CronPayload
  }).annotate(Persisted, true).annotate(Uninterruptible, true), Rpc.make("start").annotate(Persisted, true)]).annotate(ClusterSchema.ShardGroup, () => options.shardGroup ?? "default").annotate(ClusterSchema.ClientTracingEnabled, false).annotate(CronSchedule, cronSchedule);
  // with `calculateNextRunFromPrevious`, every run shares the executor address
  const send = dateTime => Effect.flatMap(CronEntity.client, makeClient => fromPrevious ? makeClient(executorId).run(new CronPayload({
    dateTime,
    executor: true
  }), {
    discard: true
  }) : makeClient(DateTime.formatIso(dateTime)).run(new CronPayload({
    dateTime
  }), {
    discard: true
  }));
  const schedule = dateTime => send(dateTime).pipe(withRetry("Failed to schedule next run, retrying"));
  const InitialRun = Singleton.make(`ClusterCron/${options.name}`, fromPrevious
  // the executor schedules the next run if its chain has been lost.
  // `start` has no primary key, so each retry is a new message
  ? Effect.flatMap(CronEntity.client, makeClient => makeClient(executorId).start()).pipe(withRetry("Failed to start cron job, retrying")) : Effect.flatMap(DateTime.now, now => send(nextRun(now)).pipe(withRetry("Failed to schedule initial run, retrying"))), {
    shardGroup: options.shardGroup
  });
  const execute = Effect.fnUntraced(function* (dateTime) {
    const now = yield* DateTime.now;
    if (DateTime.isLessThan(dateTime, DateTime.subtractDuration(now, cronSchedule.skipIfOlderThan))) {
      return;
    }
    // the run gets its own fiber and scope, so its child fibers stop and its
    // finalizers see its exit before the next run is scheduled
    const fiber = yield* Effect.forkChild(Effect.provideContext(options.execute, Context.add(scheduleContext, CurrentScheduledTime, dateTime)), {
      uninterruptible: "inherit"
    });
    return yield* Fiber.join(fiber).pipe(Effect.onInterrupt(() => Fiber.interrupt(fiber)));
  }, Effect.scoped, Effect.orDie);
  const EntityLayer = CronEntity.toLayer(Effect.gen(function* () {
    const address = yield* Entity.CurrentAddress;
    // runs are processed one at a time, so a run processed before `start`
    // means the chain is alive
    let processedRun = false;
    return {
      run: request => {
        const dateTime = request.payload.dateTime;
        if (fromPrevious && address.entityId !== executorId) {
          // a run scheduled by an earlier release joins the executor's chain
          return schedule(dateTime);
        }
        processedRun = true;
        return Effect.onExitPrimitive(execute(dateTime).pipe(Effect.tapCause(Effect.logWarning),
        // interrupted runs are left for the entity manager to replay
        Effect.catchCauseIf(cause => !Cause.hasInterrupts(cause), () => Effect.void)), () => fromPrevious ? schedule(nextRun(dateTime)) : Effect.flatMap(DateTime.now, now => schedule(nextRun(now))), true).pipe(Effect.annotateLogs({
          module: "effect/cluster/ClusterCron",
          name: options.name,
          dateTime
        }));
      },
      start: () => processedRun ? Effect.void
      // deduplicated against the pending run if the chain is alive
      : Effect.flatMap(DateTime.now, now => schedule(nextRun(now)))
    };
  }));
  return Layer.merge(InitialRun, EntityLayer);
};
const executorId = "executor";
const retryPolicy = /*#__PURE__*/Schedule.min([/*#__PURE__*/Schedule.exponential(200, 1.5), /*#__PURE__*/Schedule.spaced("1 minute")]);
const withRetry = message => self => self.pipe(Effect.tapCause(cause => Effect.logWarning(message, cause)), Effect.sandbox, Effect.retry(retryPolicy), Effect.orDie);
class CronPayload extends /*#__PURE__*/Schema.Class("effect/cluster/ClusterCron/CronPayload")({
  dateTime: Schema.DateTimeUtc,
  // set for runs sent to the executor, which share one entity address
  executor: /*#__PURE__*/Schema.optional(Schema.Boolean)
}) {
  [PrimaryKey.symbol]() {
    return this.executor ? DateTime.formatIso(this.dateTime) : "";
  }
  [DeliverAt.symbol]() {
    return this.dateTime;
  }
}
//# sourceMappingURL=ClusterCron.js.map