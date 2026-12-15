/**
 * Shared batch exporter for OTLP/HTTP observability modules.
 *
 * Signal modules use this exporter to buffer already-encoded telemetry and post
 * it to a configured OTLP endpoint. It owns the scoped transport loop, batching,
 * retry behavior, temporary disabling after repeated failures, and final flush
 * during shutdown.
 *
 * @stability unstable
 * @since 4.0.0
 */
import { Clock } from "../Clock.js";
import * as Context from "../Context.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import { identity } from "../Function.js";
import * as Headers from "../http/Headers.js";
import * as HttpClient from "../http/HttpClient.js";
import * as HttpClientError from "../http/HttpClientError.js";
import * as HttpClientRequest from "../http/HttpClientRequest.js";
import * as Count from "../internal/count.js";
import * as Latch from "../Latch.js";
import * as Layer from "../Layer.js";
import * as MutableList from "../MutableList.js";
import * as Result from "../Result.js";
import * as Schedule from "../Schedule.js";
import * as Scope from "../Scope.js";
import * as Version from "../Version.js";
// A missing or invalid Retry-After falls back to a fixed delay.
const retryAfterDelay = value => {
  const retryAfter = value === undefined ? undefined : Headers.parseRetryAfter(value);
  if (retryAfter === undefined || Result.isFailure(retryAfter)) {
    return Effect.succeed(Duration.seconds(5));
  }
  return Effect.map(Clock, clock => Headers.retryAfterDelay(retryAfter.success, clock.currentTimeMillisUnsafe()));
};
const policy = /*#__PURE__*/Schedule.forever.pipe(Schedule.passthrough, /*#__PURE__*/Schedule.addDelay(({
  output: error
}) => {
  if (HttpClientError.isHttpClientError(error) && error.reason._tag === "StatusCodeError" && error.reason.response.status === 429) {
    return retryAfterDelay(error.reason.response.headers["retry-after"]);
  }
  return Effect.succeed(Duration.seconds(1));
}));
/**
 * Registry of exporter flush operations, used to manually drain buffered
 * telemetry before the surrounding scope closes.
 *
 * **Details**
 *
 * Every exporter created by `make` registers its flush operation here, so a
 * single `flush` drains all signals sharing the registry concurrently while
 * each exporter respects its own `concurrency` limit. For each exporter,
 * `flush` returns once every export already in flight when it was called has
 * settled and every item accepted before the call has been sent or discarded by
 * a failed export (or after one fresh snapshot settles when `exportEmpty` is
 * enabled). `flush` cannot fail and respects each exporter's temporary-disable
 * window. Wrap it with `Effect.timeoutOption` to bound its duration at the call
 * site.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class Flusher extends /*#__PURE__*/Context.Service()("effect/observability/OtlpExporter/Flusher") {}
/**
 * Provides a `Flusher` backed by a fresh registry.
 *
 * **Details**
 *
 * This is intentionally a single module-level constant rather than a factory:
 * layer memoization is keyed by layer instance, so every signal layer
 * referencing this same constant shares one registry per layer build, and one
 * `flush` drains traces, logs and metrics together. A factory returning a new
 * layer per call would silently create one registry per signal.
 *
 * Registration is scoped — an exporter is removed from the registry when its
 * own scope closes. Flushing with an empty registry is a no-op.
 *
 * For each registered exporter, `flush` awaits all exports already in flight
 * when it was called and drains every item accepted before the call (or sends
 * one fresh snapshot when `exportEmpty` is enabled). Interrupting `flush` only
 * stops waiting and does not cancel in-flight exports or drop queued items.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerFlusher = /*#__PURE__*/Layer.sync(Flusher, () => {
  const registry = new Set();
  return {
    flush: Effect.suspend(() => {
      if (registry.size === 0) {
        return Effect.void;
      }
      return Effect.forEach(registry, identity, {
        concurrency: "unbounded",
        discard: true
      });
    }),
    register: run => Effect.flatMap(Scope.Scope, scope => {
      registry.add(run);
      return Scope.addFinalizer(scope, Effect.sync(() => registry.delete(run)));
    })
  };
});
/**
 * Creates a scoped OTLP batch exporter.
 *
 * **Details**
 *
 * The exporter buffers pending pushed items up to `maxQueueSize` (dropping new
 * arrivals on overflow and notifying `onDrop`), sends FIFO batches of at most
 * `maxBatchSize` with up to `concurrency` exports (including retries) in flight
 * at a time, temporarily disables exporting after unhandled failures, and
 * drains remaining items during scope finalization up to `shutdownTimeout`.
 * `maxQueueSize` bounds only pending queued items, not batches already in
 * flight.
 *
 * The export interval starts with the first push and stops once an export
 * empties the buffer, so an idle exporter keeps no timer pending. With
 * `exportEmpty` and batching disabled, it exports on every interval instead.
 *
 * Optional gzip compression uses `HttpClientRequest.compressBody` before the
 * retry loop, so retries reuse the compressed bytes. Bodies smaller than 1KB
 * remain uncompressed. Compression requires runtime `CompressionStream` support;
 * compression failures follow the same temporary-disable behavior as transport
 * failures and do not fail flushing or shutdown.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const services = yield* Effect.context();
  const clock = Context.get(services, Clock);
  const scope = Context.get(services, Scope.Scope);
  const exportInterval = Duration.max(Duration.fromInputUnsafe(options.exportInterval), Duration.zero);
  const batchLimit = options.maxBatchSize === "disabled" ? Infinity : Count.normalizeNonEmpty(options.maxBatchSize);
  const maxQueueSize = options.maxQueueSize === undefined || Number.isNaN(options.maxQueueSize) ? Number.isFinite(batchLimit) ? Math.max(2048, batchLimit) : 2048 : Count.normalize(options.maxQueueSize);
  const concurrency = options.concurrency === "unbounded" ? Infinity : options.concurrency === undefined || Number.isNaN(options.concurrency) ? 4 : Count.normalizeNonEmpty(options.concurrency);
  const client = Context.get(services, HttpClient.HttpClient).pipe(HttpClient.tap(response => Effect.ignore(response.arrayBuffer)), HttpClient.tapError(error => error.response ? Effect.ignore(error.response.arrayBuffer) : Effect.void), HttpClient.filterStatusOk, HttpClient.transformResponse(Effect.provideService(HttpClient.TracerPropagationEnabled, false)), HttpClient.retryTransient({
    schedule: policy,
    times: 3
  }));
  const exporterUserAgent = `OTel-OTLP-Exporter-JavaScript-Effect-${options.label}/${Version.getCurrentVersion()}`;
  const userHeaders = Headers.fromInput(options.headers);
  const userAgent = userHeaders["user-agent"];
  const headers = Headers.set(userHeaders, "user-agent", userAgent ? `${userAgent} ${exporterUserAgent}` : exporterUserAgent);
  const request = HttpClientRequest.post(options.url, {
    headers
  });
  const exportsEmpty = options.maxBatchSize === "disabled" && options.exportEmpty === true;
  const queue = MutableList.make();
  let disabledUntil = undefined;
  let closed = false;
  const isDisabled = () => {
    if (disabledUntil === undefined) return false;
    if (clock.currentTimeMillisUnsafe() < disabledUntil) return true;
    disabledUntil = undefined;
    return false;
  };
  const isStopped = () => closed || isDisabled();
  // Progress is counted in items, or in snapshots when `exportsEmpty` is set:
  // `requested` is how far callers asked to drain and `started` is how far the
  // batches dequeued so far reach. `inFlight` maps each working fiber to the
  // offset its batch starts at. Offsets only grow and a `Map` keeps insertion
  // order, so its first entry is the earliest export in flight and everything
  // before it has settled, even when batches complete out of order.
  let requested = 0;
  let started = 0;
  const inFlight = new Map();
  const settled = () => closed ? Infinity : inFlight.values().next().value ?? started;
  const waiters = new Set();
  const notifyWaiters = () => {
    const reached = settled();
    for (const waiter of waiters) {
      if (reached >= waiter.target) {
        waiters.delete(waiter);
        waiter.resume(Effect.void);
      }
    }
  };
  const awaitSettled = target => Effect.callback(resume => {
    if (settled() >= target) return resume(Effect.void);
    const waiter = {
      target,
      resume
    };
    waiters.add(waiter);
    return Effect.sync(() => {
      waiters.delete(waiter);
    });
  });
  // `armed` is open while there is something to export. It changes in the
  // same synchronous step as the queue check, so a push is never stranded.
  const armed = yield* Latch.make(exportsEmpty);
  const wake = yield* Latch.make();
  const exportBatch = items => Effect.suspend(() => {
    const [body, onSuccess] = options.body(items);
    const batchRequest = HttpClientRequest.setBody(request, body);
    // Compress before client.execute so transient retries reuse the encoded bytes.
    const response = options.compression === "gzip" ? HttpClientRequest.compressBody(batchRequest, "gzip").pipe(Effect.flatMap(client.execute)) : client.execute(batchRequest);
    return response.pipe(Effect.andThen(onSuccess), Effect.withTracerEnabled(false));
  }).pipe(Effect.catchCause(cause => {
    MutableList.clear(queue);
    // Nothing queued or requested will start now. Count it as started so
    // waiters only wait for the exports still in flight.
    requested = started = Math.max(started, requested);
    if (isDisabled()) return Effect.void;
    disabledUntil = clock.currentTimeMillisUnsafe() + 60_000;
    return Effect.logWarning("Disabling exporter for 60 seconds", cause);
  }), Effect.annotateLogs({
    package: "@effect/opentelemetry",
    module: options.label
  }));
  // Up to `concurrency` workers run on demand while there is work. The
  // exporter owns them, so interrupting a flush never cancels a request.
  const canStart = () => inFlight.size < concurrency && !isStopped() && (requested > started || queue.length >= batchLimit);
  const workerLoop = Effect.withFiber(fiber => {
    if (!canStart()) return Effect.void;
    const items = MutableList.takeN(queue, batchLimit);
    inFlight.set(fiber, started);
    started += exportsEmpty ? 1 : items.length;
    // `exit` keeps the worker alive if the failure handler itself dies, for
    // example when a logger throws.
    return Effect.exit(exportBatch(items)).pipe(Effect.ensuring(Effect.sync(() => {
      inFlight.delete(fiber);
      if (inFlight.size === 0 && !exportsEmpty && queue.length === 0 && armed.closeUnsafe()) {
        wake.openUnsafe();
      }
      notifyWaiters();
    })), Effect.andThen(workerLoop));
  });
  const runFork = Effect.runForkWith(services);
  // A worker normally claims its batch before `runFork` returns. Stop when it
  // has not, so a scheduler that yields first cannot make this loop spin.
  const startWorkers = () => {
    while (canStart() && inFlight.has(runFork(workerLoop))) {
      // keep starting workers
    }
  };
  // Exports everything accepted so far, or one fresh snapshot, and waits for
  // it to settle together with every export already in flight. During cooldown,
  // no new export starts, but any surviving in-flight export is still awaited.
  const drain = Effect.suspend(() => {
    if (isStopped()) return awaitSettled(started);
    const target = started + (exportsEmpty ? 1 : queue.length);
    requested = Math.max(requested, target);
    startWorkers();
    return awaitSettled(target);
  });
  const timer = Duration.isFinite(exportInterval) ? runFork(Effect.gen(function* () {
    while (true) {
      wake.closeUnsafe();
      yield* armed.await;
      const expired = yield* Effect.race(Effect.as(Effect.sleep(exportInterval), true), Effect.as(wake.await, false));
      if (expired) yield* drain;
    }
  })) : undefined;
  // A single finalizer stops the timer, drains, then stops active workers in
  // that order even in a parallel scope. Workers are interrupted without
  // waiting for them, so shutdown ends at `shutdownTimeout` even if the HTTP
  // client is uninterruptible.
  yield* Scope.addFinalizer(scope, Effect.suspend(() => {
    timer?.interruptUnsafe();
    return drain.pipe(Effect.interruptible, Effect.timeoutOption(options.shutdownTimeout), Effect.andThen(Effect.sync(() => {
      closed = true;
      MutableList.clear(queue);
      notifyWaiters();
      for (const fiber of inFlight.keys()) {
        fiber.interruptUnsafe();
      }
    })));
  }));
  const flusher = yield* Flusher;
  yield* flusher.register(drain);
  return {
    push(data) {
      // With no idle timer, the next push ends the disabled window.
      if (isStopped()) return;
      if (queue.length >= maxQueueSize) {
        options.onDrop?.(1);
        return;
      }
      MutableList.append(queue, data);
      if (queue.length >= batchLimit) {
        startWorkers();
      } else {
        armed.openUnsafe();
      }
    }
  };
});
//# sourceMappingURL=OtlpExporter.js.map