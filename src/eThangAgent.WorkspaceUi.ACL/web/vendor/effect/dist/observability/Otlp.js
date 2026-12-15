import { flow } from "../Function.js";
import * as HttpClientRequest from "../http/HttpClientRequest.js";
import * as Layer from "../Layer.js";
import * as OtlpLogger from "./OtlpLogger.js";
import * as OtlpMetrics from "./OtlpMetrics.js";
import * as OtlpSerialization from "./OtlpSerialization.js";
import * as OtlpTracer from "./OtlpTracer.js";
/**
 * Creates a combined OTLP layer for logs, metrics, and traces.
 *
 * **Details**
 *
 * The layer sends data to `/v1/logs`, `/v1/metrics`, and `/v1/traces` below
 * `baseUrl` and requires an `OtlpSerialization` implementation.
 *
 * The layer provides the `OtlpExporter.Flusher` shared by all three signals,
 * so one `flush` exports their buffered telemetry, for example before a
 * serverless instance is suspended.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layer = options => {
  const base = HttpClientRequest.get(options.baseUrl);
  const url = path => HttpClientRequest.appendUrl(base, path).url;
  return Layer.mergeAll(OtlpLogger.layer({
    url: url("/v1/logs"),
    resource: options.resource,
    headers: options.headers,
    compression: options.compression,
    exportInterval: options.loggerExportInterval,
    maxBatchSize: options.maxBatchSize,
    maxQueueSize: options.maxQueueSize,
    concurrency: options.concurrency,
    onDrop: options.onDrop,
    shutdownTimeout: options.shutdownTimeout,
    excludeLogSpans: options.loggerExcludeLogSpans,
    mergeWithExisting: options.loggerMergeWithExisting
  }), OtlpMetrics.layer({
    url: url("/v1/metrics"),
    resource: options.resource,
    headers: options.headers,
    compression: options.compression,
    exportInterval: options.metricsExportInterval,
    shutdownTimeout: options.shutdownTimeout,
    temporality: options.metricsTemporality
  }), OtlpTracer.layer({
    url: url("/v1/traces"),
    resource: options.resource,
    headers: options.headers,
    compression: options.compression,
    exportInterval: options.tracerExportInterval,
    maxBatchSize: options.maxBatchSize,
    maxQueueSize: options.maxQueueSize,
    concurrency: options.concurrency,
    onDrop: options.onDrop,
    context: options.tracerContext,
    shutdownTimeout: options.shutdownTimeout,
    sampler: options.tracerSampler
  }));
};
/**
 * Creates a combined OTLP layer for logs, metrics, and traces from
 * OpenTelemetry configuration.
 *
 * **Details**
 *
 * Each signal is exported only when an endpoint is set and its own exporter
 * variable includes `otlp`. Unlike the OpenTelemetry SDK specification, the
 * exporter variables have no default, so an endpoint alone exports nothing.
 * To export all three signals:
 *
 * ```sh
 * export OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4318
 * export OTEL_TRACES_EXPORTER=otlp
 * export OTEL_METRICS_EXPORTER=otlp
 * export OTEL_LOGS_EXPORTER=otlp
 * ```
 *
 * The layer provides the `OtlpExporter.Flusher` shared by all enabled signals.
 * It is provided even when configuration disables every signal, in which case
 * `flush` is a no-op.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerFromConfig = options => Layer.mergeAll(OtlpLogger.layerFromConfig({
  resource: options?.resource,
  headers: options?.headers,
  concurrency: options?.concurrency,
  onDrop: options?.onDrop,
  excludeLogSpans: options?.loggerExcludeLogSpans,
  mergeWithExisting: options?.loggerMergeWithExisting
}), OtlpMetrics.layerFromConfig({
  resource: options?.resource,
  headers: options?.headers
}), OtlpTracer.layerFromConfig({
  resource: options?.resource,
  headers: options?.headers,
  concurrency: options?.concurrency,
  onDrop: options?.onDrop,
  context: options?.tracerContext
}));
/**
 * Creates the combined OTLP logs, metrics, and traces layer using JSON
 * serialization.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerJson = /*#__PURE__*/flow(layer, /*#__PURE__*/Layer.provide(OtlpSerialization.layerJson));
/**
 * Creates the combined OTLP logs, metrics, and traces layer using protobuf
 * serialization.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerProtobuf = /*#__PURE__*/flow(layer, /*#__PURE__*/Layer.provide(OtlpSerialization.layerProtobuf));
//# sourceMappingURL=Otlp.js.map