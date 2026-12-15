/**
 * What a component builds from `queries`: the query results an instance
 * holds beside its Model, their Schema, the opened views of `h` and `$`,
 * and the watches the runtime registers.
 *
 * A query result holds a snapshot: the last settled result of the query, at
 * the args it was taken for. The Model plus the results is an instance's state.
 *
 * @internal
 */
import * as Duration from "effect/Duration";
import * as Option from "effect/Option";
import * as Predicate from "effect/Predicate";
import * as AsyncResult from "effect/reactivity/AsyncResult";
import * as Schema from "effect/Schema";
import * as Stream from "effect/Stream";
import * as Subscription from "../Subscription.js";
import * as queryCore from "./queryCore.js";
// `Query` binds a component's queries through `queryCore.loaded`, so it's loaded whenever this runs.
const queryModule = () => queryCore.loaded;
const QueryTypeId = "~@effect/ui/Query";
/**
 * A component's bound `queries`. `undefined` without any.
 *
 * @internal
 */
export const boundOf = queryCore.boundOf;
/** @internal */
export const isWatchKey = queryCore.isWatchKey;
/** Whether the opened value includes an unconfirmed patch. */
const patched = (snapshot, argsKey) => {
  const data = queryModule().snapshotData(snapshot);
  return argsKey !== undefined && data?.argsKey === argsKey && data.patched;
};
/** A list's pages, with their items: the dedupe runs once per page array. */
const lists = /*#__PURE__*/new WeakMap();
const listOf = (def, pages) => {
  let out = lists.get(pages);
  if (out === undefined) {
    out = {
      items: def.list.ops.itemsOf(def, pages),
      pages
    };
    lists.set(pages, out);
  }
  return out;
};
/** One opened list per snapshot, so a view and `onChange` share it. */
const openedLists = /*#__PURE__*/new WeakMap();
/** One kept result per stored Success, so every read gets the same value. */
const kept = /*#__PURE__*/new WeakMap();
/** Keeps a stored Success while changed args load, unless `dropPrevious` is set. */
const open = (snapshot, argsKey, entry) => {
  if (argsKey === undefined) return AsyncResult.initial(false);
  const data = queryModule().snapshotData(snapshot);
  if (data?.result === undefined) return AsyncResult.initial(true);
  const {
    def,
    result
  } = data;
  if (data.argsKey === argsKey) {
    if (!entry.list) return result;
    let opened = openedLists.get(snapshot);
    if (opened === undefined) {
      const more = data.more ?? {
        _tag: "End"
      };
      opened = AsyncResult.map(result, pages => ({
        ...listOf(def, pages),
        more
      }));
      openedLists.set(snapshot, opened);
    }
    return opened;
  }
  if (entry.dropPrevious || result._tag !== "Success") {
    return AsyncResult.initial(true);
  }
  let out = kept.get(result);
  if (out === undefined) {
    out = AsyncResult.success(entry.list
    // Prevent pagination of the kept list; loadMore uses the current args.
    ? {
      ...listOf(def, result.value),
      more: {
        _tag: "Loading"
      }
    } : result.value, {
      waiting: true,
      timestamp: result.timestamp
    });
    kept.set(result, out);
  }
  return out;
};
/**
 * A keyed result opened at the query's keys: an entry per key in its order,
 * each the stored result or `Initial`, waiting, and `get` by args.
 */
const openKeyed = (def, snapshots, entries) => {
  const stored = queryModule().snapshotMapData(snapshots)?.entries;
  const opened = entries.map(entry => {
    const data = queryModule().snapshotData(stored?.get(entry.argsKey));
    return {
      args: entry.args,
      result: data?.result ?? AsyncResult.initial(true),
      patched: data?.patched ?? false
    };
  });
  const byKey = new Map(opened.map((entry, i) => [entries[i].argsKey, entry]));
  return Object.assign(opened, {
    get: args => Option.fromUndefinedOr(byKey.get(def.argsKey(args)))
  });
};
/**
 * Returns query arguments deduplicated by key, in first-occurrence order.
 */
const uniqueArgs = (component, name, def, args) => {
  if (!Array.isArray(args)) {
    throw new Error(`${component}: queries.${name} is a queryMany query, and its args must return an array.`);
  }
  const seen = new Set();
  const out = [];
  for (const one of args) {
    const argsKey = def.argsKey(one);
    if (seen.has(argsKey)) continue;
    seen.add(argsKey);
    out.push({
      args: one,
      argsKey
    });
  }
  return out;
};
const isQuery = u => Predicate.hasProperty(u, QueryTypeId);
/**
 * Checks the entries of `queries`. Throws at module load on an entry that
 * isn't `{ query, args }` or `{ queryMany, args }`.
 */
const parse = (component, queries) => {
  if (queries === undefined) return [];
  if (typeof queries !== "object" || queries === null) {
    throw new Error(`${component}: queries must be a record of { query, args } or { queryMany, args } entries.`);
  }
  return Object.entries(queries).map(([name, entry]) => {
    const fail = why => new Error(`${component}: queries.${name} ${why}`);
    if (typeof entry !== "object" || entry === null) {
      throw fail("must be { query, args } or { queryMany, args }.");
    }
    const {
      args,
      debounce,
      dropPrevious,
      query,
      queryMany,
      onChange,
      restore
    } = entry;
    if (query === undefined === (queryMany === undefined)) {
      throw fail("must have exactly one of query and queryMany.");
    }
    const definition = query ?? queryMany;
    if (!isQuery(definition)) {
      throw fail(`has a ${query === undefined ? "queryMany" : "query"} that isn't a Query.`);
    }
    if (typeof args !== "function") throw fail("must have an args function.");
    if (onChange !== undefined && typeof onChange !== "function") {
      throw fail("has an onChange that isn't a function.");
    }
    if (restore !== undefined && restore !== false) {
      throw fail("has a restore that isn't false.");
    }
    const list = queryModule().defOf(definition).list !== undefined;
    if (queryMany !== undefined && list) {
      throw fail("has an infinite query under queryMany. An infinite query takes query.");
    }
    return {
      name,
      query: definition,
      keyed: queryMany !== undefined,
      list,
      args: args,
      debounce: debounce === undefined ? undefined : Duration.toMillis(debounce),
      dropPrevious: dropPrevious === true,
      onChange: onChange,
      restore
    };
  });
};
/**
 * Binds `queries`. `undefined` without any.
 *
 * @internal
 */
export const bind = (component, queries) => {
  const entries = parse(component, queries);
  if (entries.length === 0) return undefined;
  const byName = new Map(entries.map(entry => [entry.name, entry]));
  const empty = {};
  let unsaved;
  const fields = {};
  const logFields = {};
  for (const entry of entries) {
    const def = queryModule().defOf(entry.query);
    empty[entry.name] = entry.keyed ? queryModule().makeSnapshotMap(def, entry.name, []) : queryModule().makeSnapshot(def, entry.name, undefined, undefined);
    fields[entry.name] = entry.keyed ? queryModule().snapshotMapSchema(entry.query, entry.name) : queryModule().snapshotSchema(entry.query, entry.name);
    logFields[entry.name] = entry.keyed ? queryModule().snapshotMapSchema(entry.query, entry.name, true) : queryModule().snapshotSchema(entry.query, entry.name, true);
    if (entry.restore === false) {
      ;
      (unsaved ??= {})[entry.name] = empty[entry.name];
    }
  }
  Object.freeze(empty);
  const stateKey = Symbol();
  const argsOf = (state, entry) => {
    let current = state.memo.get(entry.name);
    if (current !== undefined) return current;
    if (state.running.includes(entry.name)) {
      throw new Error(`${component}: the queries ${[...state.running.slice(state.running.indexOf(entry.name)), entry.name].join(" -> ")} read each other in a cycle.`);
    }
    state.running.push(entry.name);
    let args;
    try {
      args = entry.args(state.$);
    } finally {
      state.running.pop();
    }
    const def = queryModule().defOf(entry.query);
    if (entry.keyed) {
      const keyed = uniqueArgs(component, entry.name, def, args);
      current = {
        args: keyed.map(one => one.args),
        argsKey: undefined,
        entries: keyed
      };
    } else {
      current = {
        args,
        argsKey: args === undefined ? undefined : def.argsKey(args)
      };
    }
    state.memo.set(entry.name, current);
    return current;
  };
  // The two views share prototypes built once here, so a render defines no property.
  const view = (read, keyed) => {
    const proto = {};
    for (const entry of entries) {
      if (entry.keyed && keyed === undefined) continue;
      Object.defineProperty(proto, entry.name, {
        enumerable: true,
        get() {
          const state = this[stateKey];
          return entry.keyed ? keyed(state, entry) : read(state.results[entry.name], argsOf(state, entry).argsKey, entry);
        }
      });
    }
    return proto;
  };
  const openKeyedResult = (state, entry) => {
    let opened = state.opened.get(entry.name);
    if (opened === undefined) {
      opened = openKeyed(queryModule().defOf(entry.query), state.results[entry.name], argsOf(state, entry).entries);
      state.opened.set(entry.name, opened);
    }
    return opened;
  };
  const queriesProto = view(open, openKeyedResult);
  const patchedProto = view(patched, undefined);
  const viewOf = (proto, state) => {
    const out = Object.create(proto);
    out[stateKey] = state;
    return out;
  };
  const watchesOf = state => entries.flatMap(entry => {
    const current = argsOf(state, entry);
    const watchName = `~query/${entry.name}`;
    const watchOf = (args, argsKey, keyed) => {
      const marker = {
        entry,
        args,
        argsKey,
        keyed
      };
      return {
        [Subscription.TypeId]: Subscription.TypeId,
        // New args are a new key, so the old watcher goes before the new one registers.
        key: Subscription.keyOf(watchName, argsKey),
        name: watchName,
        deps: argsKey === undefined ? undefined : [argsKey],
        stream: Stream.never,
        [queryCore.markerKey]: marker
      };
    };
    if (current.entries === undefined) {
      return [watchOf(current.args, current.argsKey, false)];
    }
    // A keyed query: one watcher per unique key, and the group that collects their values.
    const group = {
      name: entry.name,
      query: entry.query,
      entries: current.entries
    };
    return [{
      [Subscription.TypeId]: Subscription.TypeId,
      key: Subscription.keyOf(watchName),
      name: watchName,
      deps: undefined,
      stream: Stream.never,
      [queryCore.groupKey]: group
    }, ...current.entries.map(one => watchOf(one.args, one.argsKey, true))];
  });
  const make = (model, props, results) => {
    const state = {
      $: undefined,
      results,
      memo: new Map(),
      opened: new Map(),
      running: []
    };
    const queries = viewOf(queriesProto, state);
    state.$ = {
      model,
      props,
      queries
    };
    return {
      queries,
      patched: viewOf(patchedProto, state),
      argsOf: name => argsOf(state, byName.get(name)),
      watches: () => watchesOf(state),
      changed: (name, changes) => {
        const entry = byName.get(name);
        return entry.keyed ? entry.onChange?.(queries[name], changes) : entry.onChange?.(queries[name]);
      }
    };
  };
  // One context per (model, props, results), shared by the watches and the view of that triple.
  const contexts = new WeakMap();
  return {
    entries,
    byName,
    empty,
    unsaved,
    schema: Schema.Struct(fields),
    logSchema: Schema.Struct(logFields),
    context: (model, props, results = empty) => {
      const found = contexts.get(results);
      if (found !== undefined && found.model === model && found.props === props) return found.context;
      const context = make(model, props, results);
      contexts.set(results, {
        model,
        props,
        context
      });
      return context;
    },
    snapshot: (entry, at, result, patched, more) => queryModule().makeSnapshot(queryModule().defOf(entry.query), entry.name, at, result, patched, more),
    snapshotMany: (entry, snapshots) => queryModule().makeSnapshotMap(queryModule().defOf(entry.query), entry.name, snapshots)
  };
};
//# sourceMappingURL=queries.js.map