/**
 * The message log: a development and test hook the runtime calls once per
 * `update` and at every lifecycle step of every instance.
 *
 * It's off by default. The `MessageLog` service defaults to a no-op whose
 * `enabled` flag is `false`, and the runtime checks the flag before it builds
 * an entry, so an app that doesn't provide a log pays nothing for it. Provide
 * `memory` for a ring buffer, `socket` to stream entries to a devtools
 * process, or `fanout` for several sinks. Production observability goes
 * through Effect's tracer, logger and metrics instead, and slow renders
 * through `Renderer.slowPhases`.
 *
 * Entries hold decoded values and references, never copies. They're encoded
 * through the component's Schemas only when they're sent somewhere, as the
 * versioned `Wire`.
 *
 * **Example** (Keeping the last 1,000 entries)
 *
 * ```ts
 * import { MessageLog } from "@effect/ui"
 *
 * const DevLog = MessageLog.memory({ size: 1_000 })
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Cause from "effect/Cause";
import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
import { memoize } from "effect/Function";
import * as Layer from "effect/Layer";
import * as Queue from "effect/Queue";
import * as Redacted from "effect/Redacted";
import * as Schedule from "effect/Schedule";
import * as Schema from "effect/Schema";
import * as Socket from "effect/socket/Socket";
import * as messageLog from "./internal/messageLog.js";
import { canonical } from "./internal/queryCore.js";
import * as Recorder from "./internal/recorder.js";
import { getIndexSignatureKeys } from "./internal/schemaAST.js";
import { holdsRedacted, redactAST } from "./internal/schemaRedact.js";
import * as sharedReads from "./internal/shared.js";
/**
 * The no-op log: `enabled` is `false` and nothing is recorded.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const noop = messageLog.noop;
/**
 * The `MessageLog` service. It defaults to `noop`, so it never has to be
 * provided.
 *
 * @stability experimental
 * @category services
 * @since 0.1.0
 */
export const MessageLog = messageLog.MessageLog;
messageLog.load(Recorder.make);
/**
 * Makes a ring buffer log holding the last `size` entries (1,000 by default).
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const makeMemory = options => {
  const size = Math.max(1, options?.size ?? 1_000);
  const buffer = [];
  let start = 0;
  return {
    enabled: true,
    record(entry) {
      if (buffer.length < size) {
        buffer.push(entry);
      } else {
        buffer[start] = entry;
        start = (start + 1) % size;
      }
    },
    entries: () => buffer.length < size ? buffer.slice() : [...buffer.slice(start), ...buffer.slice(0, start)]
  };
};
/**
 * One ring buffer shared by every instance, 1,000 entries by default.
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const memory = options => Layer.succeed(MessageLog, makeMemory(options));
/**
 * Sends every entry to several logs. Enabled when any of them is.
 *
 * **Details**
 *
 * Two Layers of one service can't compose, so this is how a memory buffer and
 * a socket run together.
 *
 * @stability experimental
 * @category combinators
 * @since 0.1.0
 */
export const fanoutAll = logs => {
  const enabled = logs.filter(log => log.enabled);
  return enabled.length === 0 ? noop : {
    enabled: true,
    record: entry => {
      for (const log of enabled) log.record(entry);
    }
  };
};
/**
 * A Layer that sends entries to every log the given Layers provide.
 *
 * **Details**
 *
 * The other services the Layers provide are kept, such as the
 * `BrowserHost.Controllables` that `DevTools.layer` provides. When two Layers
 * provide the same one, the later Layer's wins.
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const fanout = layers => Layer.effectContext(Effect.forEach(layers, layer => Layer.build(layer)).pipe(Effect.map(built => Context.add(Context.mergeAll(...built), MessageLog, fanoutAll(built.map(Context.get(MessageLog)))))));
// ---------------------------------------------------------------------------
// Wire
// ---------------------------------------------------------------------------
/**
 * The Wire format's version, sent in every `Hello` frame.
 *
 * @stability experimental
 * @category Wire
 * @since 0.1.0
 */
export const wireVersion = 1;
const WireHost = /*#__PURE__*/Schema.Literals(["browser", "native", "server", "terminal", "test"]);
const BaseWire = {
  seq: Schema.Number,
  at: Schema.Number,
  session: Schema.String,
  causedBy: /*#__PURE__*/Schema.optionalKey(Schema.Number)
};
const InstanceWire = {
  ...BaseWire,
  path: Schema.String,
  instance: Schema.Number,
  component: Schema.String,
  excluded: /*#__PURE__*/Schema.optionalKey(Schema.Boolean)
};
const IssuedWire = /*#__PURE__*/Schema.Struct({
  seq: Schema.Number,
  index: Schema.Number
});
const CommandWire = /*#__PURE__*/Schema.Struct({
  _tag: /*#__PURE__*/Schema.Literals(["Effect", "Stream", "Interrupt"]),
  name: Schema.String,
  group: /*#__PURE__*/Schema.NullOr(Schema.String),
  args: Schema.Json
});
const AwaitedEntryWire = /*#__PURE__*/Schema.Struct({
  query: Schema.String,
  logKey: Schema.String
});
const CauseWire = /*#__PURE__*/Schema.Struct({
  pretty: Schema.String,
  reasons: /*#__PURE__*/Schema.Array(Schema.Json)
});
// Deps are JSON values, not primitives, so a dep that is a struct wouldn't be a new Wire version.
const SubscriptionWire = {
  key: Schema.String,
  name: Schema.String,
  deps: /*#__PURE__*/Schema.NullOr(/*#__PURE__*/Schema.Array(Schema.Json))
};
const SourceWire = /*#__PURE__*/Schema.Union([/*#__PURE__*/Schema.TaggedStruct("DomEvent", {
  name: Schema.String
}), /*#__PURE__*/Schema.TaggedStruct("Command", {
  name: Schema.String,
  issued: IssuedWire,
  spanId: /*#__PURE__*/Schema.NullOr(Schema.String),
  traceId: /*#__PURE__*/Schema.NullOr(Schema.String)
}), /*#__PURE__*/Schema.TaggedStruct("Subscription", SubscriptionWire), /*#__PURE__*/Schema.TaggedStruct("Query", {
  name: Schema.String,
  seq: Schema.Number
}), /*#__PURE__*/Schema.TaggedStruct("Emit", {
  path: Schema.String,
  seq: Schema.Number
}), /*#__PURE__*/Schema.TaggedStruct("Failure", {
  path: Schema.String,
  seq: Schema.Number
}), /*#__PURE__*/Schema.TaggedStruct("Send", {
  path: Schema.String,
  seq: Schema.Number
}), /*#__PURE__*/Schema.TaggedStruct("Shared", {
  name: Schema.String,
  path: Schema.String,
  seq: Schema.Number
}), /*#__PURE__*/Schema.TaggedStruct("Collected", {}), /*#__PURE__*/Schema.TaggedStruct("Mount", {
  name: Schema.String,
  seq: Schema.Number,
  args: Schema.Json
}), /*#__PURE__*/Schema.TaggedStruct("Dispatch", {})]);
const RunWire = {
  ...InstanceWire,
  name: Schema.String,
  issued: IssuedWire,
  spanId: /*#__PURE__*/Schema.NullOr(Schema.String),
  traceId: /*#__PURE__*/Schema.NullOr(Schema.String)
};
/**
 * The versioned, one-way Schema of what a log sends: a `Hello` once per
 * connection, then entries with their values already encoded.
 *
 * **Details**
 *
 * Models, messages, props and events are encoded through the component's
 * Schemas, and a send's message through its owner's `receives`.
 * A shared value a reader's `Update` holds is encoded through the
 * `schema` of its owner's `shares`, or structurally without one, and an
 * owner's reports through its `collects.schema`. Command
 * args and a mount's args are encoded through the definition's `args`
 * Schema, field by field, and a field that doesn't encode falls back to a structural
 * encoding, best effort: a value with no JSON form becomes
 * `{ "~unserialisable": "<kind>" }`, a `Redacted` becomes
 * `{ "~redacted": true }`, and a Model or message over `maxEntryBytes` becomes
 * `{ "~truncated": bytes }`. A Cause is sent as `Cause.pretty` plus its
 * reasons, best effort. An entry's `component` is sent as its name.
 *
 * A Subscription's `deps` are sent as an array of JSON values, or `null` for
 * a Subscription with none. They're there to be read: `NaN`, `Infinity` and
 * `-Infinity` are sent as `{ "~unserialisable": "number" }` and `-0` as
 * `0`. The `key` beside them still tells those deps apart.
 *
 * Every `Schema.Redacted` in props, Models, messages, events, Command and
 * mount args, sends and shared values is sent as the placeholder. Two values
 * have no Schema to mark them, and are sent in clear: a Subscription's
 * `key` and `deps`, and the message text of an error in a Cause. Build a
 * Subscription's key from an id that isn't secret, and keep secrets out of
 * error messages.
 *
 * A reader treats each placeholder (see `isPlaceholder`) as a leaf whose
 * value is unknown: two placeholders aren't known to be equal, and a value
 * that is one isn't known to have changed.
 *
 * @stability experimental
 * @category Wire
 * @since 0.1.0
 */
export const Wire = /*#__PURE__*/Schema.Union([/*#__PURE__*/Schema.TaggedStruct("Hello", {
  version: Schema.Number,
  host: WireHost
}), /*#__PURE__*/Schema.TaggedStruct("SessionStarted", {
  ...BaseWire,
  app: Schema.String
}), /*#__PURE__*/Schema.TaggedStruct("FetchStarted", {
  ...BaseWire,
  query: Schema.String,
  logKey: Schema.String,
  trigger: /*#__PURE__*/Schema.Literals(["watch", "get", "prefetch", "visibility", "connectivity", "interval", "invalidation", "loadMore", "reset"]),
  restart: Schema.Boolean,
  inWindow: Schema.Boolean,
  stored: Schema.Boolean,
  page: /*#__PURE__*/Schema.optionalKey(Schema.Number),
  cursor: /*#__PURE__*/Schema.optionalKey(Schema.Json),
  traceId: /*#__PURE__*/Schema.optionalKey(Schema.String),
  parentSpanId: /*#__PURE__*/Schema.optionalKey(Schema.String)
}), /*#__PURE__*/Schema.TaggedStruct("Waiting", {
  ...InstanceWire,
  props: Schema.Json,
  model: Schema.Json,
  queries: /*#__PURE__*/Schema.optionalKey(Schema.Json),
  boundary: /*#__PURE__*/Schema.optionalKey(Schema.Number)
}), /*#__PURE__*/Schema.TaggedStruct("Mounted", {
  ...InstanceWire,
  props: Schema.Json,
  model: Schema.Json,
  queries: /*#__PURE__*/Schema.optionalKey(Schema.Json),
  commands: /*#__PURE__*/Schema.Array(CommandWire),
  events: /*#__PURE__*/Schema.Array(Schema.Json),
  adopted: Schema.Boolean,
  boundary: /*#__PURE__*/Schema.optionalKey(Schema.Number)
}), /*#__PURE__*/Schema.TaggedStruct("Update", {
  ...InstanceWire,
  source: SourceWire,
  message: Schema.Json,
  props: Schema.Json,
  model: Schema.Json,
  queries: /*#__PURE__*/Schema.optionalKey(Schema.Json),
  shared: /*#__PURE__*/Schema.optionalKey(Schema.Json),
  collected: /*#__PURE__*/Schema.optionalKey(Schema.Json),
  commands: /*#__PURE__*/Schema.Array(CommandWire),
  events: /*#__PURE__*/Schema.Array(Schema.Json),
  lists: /*#__PURE__*/Schema.Array(/*#__PURE__*/Schema.Struct({
    name: Schema.String,
    op: /*#__PURE__*/Schema.Literals(["loadMore", "reset"])
  })),
  sends: /*#__PURE__*/Schema.Array(/*#__PURE__*/Schema.Struct({
    owner: Schema.String,
    message: Schema.Json
  })),
  viewTransition: /*#__PURE__*/Schema.optionalKey(/*#__PURE__*/Schema.Array(Schema.String)),
  boundary: /*#__PURE__*/Schema.optionalKey(Schema.Number)
}), /*#__PURE__*/Schema.TaggedStruct("PropsChanged", {
  ...InstanceWire,
  props: Schema.Json
}), /*#__PURE__*/Schema.TaggedStruct("QueryChanged", {
  ...InstanceWire,
  name: Schema.String,
  result: Schema.Json
}), /*#__PURE__*/Schema.TaggedStruct("LayerPending", {
  ...InstanceWire,
  status: /*#__PURE__*/Schema.optionalKey(/*#__PURE__*/Schema.Literals(["Pending", "Rebuilding", "Awaiting"]))
}), /*#__PURE__*/Schema.TaggedStruct("LayerReady", InstanceWire), /*#__PURE__*/Schema.TaggedStruct("LayerFailed", {
  ...InstanceWire,
  cause: CauseWire,
  redacted: /*#__PURE__*/Schema.optionalKey(Schema.Boolean)
}), /*#__PURE__*/Schema.TaggedStruct("Failed", {
  ...InstanceWire,
  props: Schema.Json,
  in: Schema.String,
  name: /*#__PURE__*/Schema.NullOr(Schema.String),
  cause: CauseWire,
  update: /*#__PURE__*/Schema.optionalKey(/*#__PURE__*/Schema.Struct({
    message: Schema.Json,
    source: SourceWire
  })),
  issued: /*#__PURE__*/Schema.optionalKey(IssuedWire)
}), /*#__PURE__*/Schema.TaggedStruct("Unmounted", InstanceWire), /*#__PURE__*/Schema.TaggedStruct("Kept", InstanceWire), /*#__PURE__*/Schema.TaggedStruct("Drawn", InstanceWire), /*#__PURE__*/Schema.TaggedStruct("MountStarted", {
  ...InstanceWire,
  name: Schema.String,
  args: Schema.Json
}), /*#__PURE__*/Schema.TaggedStruct("MountEnded", {
  ...InstanceWire,
  name: Schema.String,
  started: Schema.Number,
  reason: /*#__PURE__*/Schema.Literals(["completed", "closed", "failed"]),
  silent: Schema.Boolean
}), /*#__PURE__*/Schema.TaggedStruct("CommandStarted", {
  ...InstanceWire,
  name: Schema.String,
  issued: IssuedWire,
  spanId: Schema.String,
  traceId: Schema.String,
  parentSpanId: /*#__PURE__*/Schema.optionalKey(Schema.String)
}), /*#__PURE__*/Schema.TaggedStruct("CommandAwaiting", {
  ...InstanceWire,
  name: Schema.String,
  issued: IssuedWire,
  entries: /*#__PURE__*/Schema.Array(AwaitedEntryWire)
}), /*#__PURE__*/Schema.TaggedStruct("CommandEnded", {
  ...RunWire,
  silent: Schema.Boolean,
  waitEnded: /*#__PURE__*/Schema.optionalKey(/*#__PURE__*/Schema.Literals(["settled", "nothing", "budget", "switch", "interrupt", "closed"])),
  outstanding: /*#__PURE__*/Schema.optionalKey(/*#__PURE__*/Schema.Array(AwaitedEntryWire))
}), /*#__PURE__*/Schema.TaggedStruct("CommandInterrupted", {
  ...RunWire,
  reason: /*#__PURE__*/Schema.Literals(["interrupt", "switch", "unmount", "layer", "self"])
}), /*#__PURE__*/Schema.TaggedStruct("CommandDropped", {
  ...InstanceWire,
  name: Schema.String,
  issued: IssuedWire,
  reason: /*#__PURE__*/Schema.Literal("server")
}), /*#__PURE__*/Schema.TaggedStruct("SendDropped", {
  ...InstanceWire,
  owner: Schema.String,
  issued: IssuedWire
}), /*#__PURE__*/Schema.TaggedStruct("SubscriptionStarted", {
  ...InstanceWire,
  ...SubscriptionWire
}), /*#__PURE__*/Schema.TaggedStruct("SubscriptionStopped", {
  ...InstanceWire,
  ...SubscriptionWire
})]);
const placeholderChecks = {
  "~unserialisable": value => typeof value === "string",
  "~redacted": value => value === true,
  "~truncated": value => typeof value === "number"
};
/**
 * Whether a JSON value from a Wire frame is a `Placeholder`: an object with
 * one key, `"~unserialisable"` with a string, `"~redacted"` with `true`,
 * or `"~truncated"` with a number.
 *
 * @stability experimental
 * @category Wire
 * @since 0.1.0
 */
export const isPlaceholder = value => {
  if (typeof value !== "object" || value === null || Array.isArray(value)) {
    return false;
  }
  const keys = Object.keys(value);
  return keys.length === 1 && Object.hasOwn(placeholderChecks, keys[0]) && placeholderChecks[keys[0]](value[keys[0]]);
};
/**
 * Makes an encoder. `onWarning` is called once per component and field the
 * first time its Schema fails to encode a value, which is sent as a
 * placeholder instead.
 *
 * @stability experimental
 * @category Wire
 * @since 0.1.0
 */
export const makeEncoder = options => {
  const maxEntryBytes = options?.maxEntryBytes ?? Infinity;
  const warned = new Set();
  const encoders = new WeakMap();
  const through = (component, field, value) => encodeWith(component[field], `${component.definition.name}.${field}`, value);
  const encodeWith = (schema, id, value) => {
    if (holdsRedactedOverlap(schema.ast)) {
      let rejected = false;
      const out = guarded(() => encodeAt(schema.ast, value, {
        path: new Set(),
        strict: true,
        leaf: () => {
          rejected = true;
          return failed;
        }
      }));
      if (rejected) warn(id, "a part of it didn't match its Schema");
      return out;
    }
    let encode = encoders.get(schema);
    if (encode === undefined) {
      encode = Schema.encodeUnknownSync(Schema.toCodecJson(Schema.make(redactAST(schema.ast))));
      encoders.set(schema, encode);
    }
    try {
      return encode(value);
    } catch (error) {
      warn(id, String(error));
      return failed;
    }
  };
  const warn = (id, error) => {
    if (warned.has(id)) return;
    warned.add(id);
    options?.onWarning?.(`MessageLog: ${id} failed to encode, so it's sent as a placeholder: ${error}`);
  };
  const encodeQueries = (component, results) => {
    if (results === undefined) return {};
    const schema = component["~queries"]?.logSchema;
    return {
      queries: schema === undefined ? {
        "~unserialisable": "encode"
      } : cap(encodeWith(schema, `${component.definition.name}.queries`, results))
    };
  };
  const encodeShared = (component, shared) => {
    if (shared === undefined) return {};
    const out = {};
    for (const read of sharedReads.readsOf(component.definition)) {
      const value = shared[read.name];
      if (value === undefined) continue;
      const schema = read.key.sharesSchema;
      out[read.name] = schema === undefined ? structural(value) : encodeWith(schema, `${read.key.name}.shares`, value);
    }
    return {
      shared: cap(out)
    };
  };
  const encodeCollected = (component, collected) => collected === undefined ? {} : {
    collected: cap(encodeWith(sharedReads.reportsSchemaOf(component.definition), `${component.definition.name}.collects`, collected))
  };
  // A message can carry a query's whole result, so messages are capped like Models and query results.
  const capped = (component, field, value) => cap(through(component, field, value));
  const cap = encoded => {
    if (maxEntryBytes === Infinity) return encoded;
    const bytes = utf8Length(JSON.stringify(encoded));
    return bytes > maxEntryBytes ? {
      "~truncated": bytes
    } : encoded;
  };
  const props = entry => through(entry.component, "props", entry.props);
  const events = entry => entry.events.map(emitted => through(entry.component, "events", emitted));
  const run = entry => ({
    ...instanceBase(entry),
    name: entry.name,
    issued: entry.issued,
    spanId: entry.spanId ?? null,
    traceId: entry.traceId ?? null
  });
  return {
    encode(entry) {
      switch (entry._tag) {
        case "SessionStarted":
          return {
            _tag: "SessionStarted",
            ...base(entry),
            app: entry.app
          };
        case "FetchStarted":
          return {
            _tag: "FetchStarted",
            ...base(entry),
            query: entry.query,
            logKey: entry.logKey,
            trigger: entry.trigger,
            restart: entry.restart,
            inWindow: entry.inWindow,
            stored: entry.stored,
            ...(entry.page === undefined ? undefined : {
              page: entry.page
            }),
            ...(entry.cursor === undefined ? undefined : {
              cursor: entry.cursor
            }),
            ...(entry.traceId === undefined ? undefined : {
              traceId: entry.traceId
            }),
            ...(entry.parentSpanId === undefined ? undefined : {
              parentSpanId: entry.parentSpanId
            })
          };
        case "Waiting":
          return {
            _tag: "Waiting",
            ...instanceBase(entry),
            props: props(entry),
            model: capped(entry.component, "model", entry.model),
            ...encodeQueries(entry.component, entry.queries),
            ...boundaryOf(entry)
          };
        case "Mounted":
          return {
            _tag: "Mounted",
            ...instanceBase(entry),
            props: props(entry),
            model: capped(entry.component, "model", entry.model),
            ...encodeQueries(entry.component, entry.queries),
            commands: entry.commands.map(encodeCommand),
            events: events(entry),
            adopted: entry.adopted,
            ...boundaryOf(entry)
          };
        case "Update":
          return {
            _tag: "Update",
            ...instanceBase(entry),
            source: encodeSource(entry.source),
            message: capped(entry.component, "message", entry.message),
            props: props(entry),
            model: capped(entry.component, "model", entry.model),
            ...encodeQueries(entry.component, entry.queries),
            ...encodeShared(entry.component, entry.shared),
            ...encodeCollected(entry.component, entry.collected),
            commands: entry.commands.map(encodeCommand),
            events: events(entry),
            lists: entry.lists,
            sends: entry.sends.map(send => {
              const encoded = encodeSend(send);
              return {
                ...encoded,
                message: cap(encoded.message)
              };
            }),
            ...(entry.viewTransition === undefined ? undefined : {
              viewTransition: entry.viewTransition
            }),
            ...boundaryOf(entry)
          };
        case "PropsChanged":
          return {
            _tag: "PropsChanged",
            ...instanceBase(entry),
            props: props(entry)
          };
        case "QueryChanged":
          {
            const schema = entry.component["~queries"]?.logSchema.fields[entry.name];
            return {
              _tag: "QueryChanged",
              ...instanceBase(entry),
              name: entry.name,
              result: schema === undefined ? {
                "~unserialisable": "encode"
              } : cap(encodeWith(schema, `${entry.component.definition.name}.queries.${entry.name}`, entry.result))
            };
          }
        case "LayerPending":
          return {
            _tag: "LayerPending",
            ...instanceBase(entry),
            status: entry.status
          };
        case "LayerReady":
        case "Unmounted":
        case "Kept":
        case "Drawn":
          return {
            _tag: entry._tag,
            ...instanceBase(entry)
          };
        case "LayerFailed":
          return {
            _tag: "LayerFailed",
            ...instanceBase(entry),
            cause: encodeCause(entry.cause),
            ...(entry.redacted === true ? {
              redacted: true
            } : undefined)
          };
        case "Failed":
          return {
            _tag: "Failed",
            ...instanceBase(entry),
            props: props(entry),
            in: entry.in,
            name: entry.name ?? null,
            cause: encodeCause(entry.cause),
            ...(entry.update === undefined ? undefined : {
              update: {
                message: capped(entry.component, "message", entry.update.message),
                source: encodeSource(entry.update.source)
              }
            }),
            ...(entry.issued === undefined ? undefined : {
              issued: entry.issued
            })
          };
        case "MountStarted":
          return {
            _tag: "MountStarted",
            ...instanceBase(entry),
            name: entry.name,
            args: encodeArgs(entry.argsSchema, entry.args)
          };
        case "MountEnded":
          return {
            _tag: "MountEnded",
            ...instanceBase(entry),
            name: entry.name,
            started: entry.started,
            reason: entry.reason,
            silent: entry.silent
          };
        case "CommandStarted":
          return {
            _tag: "CommandStarted",
            ...instanceBase(entry),
            name: entry.name,
            issued: entry.issued,
            spanId: entry.spanId,
            traceId: entry.traceId,
            ...(entry.parentSpanId === undefined ? undefined : {
              parentSpanId: entry.parentSpanId
            })
          };
        case "CommandAwaiting":
          return {
            _tag: "CommandAwaiting",
            ...instanceBase(entry),
            name: entry.name,
            issued: entry.issued,
            entries: entry.entries
          };
        case "CommandEnded":
          return {
            _tag: "CommandEnded",
            ...run(entry),
            silent: entry.silent,
            ...(entry.waitEnded === undefined ? undefined : {
              waitEnded: entry.waitEnded
            }),
            ...(entry.outstanding === undefined ? undefined : {
              outstanding: entry.outstanding
            })
          };
        case "CommandInterrupted":
          return {
            _tag: "CommandInterrupted",
            ...run(entry),
            reason: entry.reason
          };
        case "CommandDropped":
          return {
            _tag: "CommandDropped",
            ...instanceBase(entry),
            name: entry.name,
            issued: entry.issued,
            reason: entry.reason
          };
        case "SendDropped":
          return {
            _tag: "SendDropped",
            ...instanceBase(entry),
            owner: entry.owner,
            issued: entry.issued
          };
        case "SubscriptionStarted":
        case "SubscriptionStopped":
          return {
            _tag: entry._tag,
            ...instanceBase(entry),
            ...encodeSubscription(entry)
          };
      }
    }
  };
};
const base = entry => ({
  seq: entry.seq,
  at: entry.at,
  session: entry.session,
  ...(entry.causedBy === undefined ? undefined : {
    causedBy: entry.causedBy
  })
});
const boundaryOf = entry => entry.boundary === undefined ? undefined : {
  boundary: entry.boundary
};
const instanceBase = entry => ({
  ...base(entry),
  path: entry.path,
  instance: entry.instance,
  component: entry.component.definition.name,
  ...(entry.excluded === true ? {
    excluded: true
  } : undefined)
});
// JSON has no `-0`, and `structural` has the placeholder for a number that isn't finite.
const encodeSubscription = subscription => ({
  key: subscription.key,
  name: subscription.name,
  deps: subscription.deps === undefined ? null : subscription.deps.map(dep => dep === 0 ? 0 : structural(dep))
});
const encodeSource = source => {
  switch (source._tag) {
    case "Command":
      return {
        ...source,
        spanId: source.spanId ?? null,
        traceId: source.traceId ?? null
      };
    case "Mount":
      return {
        _tag: "Mount",
        name: source.name,
        seq: source.seq,
        args: encodeArgs(source.argsSchema, source.args)
      };
    case "Subscription":
      return {
        _tag: "Subscription",
        ...encodeSubscription(source)
      };
    default:
      return source;
  }
};
/**
 * Encodes a Command by name, group and args. Args and group fields use the
 * Command's `args` Schema, replacing every `Schema.Redacted` with a
 * placeholder. A leaf that fails to encode falls back to structural encoding.
 * An `Interrupt` has `null` args.
 *
 * @stability experimental
 * @category Wire
 * @since 0.1.0
 */
export const encodeCommand = command => ({
  _tag: command._tag,
  name: command.name,
  group: encodeGroup(command),
  args: command._tag === "Interrupt" ? null : encodeArgs(command.argsSchema, command.args)
});
// The scheduling key holds the group fields' real encoding, so the log re-encodes them redacted.
const encodeGroup = command => {
  if (command.groupKey === undefined) return null;
  const source = command["~group"];
  return source === undefined ? JSON.stringify({
    "~redacted": true
  }) : canonical(encodeArgs(source.schema, source.picked));
};
/**
 * Encodes a `$.send` as the owner's name and the message. The
 * message goes through the owner's `receives` Schema the way `encodeArgs`
 * encodes Command args: redacted, with a structural fallback for what doesn't
 * encode.
 *
 * @stability experimental
 * @category Wire
 * @since 0.1.0
 */
export const encodeSend = send => ({
  owner: sharedReads.keyOf(send.owner).name,
  message: encodeArgs(send.owner.receives, send.message)
});
/** The redacting codec of `ast`, or `null` when it has none. */
const encoderOf = /*#__PURE__*/memoize(ast => {
  try {
    return Schema.encodeUnknownSync(Schema.toCodecJson(Schema.make(redactAST(ast))));
  } catch {
    return null;
  }
});
const guardOf = /*#__PURE__*/memoize(ast => {
  const is = Schema.is(Schema.make(ast));
  return value => {
    try {
      return is(value);
    } catch {
      return false;
    }
  };
});
const isPlainRecord = value => typeof value === "object" && value !== null && !Array.isArray(value) && !Redacted.isRedacted(value);
/**
 * Detects objects anywhere in `ast` with a redacted index signature beside
 * another named or indexed signature. Each matching signature parses a key,
 * but the codec keeps only the named property's output or the last index
 * signature's. This can discard another signature's redaction, so these
 * Schemas bypass the whole codec.
 */
const holdsRedactedOverlap = /*#__PURE__*/memoize(ast => {
  const seen = new Set();
  const visit = node => {
    if (seen.has(node)) return false;
    seen.add(node);
    if (node.encoding !== undefined && node.encoding.some(link => visit(link.to))) return true;
    switch (node._tag) {
      case "Objects":
        return node.indexSignatures.length + node.propertySignatures.length > 1 && node.indexSignatures.some(index => holdsRedacted(index.type)) || node.propertySignatures.some(property => visit(property.type)) || node.indexSignatures.some(index => visit(index.type));
      case "Arrays":
        return node.elements.some(visit) || node.rest.some(visit);
      case "Union":
        return node.types.some(visit);
      case "Suspend":
        return visit(node.thunk());
      case "Declaration":
        return node.typeParameters.some(visit);
      default:
        return false;
    }
  };
  return visit(ast);
});
const redacted = {
  "~redacted": true
};
const failed = {
  "~unserialisable": "encode"
};
/** Reading a value can throw, from a getter. The log gets a placeholder for it instead. */
const guarded = f => {
  try {
    return f();
  } catch {
    return failed;
  }
};
/**
 * Encodes `value` through `ast`. When the whole fails, a struct, record,
 * tuple or array is encoded part by part, and a union through the member the
 * value belongs to, so only the leaf that fails falls back. A failing leaf
 * whose Schema declares a `Schema.Redacted` anywhere is a placeholder, since
 * `structural` can't tell which of its values is secret.
 *
 * Nothing is read that the codec wouldn't read, until a leaf falls back. A
 * cyclic value makes the codec overflow the stack, which is a failure like
 * any other: the walk goes on part by part, and the repeat is a placeholder.
 */
const encodeAt = (ast, value, walk) => {
  if (typeof value === "object" && value !== null && walk.path.has(value)) {
    return {
      "~unserialisable": "cycle"
    };
  }
  const overlap = holdsRedactedOverlap(ast);
  const encode = overlap ? null : encoderOf(ast);
  if (encode !== null) {
    try {
      // A Schema such as `Schema.Any` passes a value through, so the result goes through `structural` too.
      return structural(encode(value));
    } catch {
      // Encoded part by part below.
    }
  }
  if (walk.strict && (!overlap || ast.checks !== undefined && !guardOf(ast)(value))) return walk.leaf(ast, value);
  if (ast.encoding === undefined) {
    switch (ast._tag) {
      case "Suspend":
        return encodeAt(ast.thunk(), value, walk);
      case "Objects":
        if (isPlainRecord(value)) {
          return within(walk.path, value, () => encodeObject(ast, value, walk));
        }
        break;
      case "Arrays":
        if (Array.isArray(value)) {
          return within(walk.path, value, () => encodeArray(ast, value, walk));
        }
        break;
      case "Union":
        {
          const member = ast.types.find(type => guardOf(type)(value));
          if (member !== undefined) return encodeAt(member, value, walk);
          break;
        }
    }
  }
  return walk.leaf(ast, value);
};
const within = (path, value, f) => {
  path.add(value);
  try {
    return f();
  } finally {
    path.delete(value);
  }
};
/**
 * The keys the parser outputs, each with every Schema that applies to it: its
 * property signature, if it has one, and every index signature it matches. The
 * parser runs all of them, even when it keeps only one output, so each one's
 * redaction counts. A key that matches nothing is left out. Only keys are read
 * here, never values.
 */
const encodeObject = (ast, value, walk) => {
  const applies = new Map();
  for (const property of ast.propertySignatures) {
    if (typeof property.name === "string" && Object.hasOwn(value, property.name)) {
      applies.set(property.name, [property.type]);
    }
  }
  const properties = new Set(applies.keys());
  for (const index of ast.indexSignatures) {
    for (const key of getIndexSignatureKeys(value, index.parameter)) {
      if (typeof key !== "string") continue;
      const types = applies.get(key);
      if (types === undefined) applies.set(key, [index.type]);else if (!types.includes(index.type)) types.push(index.type);
    }
  }
  const out = {};
  for (const [key, types] of applies) {
    // Under two Schemas, either one's redaction could apply, so it's a placeholder. Otherwise the
    // parser's output is kept: the property's, or else the last index signature's.
    const type = properties.has(key) ? types[0] : types[types.length - 1];
    out[key] = types.length > 1 && types.some(holdsRedacted) ? redacted : guarded(() => encodeAt(type, value[key], walk));
  }
  return out;
};
/** Elements, then the rest, then the trailing elements, which take the last positions. */
const encodeArray = (ast, value, walk) => {
  const [rest, ...tail] = ast.rest;
  const tailStart = Math.max(ast.elements.length, value.length - tail.length);
  return value.map((item, i) => {
    const element = i < ast.elements.length ? ast.elements[i] : rest === undefined ? undefined : i >= tailStart ? tail[i - tailStart] : rest;
    return element === undefined ? walk.leaf(ast, item) : encodeAt(element, item, walk);
  });
};
const fallback = (ast, value) => holdsRedacted(ast) ? redacted : guarded(() => structural(value));
/**
 * Encodes a value through a Schema with every `Schema.Redacted` redacted. A
 * leaf that fails to encode, such as a `File` under `Schema.instanceOf`,
 * falls back to `structural` on its own, and its siblings keep their codecs.
 * It never throws: a value that can't be read is a placeholder.
 *
 * @internal
 */
export const encodeArgs = (schema, value) => {
  const walk = {
    path: new Set(),
    strict: false,
    leaf: fallback
  };
  // A struct or a class is encoded field by field.
  const fields = schema.fields;
  if (fields !== undefined && isPlainRecord(value)) {
    return within(walk.path, value, () => {
      const out = {};
      for (const key of Object.keys(fields)) {
        if (!Object.hasOwn(value, key)) continue;
        out[key] = guarded(() => encodeAt(fields[key].ast, value[key], walk));
      }
      return out;
    });
  }
  return guarded(() => encodeAt(schema.ast, value, walk));
};
const encodeCause = cause => ({
  pretty: Cause.pretty(cause),
  reasons: cause.reasons.map(reason => Cause.isFailReason(reason) ? {
    _tag: "Fail",
    error: structural(reason.error)
  } : Cause.isDieReason(reason) ? {
    _tag: "Die",
    defect: structural(reason.defect)
  } : {
    _tag: "Interrupt",
    fiberId: reason.fiberId ?? null
  })
});
/**
 * Returns a schema that encodes `Schema.Redacted` values as
 * `{ "~redacted": true }` and rejects those placeholders on decode.
 * Returns `schema` unchanged if it contains no `Schema.Redacted`.
 *
 * @stability experimental
 * @category Wire
 * @since 0.1.0
 */
export const redactSchema = schema => holdsRedacted(schema.ast) ? Schema.make(redactAST(schema.ast)) : schema;
/**
 * Encodes any value as JSON, best effort, with the Wire's placeholders for
 * what has no JSON form.
 *
 * @stability experimental
 * @category Wire
 * @since 0.1.0
 */
export const structural = (value, seen = new Set()) => {
  switch (typeof value) {
    case "string":
    case "boolean":
      return value;
    case "number":
      return Number.isFinite(value) ? value : {
        "~unserialisable": "number"
      };
    case "undefined":
      return null;
    case "bigint":
    case "symbol":
    case "function":
      return {
        "~unserialisable": typeof value
      };
  }
  if (value === null) return null;
  if (Redacted.isRedacted(value)) return {
    "~redacted": true
  };
  if (seen.has(value)) return {
    "~unserialisable": "cycle"
  };
  if (value instanceof Date) {
    return Number.isNaN(value.getTime()) ? {
      "~unserialisable": "Date"
    } : value.toISOString();
  }
  if (value instanceof Error) {
    return {
      name: value.name,
      message: value.message
    };
  }
  seen.add(value);
  try {
    if (Array.isArray(value)) return value.map(item => structural(item, seen));
    const proto = Object.getPrototypeOf(value);
    if (proto !== Object.prototype && proto !== null) {
      if (typeof value.toJSON === "function") {
        return structural(value.toJSON(), seen);
      }
      if (value instanceof Map || value instanceof Set || ArrayBuffer.isView(value)) {
        return {
          "~unserialisable": value.constructor.name
        };
      }
    }
    const out = {};
    for (const key of Object.keys(value)) {
      out[key] = structural(value[key], seen);
    }
    return out;
  } finally {
    seen.delete(value);
  }
};
const utf8Length = text => {
  let bytes = 0;
  for (let index = 0; index < text.length; index++) {
    const code = text.charCodeAt(index);
    if (code < 0x80) bytes += 1;else if (code < 0x800) bytes += 2;else if (code >= 0xd800 && code < 0xdc00) {
      bytes += 4;
      index++;
    } else bytes += 3;
  }
  return bytes;
};
/**
 * Makes a log that encodes entries off the runtime's path. `record` only
 * queues an entry. A fiber in the current Scope takes everything queued,
 * encodes it as Wire frames, and passes the batch to `onBatch`.
 *
 * **Details**
 *
 * The runtime calls `record` on every `update`, so a sink that sends frames
 * somewhere builds on this rather than encode inside `record`. A value whose
 * Schema fails to encode is sent as a placeholder, and a warning is logged
 * the first time per component and field. `maxEntryBytes` caps Models,
 * messages, query results and shared values, as in `makeEncoder`. A batch
 * whose `onBatch` dies is dropped, and an error is logged. Entries
 * recorded once the Scope has closed are dropped.
 *
 * **Example** (Keeping encoded frames in an array)
 *
 * ```ts
 * import { MessageLog } from "@effect/ui"
 * import { Effect, Layer } from "effect"
 *
 * const frames: Array<MessageLog.WireEntry> = []
 *
 * const FramesLog = Layer.effect(
 *   MessageLog.MessageLog,
 *   MessageLog.makeEncoded((batch) => Effect.sync(() => frames.push(...batch)))
 * )
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const makeEncoded = (onBatch, options) => Effect.gen(function* () {
  const entries = yield* Queue.unbounded();
  const warnings = [];
  const encoder = makeEncoder({
    maxEntryBytes: options?.maxEntryBytes,
    onWarning: message => warnings.push(message)
  });
  yield* Queue.takeAll(entries).pipe(Effect.flatMap(batch => Effect.suspend(() => {
    const frames = batch.map(entry => encoder.encode(entry));
    const logged = warnings.splice(0);
    return Effect.andThen(Effect.catchCause(Effect.suspend(() => onBatch(frames)), cause => Effect.logError("MessageLog: onBatch failed, and its batch was dropped", cause)), logged.length === 0 ? Effect.void : Effect.forEach(logged, message => Effect.logWarning(message)));
  })), Effect.forever, Effect.ensuring(Queue.shutdown(entries)), Effect.forkScoped);
  return {
    enabled: true,
    record: entry => {
      Queue.offerUnsafe(entries, entry);
    }
  };
});
const slotOf = entry => {
  switch (entry._tag) {
    case "Waiting":
    case "Mounted":
    case "Update":
      return String(entry.seq);
    case "PropsChanged":
      return "props";
    case "QueryChanged":
      return "query/" + entry.name;
    case "Failed":
    case "CommandStarted":
    case "CommandEnded":
    case "CommandInterrupted":
    case "CommandDropped":
      return entry.issued === undefined ? "" : entry.issued.seq + "/" + entry.issued.index;
    default:
      return "";
  }
};
/**
 * Streams entries to a devtools process over a WebSocket, as newline-free
 * JSON Wire frames, one per message.
 *
 * **Details**
 *
 * Entries are encoded by `makeEncoded`. The Layer keeps the last `buffer`
 * frames (1,000 by default), which every new connection receives after its
 * `Hello`. It also retains older frames needed to reconstruct mounted
 * instances, their current state, and waiting or running commands. Retained
 * command outcomes prevent completed commands from appearing as waiting.
 * Older history may be missing.
 *
 * Session starts are retained for the lifetime of the layer. An instance
 * releases its retained frames when its `Unmounted` leaves the buffer.
 * Retained frames precede the buffer in sequence order on each connection.
 * A lost connection is retried with backoff, and one warning is logged.
 * A defect, such as a throwing WebSocket constructor, is logged and not
 * retried.
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const socket = (url, options) => Layer.effect(MessageLog, Effect.gen(function* () {
  const size = Math.max(1, options?.buffer ?? 1_000);
  const outbox = yield* Queue.unbounded();
  const replay = [];
  // Frames that left `replay` and still hold live state.
  const sessions = new Map();
  const live = new Map();
  // A queued command has no CommandStarted yet; its issuing frame is
  // the only record replay can use to restore it.
  const pending = new Map();
  const hello = JSON.stringify({
    _tag: "Hello",
    version: wireVersion,
    host: options?.host ?? "browser"
  });
  const isState = tag => tag === "Waiting" || tag === "Mounted" || tag === "Update";
  const issues = (owner, slot) => {
    for (const run of pending.get(owner) ?? []) {
      if (run.startsWith(slot + "/")) return true;
    }
    return false;
  };
  const keep = sent => {
    const {
      tag,
      owner,
      slot
    } = sent;
    if (tag === "SessionStarted") return void sessions.set(owner, sent);
    if (tag === "Unmounted") return void live.delete(owner);
    let kept = live.get(owner);
    if (isState(tag)) {
      if (kept === undefined) live.set(owner, kept = new Map());
      // State frames include props and query results, superseding earlier
      // changes. Keep Mounted to establish the instance, and older state
      // frames only while they are needed to restore queued commands.
      const replaced = new Set();
      for (const [at, old] of kept) {
        if (at === "props" || at.startsWith("query/")) kept.delete(at);else if (isState(old.tag) && old.tag !== "Mounted" && !issues(owner, at)) replaced.add(at);
      }
      for (const [at, old] of kept) {
        if (replaced.has(at) || old.tag !== "CommandStarted" && replaced.has(at.split("/")[0])) kept.delete(at);
      }
      kept.set(slot, sent);
    } else if (kept === undefined || slot === "") {
      return;
    } else if (tag === "CommandStarted" || tag === "PropsChanged" || tag === "QueryChanged" ||
    // A run's end is kept while the frame that issued it is, so
    // replaying that frame doesn't open the run again.
    kept.has(slot.slice(0, slot.indexOf("/")))) kept.set(slot, sent);else kept.delete(slot);
  };
  const log = yield* makeEncoded(batch => Effect.sync(() => {
    for (const encoded of batch) {
      const frame = JSON.stringify(encoded);
      const owner = "instance" in encoded ? encoded.session + "/" + encoded.instance : encoded.session;
      const slot = slotOf(encoded);
      if (encoded._tag === "Unmounted") pending.delete(owner);else if ("commands" in encoded) {
        encoded.commands.forEach((command, index) => {
          if (command._tag === "Interrupt") return;
          let runs = pending.get(owner);
          if (runs === undefined) pending.set(owner, runs = new Set());
          runs.add(slot + "/" + index);
        });
      } else if (slot !== "") pending.get(owner)?.delete(slot);
      replay.push({
        seq: encoded.seq,
        tag: encoded._tag,
        owner,
        slot,
        frame
      });
      if (replay.length > size) keep(replay.shift());
      Queue.offerUnsafe(outbox, frame);
    }
  }), {
    maxEntryBytes: options?.maxEntryBytes
  });
  const replayed = () => {
    const kept = Array.from(sessions.values());
    for (const instance of live.values()) kept.push(...instance.values());
    kept.sort((a, b) => a.seq - b.seq);
    return [hello, ...kept.concat(replay).map(sent => sent.frame)];
  };
  const connection = Effect.gen(function* () {
    const ws = yield* Socket.makeWebSocket(url);
    const writer = yield* ws.writer;
    const reader = yield* ws.reader;
    // What's queued is already in the replay buffer, so it's sent from there.
    const backlog = yield* Effect.map(Queue.clear(outbox), replayed);
    yield* Effect.forEach(backlog, frame => writer.write(frame), {
      discard: true
    });
    return yield* Effect.raceFirst(Effect.forever(Effect.flatMap(Queue.take(outbox), frame => writer.write(frame))), Effect.forever(reader.pull));
  }).pipe(Effect.scoped);
  let warned = false;
  yield* connection.pipe(
  // `Effect.retry` stops on any defect, even alongside a typed failure.
  Effect.tapCause(cause => {
    if (warned || Cause.hasDies(cause) || !Cause.hasFails(cause)) {
      return Effect.void;
    }
    warned = true;
    return Effect.logWarning(`MessageLog: lost the connection to ${url}, retrying`, cause);
  }), Effect.retry(Schedule.min([Schedule.exponential("200 millis"), Schedule.spaced("10 seconds")])), Effect.forever, Effect.catchDefect(defect => Effect.logWarning(`MessageLog: the connection to ${url} failed, not retrying`, defect)), Effect.forkScoped);
  return log;
}));
//# sourceMappingURL=MessageLog.js.map