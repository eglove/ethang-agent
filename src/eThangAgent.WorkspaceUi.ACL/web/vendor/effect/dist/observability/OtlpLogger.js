/**
 * Exports Effect log entries over OTLP/HTTP.
 *
 * The logger turns Effect log entries into OTLP log records and sends them to a
 * logs endpoint, such as an OpenTelemetry Collector or vendor OTLP endpoint. It
 * includes log levels, messages, annotations, causes, fiber ids, optional log
 * spans, and current trace/span ids when they are present.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Arr from "../Array.js";
import * as Cause from "../Cause.js";
import { Clock } from "../Clock.js";
import * as Config from "../Config.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import { filterDisablePropagation } from "../internal/effect.js";
import * as Layer from "../Layer.js";
import * as Logger from "../Logger.js";
import * as Option from "../Option.js";
import { CurrentLogAnnotations, CurrentLogSpans } from "../References.js";
import * as Version from "../Version.js";
import * as OtlpEnv from "./internal/otlpEnv.js";
import * as Exporter from "./OtlpExporter.js";
import * as OtlpResource from "./OtlpResource.js";
import { OtlpSerialization } from "./OtlpSerialization.js";
/**
 * Creates an Effect `Logger` that exports log records through OTLP.
 *
 * **Details**
 *
 * The logger serializes records with the configured resource, sends them
 * through the OTLP exporter, and requires `Scope` so pending records can be
 * flushed on shutdown.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const serialization = yield* OtlpSerialization;
  const otelResource = yield* OtlpResource.fromConfig(options.resource);
  const scope = {
    name: "effect",
    version: Version.getCurrentVersion()
  };
  const exporter = yield* Exporter.make({
    label: "OtlpLogger",
    url: options.url,
    headers: options.headers,
    compression: options.compression,
    maxBatchSize: options.maxBatchSize ?? 1000,
    maxQueueSize: options.maxQueueSize,
    concurrency: options.concurrency,
    onDrop: options.onDrop,
    exportInterval: options.exportInterval ?? Duration.seconds(1),
    body: data => [serialization.logs({
      resourceLogs: [{
        resource: otelResource,
        scopeLogs: [{
          scope,
          logRecords: data
        }]
      }]
    }), Effect.void],
    shutdownTimeout: options.shutdownTimeout ?? Duration.seconds(3)
  });
  const opts = {
    excludeLogSpans: options.excludeLogSpans ?? false,
    clock: yield* Clock
  };
  return Logger.make(options => {
    exporter.push(makeLogRecord(options, opts));
  });
});
/**
 * Layer that installs the OTLP logger created by `make`.
 *
 * **Details**
 *
 * By default the OTLP logger is merged with any existing loggers.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layer = options => Logger.layer([make(options)], {
  mergeWithExisting: options.mergeWithExisting ?? true
}).pipe(Layer.provideMerge(Exporter.layerFlusher));
/**
 * Creates an OTLP logs layer from OpenTelemetry configuration.
 *
 * **Details**
 *
 * Logs are exported only when an endpoint is set, through
 * `OTEL_EXPORTER_OTLP_LOGS_ENDPOINT` or `OTEL_EXPORTER_OTLP_ENDPOINT`, and
 * `OTEL_LOGS_EXPORTER` includes `otlp`. Unlike the OpenTelemetry SDK
 * specification, `OTEL_LOGS_EXPORTER` has no default, so leaving it unset
 * disables logs.
 *
 * Compression accepts "gzip" or "none".
 * `OTEL_EXPORTER_OTLP_LOGS_COMPRESSION` takes precedence over
 * `OTEL_EXPORTER_OTLP_COMPRESSION`, defaulting to "none". Gzip uses
 * HttpClientRequest's default minimum body size of 1KB.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerFromConfig = options => Effect.gen(function* () {
  const {
    disabled,
    endpoint,
    exporters
  } = yield* Config.all({
    disabled: Config.Boolean("OTEL_SDK_DISABLED").pipe(Config.withDefault(false)),
    endpoint: OtlpEnv.endpoint("LOGS"),
    exporters: OtlpEnv.exporters("LOGS")
  });
  if (disabled || !endpoint || !exporters.includes("otlp")) {
    return Exporter.layerFlusher;
  }
  const {
    baseCompression,
    compression,
    baseTimeout,
    logsTimeout,
    exportTimeout,
    scheduleDelay,
    maxBatchSize,
    maxQueueSize
  } = yield* Config.all({
    baseCompression: Config.option(Config.Literals(["gzip", "none"], "OTEL_EXPORTER_OTLP_COMPRESSION")),
    compression: Config.option(Config.Literals(["gzip", "none"], "OTEL_EXPORTER_OTLP_LOGS_COMPRESSION")),
    baseTimeout: Config.option(Config.Int("OTEL_EXPORTER_OTLP_TIMEOUT")),
    logsTimeout: Config.option(Config.Int("OTEL_EXPORTER_OTLP_LOGS_TIMEOUT")),
    exportTimeout: Config.option(Config.Int("OTEL_BLRP_EXPORT_TIMEOUT")),
    scheduleDelay: Config.option(Config.Int("OTEL_BLRP_SCHEDULE_DELAY")),
    maxBatchSize: Config.option(Config.Int("OTEL_BLRP_MAX_EXPORT_BATCH_SIZE")),
    maxQueueSize: Config.option(Config.Int("OTEL_BLRP_MAX_QUEUE_SIZE"))
  });
  const shutdownTimeout = Option.firstSomeOf([logsTimeout, baseTimeout, exportTimeout]).pipe(Option.map(_ => Duration.millis(_)));
  const exportInterval = Option.map(scheduleDelay, _ => Duration.millis(_));
  return layer({
    url: endpoint.toString(),
    resource: options?.resource,
    headers: options?.headers ?? (yield* OtlpEnv.headers("LOGS")),
    compression: Option.getOrElse(Option.firstSomeOf([compression, baseCompression]), () => "none"),
    exportInterval: Option.getOrUndefined(exportInterval),
    maxBatchSize: Option.getOrUndefined(maxBatchSize),
    maxQueueSize: Option.getOrUndefined(maxQueueSize),
    concurrency: options?.concurrency,
    onDrop: options?.onDrop,
    shutdownTimeout: Option.getOrUndefined(shutdownTimeout),
    excludeLogSpans: options?.excludeLogSpans,
    mergeWithExisting: options?.mergeWithExisting
  });
}).pipe(Effect.orDie, Layer.unwrap);
// internal
const nanosPerMilli = /*#__PURE__*/BigInt(1_000_000);
const makeLogRecord = (options, opts) => {
  const observedTime = opts.clock.currentTimeNanosUnsafe().toString();
  const eventMillis = options.date.getTime();
  const eventTime = (BigInt(eventMillis) * nanosPerMilli).toString();
  const attributes = {
    ...options.fiber.getRef(CurrentLogAnnotations)
  };
  attributes["effect.fiberId"] = options.fiber.id;
  if (!opts.excludeLogSpans) {
    // Outermost spans win duplicate labels.
    for (const [label, startTime] of options.fiber.getRef(CurrentLogSpans)) {
      attributes[`effect.log_span.${label}`] = eventMillis - startTime;
    }
  }
  const errors = Cause.prettyErrors(options.cause, {
    includeCauseInStack: true
  });
  if (errors.length > 0) {
    attributes["exception.type"] = errors[0].name;
    attributes["exception.message"] = errors[0].message;
    attributes["exception.stacktrace"] = errors.map(error => error.stack).join("\n");
  }
  const message = Arr.ensure(options.message);
  const logRecord = {
    severityNumber: logLevelToSeverityNumber(options.logLevel),
    severityText: options.logLevel,
    timeUnixNano: eventTime,
    observedTimeUnixNano: observedTime,
    attributes: OtlpResource.entriesToAttributes(Object.entries(attributes)),
    body: OtlpResource.unknownToAttributeValue(message.length === 1 ? message[0] : message),
    droppedAttributesCount: 0
  };
  const span = filterDisablePropagation(options.fiber.cache.span);
  if (Option.isSome(span)) {
    logRecord.traceId = span.value.traceId.padStart(32, "0");
    logRecord.spanId = span.value.spanId;
  }
  return logRecord;
};
const logLevelToSeverityNumber = logLevel => {
  switch (logLevel) {
    case "Trace":
      return ESeverityNumber.SEVERITY_NUMBER_TRACE;
    case "Debug":
      return ESeverityNumber.SEVERITY_NUMBER_DEBUG;
    case "Info":
      return ESeverityNumber.SEVERITY_NUMBER_INFO;
    case "Warn":
      return ESeverityNumber.SEVERITY_NUMBER_WARN;
    case "Error":
      return ESeverityNumber.SEVERITY_NUMBER_ERROR;
    case "Fatal":
      return ESeverityNumber.SEVERITY_NUMBER_FATAL;
    default:
      return ESeverityNumber.SEVERITY_NUMBER_UNSPECIFIED;
  }
};
/**
 * Numerical value of the severity, normalized to values described in Log Data Model.
 */
const ESeverityNumber = {
  /** Unspecified. Do NOT use as default */
  SEVERITY_NUMBER_UNSPECIFIED: 0,
  SEVERITY_NUMBER_TRACE: 1,
  SEVERITY_NUMBER_TRACE2: 2,
  SEVERITY_NUMBER_TRACE3: 3,
  SEVERITY_NUMBER_TRACE4: 4,
  SEVERITY_NUMBER_DEBUG: 5,
  SEVERITY_NUMBER_DEBUG2: 6,
  SEVERITY_NUMBER_DEBUG3: 7,
  SEVERITY_NUMBER_DEBUG4: 8,
  SEVERITY_NUMBER_INFO: 9,
  SEVERITY_NUMBER_INFO2: 10,
  SEVERITY_NUMBER_INFO3: 11,
  SEVERITY_NUMBER_INFO4: 12,
  SEVERITY_NUMBER_WARN: 13,
  SEVERITY_NUMBER_WARN2: 14,
  SEVERITY_NUMBER_WARN3: 15,
  SEVERITY_NUMBER_WARN4: 16,
  SEVERITY_NUMBER_ERROR: 17,
  SEVERITY_NUMBER_ERROR2: 18,
  SEVERITY_NUMBER_ERROR3: 19,
  SEVERITY_NUMBER_ERROR4: 20,
  SEVERITY_NUMBER_FATAL: 21,
  SEVERITY_NUMBER_FATAL2: 22,
  SEVERITY_NUMBER_FATAL3: 23,
  SEVERITY_NUMBER_FATAL4: 24
};
//# sourceMappingURL=OtlpLogger.js.map