import * as Arr from "../Array.js";
import * as Cause from "../Cause.js";
import * as Channel from "../Channel.js";
import * as ChannelSchema from "../ChannelSchema.js";
import * as Data from "../Data.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import { hasProperty } from "../Predicate.js";
import * as Pull from "../Pull.js";
import * as Result from "../Result.js";
import * as Schema from "../Schema.js";
import * as SchemaTransformation from "../SchemaTransformation.js";
const SseErrorTypeId = "~effect/encoding/Sse/SseError";
/**
 * Error reason raised when pending Server-Sent Events state exceeds the
 * configured maximum size.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class EventTooLarge extends /*#__PURE__*/Data.TaggedError("EventTooLarge") {
  get message() {
    return `Pending SSE event exceeded the maximum size of ${this.maxEventSize}`;
  }
}
/**
 * Error raised when decoding a Server-Sent Events stream fails.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class SseError extends /*#__PURE__*/Data.TaggedError("SseError") {
  /**
   * Marks this value as an SSE decoding error.
   *
   * @stability unstable
   * @since 4.0.0
   */
  [SseErrorTypeId] = SseErrorTypeId;
  /**
   * Delegates the public message to the underlying SSE error reason.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get message() {
    return this.reason.message;
  }
}
const defaultMaxEventSize = 10 * 1024 * 1024;
/**
 * Creates a channel that parses Server-Sent Events text chunks into `Event` values.
 *
 * **Details**
 *
 * SSE `retry` directives are emitted as `Retry` failures so callers can
 * reconnect with the requested delay.
 * Events parsed before an event-size error are emitted before the channel fails.
 *
 * @stability unstable
 * @category decoding
 * @since 4.0.0
 */
export const decode = options => Channel.fromTransform((upstream, _scope) => Effect.sync(() => {
  let buffer = [];
  let failure;
  const parser = makeParser(event => {
    if (event._tag === "Retry") {
      failure = event;
    } else {
      buffer.push(event);
    }
  }, options);
  const pump = Effect.flatMap(upstream, arr => {
    for (let i = 0; i < arr.length; i++) {
      const error = parser.feed(arr[i]);
      if (error !== undefined) {
        failure = error;
        break;
      }
    }
    return Effect.void;
  });
  return Effect.suspend(function loop() {
    if (Arr.isArrayNonEmpty(buffer)) {
      const out = buffer;
      buffer = [];
      return Effect.succeed(out);
    } else if (failure !== undefined) {
      return Effect.fail(failure);
    }
    return Effect.flatMap(pump, loop);
  });
}));
/**
 * Creates an SSE decoder channel that decodes each parsed event with a schema.
 *
 * **Details**
 *
 * The schema receives `{ event, data, id? }`, with string `data`. Absent IDs are
 * omitted, even with default options: use `Schema.optional(Schema.String)`, not
 * `Schema.UndefinedOr(Schema.String)`, to accept events without an ID.
 *
 * With `onExcessProperty: "error"`, declare `event` (default: `"message"`) and
 * `id` if the stream carries IDs, including inherited IDs.
 *
 * @stability unstable
 * @category decoding
 * @since 4.0.0
 */
export const decodeSchema = (schema, options, parseOptions) => Channel.pipeTo(decode(options), ChannelSchema.decode(Event.pipe(Schema.decodeTo(schema, transformEvent)), parseOptions)());
/**
 * Creates an SSE decoder channel that JSON-decodes each event `data` field with a schema.
 *
 * **Details**
 *
 * The output preserves the SSE `event` name and optional `id` while replacing
 * `data` with the decoded value.
 *
 * @stability unstable
 * @category decoding
 * @since 4.0.0
 */
export const decodeDataSchema = (schema, options) => {
  const eventSchema = Schema.Struct({
    ...EventEncoded.fields,
    data: Schema.fromJsonString(schema)
  });
  return Channel.pipeTo(decode(options), Channel.map(ChannelSchema.decode(eventSchema)(), Arr.map(event => ({
    ...event,
    id: event.id
  }))));
};
/**
 * Creates a stateful Server-Sent Events parser.
 *
 * **Details**
 *
 * Call `feed` with text chunks to parse `Event` and `Retry` values through the
 * callback, and call `reset` to clear any buffered event state. `feed` returns
 * an `SseError` if the pending event exceeds `maxEventSize`.
 *
 * @stability unstable
 * @category decoding
 * @since 4.0.0
 */
export function makeParser(onParse, options) {
  const maxEventSize = options?.maxEventSize ?? defaultMaxEventSize;
  const dispatchEmptyNamedEvents = options?.dispatchEmptyNamedEvents === true;
  // Processing state
  let isFirstChunk;
  // Pieces of the unterminated line, joined once when the line ends
  let pending;
  let pendingLength;
  let discardTrailingNewline;
  // Incremented by `reset`, so `feed` can stop if `onParse` resets the parser
  let generation = 0;
  // Event state
  let lastEventId;
  let eventName;
  let data;
  reset();
  return {
    feed,
    reset
  };
  function reset() {
    generation++;
    isFirstChunk = true;
    pending = [];
    pendingLength = 0;
    discardTrailingNewline = false;
    lastEventId = undefined;
    eventName = undefined;
    data = "";
  }
  function feed(chunk) {
    // Empty chunks must not consume the leading BOM check below
    if (chunk.length === 0) return;
    // Strip a UTF-8 byte order mark (BOM) at the start of the stream
    if (isFirstChunk && chunk.startsWith(BOM)) {
      chunk = chunk.slice(BOM.length);
    }
    isFirstChunk = false;
    const length = chunk.length;
    const currentGeneration = generation;
    let position = 0;
    while (position < length) {
      // Skip the LF of a CRLF, whose CR may have ended the previous chunk
      if (discardTrailingNewline) {
        discardTrailingNewline = false;
        if (chunk.charCodeAt(position) === LF) {
          ++position;
          continue;
        }
      }
      let lineEnd = position;
      while (lineEnd < length) {
        const code = chunk.charCodeAt(lineEnd);
        if (code === CR || code === LF) break;
        ++lineEnd;
      }
      if (lineEnd === length) {
        pending.push(chunk.slice(position));
        pendingLength += length - position;
        break;
      }
      discardTrailingNewline = chunk.charCodeAt(lineEnd) === CR;
      let line = chunk.slice(position, lineEnd);
      if (pending.length > 0) {
        pending.push(line);
        line = pending.join("");
        pending = [];
        pendingLength = 0;
      }
      parseLine(line);
      if (generation !== currentGeneration) {
        // `onParse` reset the parser, so drop the rest of this chunk
        return;
      }
      position = lineEnd + 1;
    }
    if (pendingLength + data.length > maxEventSize) {
      const error = new SseError({
        reason: new EventTooLarge({
          maxEventSize
        })
      });
      reset();
      return error;
    }
  }
  function parseLine(line) {
    if (line.length === 0) {
      // End of event. Clear the state first so a throwing `onParse` cannot
      // leak it into the next event
      const named = eventName !== undefined && eventName !== "";
      const event = eventName || "message";
      const eventData = data;
      eventName = undefined;
      data = "";
      if (eventData.length > 0 || dispatchEmptyNamedEvents && named) {
        onParse({
          _tag: "Event",
          id: lastEventId,
          event,
          data: eventData.slice(0, -1) // remove trailing newline
        });
      }
      return;
    }
    const colon = line.indexOf(":");
    let field = line;
    let value = "";
    if (colon >= 0) {
      field = line.slice(0, colon);
      value = line.slice(line.charCodeAt(colon + 1) === SPACE ? colon + 2 : colon + 1);
    }
    if (field === "data") {
      data += value + "\n";
    } else if (field === "event") {
      eventName = value;
    } else if (field === "id" && !value.includes("\u0000")) {
      lastEventId = value;
    } else if (field === "retry" && /^\d+$/.test(value)) {
      const retry = parseInt(value, 10);
      onParse(new Retry({
        duration: Duration.millis(retry),
        lastEventId
      }));
    }
  }
}
const BOM = "\uFEFF";
const LF = 10;
const CR = 13;
const SPACE = 32;
/**
 * Creates a channel that encodes `Event` values as Server-Sent Events text.
 *
 * **Details**
 *
 * If the upstream channel fails with `Retry`, the retry directive is written and
 * the encoder completes.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export const encode = () => Channel.fromTransform((upstream, _scope) => Effect.sync(() => {
  let done = false;
  const pull = upstream.pipe(Effect.map(Arr.map(encoder.write)), Effect.catchFilter(Retry.filter, retry => {
    done = true;
    return Effect.succeed(Arr.of(encoder.write(retry)));
  }), Pull.catchDone(() => Cause.done()));
  return Effect.suspend(() => done ? Cause.done() : pull);
}));
/**
 * Creates an SSE encoder channel for values accepted by a schema.
 *
 * **Details**
 *
 * Values are schema-encoded to the untagged SSE event shape, transformed to
 * `Event`, and then written as Server-Sent Events text.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export const encodeSchema = schema => ChannelSchema.encode(Event.pipe(Schema.decodeTo(schema, transformEvent)))().pipe(Channel.pipeTo(encode()));
/**
 * Schema for the untagged Server-Sent Events payload shape containing an optional `id`, `event`, and string `data` fields.
 *
 * @stability unstable
 * @category models
 * @since 4.0.0
 */
export const EventEncoded = /*#__PURE__*/Schema.Struct({
  id: /*#__PURE__*/Schema.optional(Schema.String),
  event: Schema.String,
  data: Schema.String
});
/**
 * Schema for the tagged Server-Sent Events message model that adds `_tag: "Event"` to the event name, optional event ID, and string data payload.
 *
 * @stability unstable
 * @category models
 * @since 4.0.0
 */
export const Event = /*#__PURE__*/Schema.Struct({
  _tag: /*#__PURE__*/Schema.tag("Event"),
  id: /*#__PURE__*/Schema.UndefinedOr(Schema.String),
  event: Schema.String,
  data: Schema.String
});
/**
 * Schema for transforming untagged SSE event payloads into tagged `Event`
 * models.
 *
 * @stability unstable
 * @category models
 * @since 4.0.0
 */
export const transformEvent = /*#__PURE__*/SchemaTransformation.transform({
  decode: event => event.id === undefined ? {
    event: event.event,
    data: event.data
  } : {
    id: event.id,
    event: event.event,
    data: event.data
  },
  encode: event => ({
    _tag: "Event",
    id: event.id,
    event: event.event ?? "message",
    data: event.data
  })
});
const RetryTypeId = "~effect/encoding/Sse/Retry";
/**
 * Represents a Server-Sent Events retry directive.
 *
 * **Details**
 *
 * Decoders surface this value as a failure to request reconnection after
 * `duration`; encoders serialize an upstream `Retry` failure as a `retry:` line.
 *
 * @stability unstable
 * @category models
 * @since 4.0.0
 */
export class Retry extends /*#__PURE__*/Data.TaggedClass("Retry") {
  /**
   * Marks this value as an SSE retry directive for runtime guards.
   *
   * @stability unstable
   * @since 4.0.0
   */
  [RetryTypeId] = RetryTypeId;
  /**
   * Returns `true` when the value is an SSE retry directive.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static is(u) {
    return hasProperty(u, RetryTypeId);
  }
  /**
   * Separates SSE retry directives from regular event values.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static filter(u) {
    return Retry.is(u) ? Result.succeed(u) : Result.fail(u);
  }
}
/**
 * Default Server-Sent Events encoder.
 *
 * **Details**
 *
 * It renders `Event` values as `id`, `event`, and `data` lines and renders
 * `Retry` values as `retry:` directives. CR and LF are removed from `id` and
 * `event`, and NUL is removed from `id`, so those values cannot inject fields
 * or events.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export const encoder = {
  write(event) {
    switch (event._tag) {
      case "Event":
        {
          let data = "";
          if (event.id !== undefined) {
            data += `id: ${event.id.replace(/[\r\n\0]/g, "")}\n`;
          }
          if (event.event !== "message") {
            data += `event: ${event.event.replace(/[\r\n]/g, "")}\n`;
          }
          data += `data: ${event.data.replace(/\r\n|\r|\n/g, "\ndata: ")}\n`;
          return data + "\n";
        }
      case "Retry":
        {
          return `retry: ${Duration.toMillis(event.duration)}\n\n`;
        }
    }
  }
};
//# sourceMappingURL=Sse.js.map