/**
 * Replay of a logged session: re-runs each logged message through `update`
 * and compares what it produces with what the log recorded.
 *
 * @internal
 */
import * as Cause from "effect/Cause";
import * as AsyncResult from "effect/reactivity/AsyncResult";
import * as Schema from "effect/Schema";
import * as MessageLog from "../MessageLog.js";
import * as componentQueries from "./queries.js";
import * as sharedReads from "./shared.js";
import { serverFailure } from "./slotStatus.js";
import * as engine from "./story.js";
const reachedOf = /*#__PURE__*/new WeakMap();
/**
 * The view at the state a replay reached, rendered as a Scene renders: its headless children and slot
 * content expanded, its feature slots showing `fallback` while the Layer they read, by the logged
 * `boundary`, wasn't ready, and `h.isRunning` true for each run issued and not logged as ended.
 *
 * Only tests call it: a caller-facing view of a replay is a separate API decision.
 *
 * @internal
 */
// oxlint-disable-next-line effect/no-unused-internal
export const viewOf = replay => {
  const reached = reachedOf.get(replay);
  if (reached === undefined) throw new Error("viewOf: not a replay");
  return engine.expandedView({
    component: reached.component,
    props: replay.props,
    model: replay.model,
    results: replay.results,
    pending: [],
    emitted: [],
    sent: [],
    interrupted: [],
    loadingMore: [],
    defaultPrevented: false,
    ack: engine.noAck,
    slotStatus: reached.slotStatus,
    running: reached.running
  });
};
const layerTags = /*#__PURE__*/new Set(["LayerPending", "LayerReady", "LayerFailed"]);
const isLayer = entry => layerTags.has(entry._tag);
const ownTags = /*#__PURE__*/new Set(["Update", "Mounted", "QueryChanged", "PropsChanged", "CommandEnded", "CommandInterrupted", "CommandDropped"]);
/** A logged cause back as a Cause: a Wire frame holds its reasons as JSON. */
const causeOf = entry => {
  if (entry.redacted === true) return serverFailure();
  if (typeof entry.component !== "string") {
    return entry.cause;
  }
  const reasons = entry.cause.reasons;
  return Cause.fromReasons(reasons.map(reason => reason._tag === "Fail" ? Cause.makeFailReason(reason.error) : reason._tag === "Die" ? Cause.makeDieReason(reason.defect) : Cause.makeInterruptReason(reason.fiberId ?? undefined)));
};
const findPlaceholder = value => {
  if (typeof value !== "object" || value === null) return undefined;
  if (MessageLog.isPlaceholder(value)) return Object.keys(value)[0];
  for (const key of Object.keys(value)) {
    const inner = findPlaceholder(value[key]);
    if (inner !== undefined) return inner;
  }
  return undefined;
};
/**
 * Re-runs a logged session of one component and finds the first divergence.
 * Errors start with `label`, such as `Story.fromLog`.
 *
 * @internal
 */
export const replayLog = (label, component, entries, options) => {
  const stateful = entries.filter(entry => entry._tag === "Update" || entry._tag === "Mounted" || entry._tag === "QueryChanged" || entry._tag === "PropsChanged");
  const path = options?.path ?? stateful.find(entry => (typeof entry.component === "string" ? entry.component : entry.component.definition.name) === component.definition.name)?.path;
  if (path === undefined) {
    throw new Error(`${label}: the log has no entry for ${component.definition.name}`);
  }
  const all = entries.filter(entry => "path" in entry && (isLayer(entry) || entry.path === path && ownTags.has(entry._tag)));
  // The replay starts at the first Model. Props and query results written before it are in that Update's record, or
  // belong to an earlier mount.
  const start = all.findIndex(entry => (entry._tag === "Update" || entry._tag === "Mounted") && entry.path === path);
  if (start === -1) {
    throw new Error(`${label}: the log has no entry for ${path}`);
  }
  const first = all[start];
  const bound = componentQueries.boundOf(component);
  const resultOf = entry => {
    if (typeof entry.component !== "string") return entry.result;
    const schema = bound?.logSchema.fields[entry.name];
    if (schema === undefined) {
      throw new Error(`${label}: entry #${entry.seq} (${path}) writes "${entry.name}", which isn't a query`);
    }
    return decodeWith(entry, `query "${entry.name}"`, schema, entry.result);
  };
  const decoders = new Map();
  const decode = (entry, field, value) => decodeWith(entry, field, component[field], value);
  function decodeWith(entry, field, schema, value) {
    let run = decoders.get(schema);
    if (run === undefined) {
      run = Schema.decodeUnknownSync(Schema.toCodecJson(schema));
      decoders.set(schema, run);
    }
    try {
      return run(value);
    } catch (error) {
      const placeholder = findPlaceholder(value);
      throw new Error(`${label}: entry #${entry.seq} (${path}) has a ${field} that can't be decoded${placeholder === undefined ? "" : `, because it was logged as a ${placeholder} placeholder`}: ${String(error)}`, {
        cause: error
      });
    }
  }
  const reads = sharedReads.readsOf(component.definition);
  const sharedOf = wire => {
    const encoded = wire.shared;
    if (encoded === undefined) return undefined;
    const placeholder = findPlaceholder(encoded);
    if (placeholder !== undefined) {
      throw new Error(`${label}: entry #${wire.seq} (${path}) has a shared value that can't be decoded, because it was logged as a ${placeholder} placeholder`);
    }
    const out = {};
    for (const read of reads) {
      const value = Object.hasOwn(encoded, read.name) ? encoded[read.name] : undefined;
      const schema = read.key.sharesSchema;
      out[read.name] = value === undefined || schema === undefined ? value : decodeWith(wire, `shared "${read.name}"`, schema, value);
    }
    return out;
  };
  const read = entry => {
    if (typeof entry.component !== "string") {
      return {
        results: entry.queries,
        shared: entry._tag === "Update" ? entry.shared : undefined,
        collected: entry._tag === "Update" ? entry.collected : undefined,
        props: entry.props,
        model: entry.model,
        events: entry.events,
        commands: entry.commands.map(MessageLog.encodeCommand),
        lists: entry._tag === "Update" ? entry.lists : [],
        sends: entry._tag === "Update" ? entry.sends.map(MessageLog.encodeSend) : [],
        message: entry._tag === "Update" ? entry.message : undefined
      };
    }
    const wire = entry;
    return {
      results: wire.queries !== undefined && bound !== undefined ? decodeWith(entry, "queries", bound.logSchema, wire.queries) : undefined,
      shared: wire._tag === "Update" ? sharedOf(wire) : undefined,
      collected: wire._tag === "Update" && wire.collected !== undefined && component.definition.collects !== undefined ? decodeWith(entry, "collected", sharedReads.reportsSchemaOf(component.definition), wire.collected) : undefined,
      props: decode(entry, "props", wire.props),
      model: decode(entry, "model", wire.model),
      events: wire.events.map(emitted => decode(entry, "events", emitted)),
      commands: wire.commands,
      lists: wire._tag === "Update" ? wire.lists : [],
      sends: wire._tag === "Update" ? wire.sends : [],
      message: wire._tag === "Update" ? decode(entry, "message", wire.message) : undefined
    };
  };
  const sameModel = Schema.toEquivalence(component.model);
  const sameEvents = Schema.toEquivalence(Schema.Array(component.events));
  const sameCommands = (a, b) => JSON.stringify(a) === JSON.stringify(b);
  // A path can hold one instance after another, and the one leaving can still log after the next
  // has mounted, so each instance's state is tracked by its number. The result is the last one's.
  // The last entry each provider's Layer logged, by its instance.
  const layers = new Map();
  /** What the feature slots reading the provider `boundary` show: nothing once its Layer is ready. */
  const slotStatusOf = boundary => {
    const entry = boundary === undefined ? undefined : layers.get(boundary);
    if (entry === undefined || entry._tag === "LayerReady") return undefined;
    return entry._tag === "LayerPending" ? AsyncResult.initial(true) : AsyncResult.failure(causeOf(entry));
  };
  const states = new Map();
  const issue = (state, entry, commands) => commands.forEach((command, index) => {
    if (command._tag !== "Interrupt") {
      state.runs.set(`${entry.seq}:${index}`, {
        name: command.name,
        group: command.group
      });
    }
  });
  const begin = entry => {
    const initial = read(entry);
    const state = {
      model: initial.model,
      props: initial.props,
      results: initial.results,
      boundary: entry.boundary,
      runs: new Map()
    };
    issue(state, entry, initial.commands);
    states.set(entry.instance, state);
    return state;
  };
  let latest = begin(first);
  let replayed = 0;
  const result = (reached, divergence) => {
    const runs = [...reached.runs.values()];
    const out = {
      path,
      model: reached.model,
      props: reached.props,
      results: reached.results,
      queries: () => bound?.context(reached.model, reached.props, reached.results).queries ?? {},
      replayed,
      divergence
    };
    reachedOf.set(out, {
      component: component,
      slotStatus: slotStatusOf(reached.boundary),
      running: (name, key) => runs.some(run => run.name === name && (key === undefined || run.group === key))
    });
    return out;
  };
  // Before the first Model, only what the Layers logged counts: the slots read it from there on.
  for (let index = 0; index < start; index++) {
    const entry = all[index];
    if (isLayer(entry)) layers.set(entry.instance, entry);
  }
  for (const entry of all.slice(start + 1)) {
    if (isLayer(entry)) {
      layers.set(entry.instance, entry);
      continue;
    }
    const state = states.get(entry.instance);
    if (entry._tag === "CommandEnded" || entry._tag === "CommandInterrupted" || entry._tag === "CommandDropped") {
      state?.runs.delete(`${entry.issued.seq}:${entry.issued.index}`);
      continue;
    }
    if (entry._tag === "QueryChanged") {
      // Without a Model yet, the write is in the instance's first surviving `Update`.
      if (state !== undefined) {
        state.results = {
          ...(state.results ?? bound?.empty),
          [entry.name]: resultOf(entry)
        };
      }
      continue;
    }
    if (entry._tag === "PropsChanged") {
      if (state !== undefined) {
        state.props = typeof entry.component === "string" ? decode(entry, "props", entry.props) : entry.props;
      }
      continue;
    }
    if (state === undefined || entry._tag === "Mounted") {
      // Mounted again at the same path: the replay starts over from it.
      latest = begin(entry);
      continue;
    }
    const recorded = read(entry);
    // The Update's record is what `update` read, so it holds even when earlier entries were evicted.
    state.props = recorded.props;
    state.boundary = entry.boundary;
    if (recorded.results !== undefined) state.results = recorded.results;
    const next = component.update(state.model, recorded.message, recorded.props, state.results, recorded.shared, recorded.collected);
    replayed++;
    const recomputed = {
      model: next.model,
      events: next.events,
      commands: next.commands.map(MessageLog.encodeCommand),
      lists: next.lists ?? [],
      sends: (next.sends ?? []).map(MessageLog.encodeSend)
    };
    if (!sameModel(recomputed.model, recorded.model) || !sameEvents(recomputed.events, recorded.events) || !sameCommands(recomputed.commands, recorded.commands) || !sameCommands(recomputed.lists, recorded.lists) || !sameCommands(recomputed.sends, recorded.sends)) {
      return result(state, {
        seq: entry.seq,
        message: recorded.message,
        recorded: {
          model: recorded.model,
          events: recorded.events,
          commands: recorded.commands,
          lists: recorded.lists,
          sends: recorded.sends
        },
        recomputed
      });
    }
    state.model = recomputed.model;
    issue(state, entry, recorded.commands);
  }
  return result(latest, undefined);
};
//# sourceMappingURL=replay.js.map