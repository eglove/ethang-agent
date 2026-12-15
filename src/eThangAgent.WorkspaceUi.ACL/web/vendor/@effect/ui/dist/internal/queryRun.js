import * as Cause from "effect/Cause";
import * as Context from "effect/Context";
import * as Duration from "effect/Duration";
import * as Effect from "effect/Effect";
import { defer } from "./due.js";
import { follow, fork, servicesOf } from "./fork.js";
import * as Kernel from "./kernel.js";
import * as queryCore from "./queryCore.js";
import * as subscriptionCore from "./subscriptions.js";
const loaded = () => queryCore.loaded;
const roots = /*#__PURE__*/new WeakMap();
const states = /*#__PURE__*/new WeakMap();
const cacheIn = ctx => {
  const cell = Context.getOrUndefined(ctx, queryCore.CacheKey);
  if (cell !== undefined) return loaded().internals(cell);
  return loaded().buildCache(ctx, {
    visibility: Context.get(ctx, queryCore.Visibility),
    connectivity: Context.get(ctx, queryCore.Connectivity),
    report: Context.get(ctx, queryCore.Problems)
  }).cache;
};
const rootOf = inst => {
  const tree = inst.tree;
  let root = roots.get(tree);
  if (root === undefined) {
    const made = root = {
      cache: cacheIn(servicesOf(inst.env)),
      hold: undefined
    };
    roots.set(tree, made);
    tree.cached?.();
    const work = tree.work;
    tree.work = idle => work?.(idle) === true || idle && release(made);
  }
  return root;
};
/** @internal */
// oxlint-disable-next-line effect/no-unused-internal
export const cacheOf = inst => rootOf(inst).cache;
/** Opens the pass's hold, which endPass releases. */
const holdOf = inst => {
  const root = rootOf(inst);
  root.hold ??= root.cache.hold();
  return root;
};
const release = root => {
  const held = root.hold;
  if (held === undefined) return false;
  root.hold = undefined;
  held();
  return true;
};
const endPass = inst => {
  if (inst.tree.flushing) return;
  const root = roots.get(inst.tree);
  if (root !== undefined) release(root);
};
const stateOf = inst => {
  let state = states.get(inst);
  if (state === undefined) {
    const made = state = {
      watches: new Map(),
      keyed: new Map(),
      loads: new Set(),
      queued: false,
      synced: false,
      mounting: false
    };
    states.set(inst, made);
    (inst.closers ??= []).push(() => releaseAll(made));
    (inst.swaps ??= []).push(() => swap(inst, made));
  }
  return state;
};
const boundOf = inst => queryCore.boundOf(inst.component);
const failWith = (inst, error, key) => Kernel.fail(inst, "subscription", Cause.isCause(error) ? error : Cause.die(error), undefined, undefined, key);
/** With `inst`, the fetch is abandoned at the pass's end unless a watcher takes it over. */
const releaseWatch = (running, inst) => {
  if (running.released) return;
  running.released = true;
  running.debounce?.interruptUnsafe();
  if (running.handle === undefined) return;
  if (inst !== undefined) holdOf(inst);
  running.handle.unregister(inst !== undefined);
};
const releaseAll = state => {
  for (const running of state.watches.values()) releaseWatch(running);
  for (const cancel of state.loads) cancel();
  state.loads.clear();
};
/** @internal */
// oxlint-disable-next-line effect/no-unused-internal
export const closing = inst => {
  const state = states.get(inst);
  if (state !== undefined) releaseAll(state);
};
const swap = (inst, state) => {
  for (const running of state.watches.values()) releaseWatch(running, inst);
  state.watches.clear();
  state.keyed.clear();
  state.synced = false;
  for (const cancel of state.loads) cancel();
  state.loads.clear();
  const results = inst.results;
  inst.results = undefined;
  if (results === undefined) return;
  const bound = boundOf(inst);
  for (const entry of bound.entries) {
    const result = bound.empty[entry.name];
    if (results[entry.name] !== result) {
      inst.tree.log?.(inst, {
        _tag: "QueryChanged",
        name: entry.name,
        result
      });
    }
  }
};
const against = (inst, go) => {
  if (inst.closed) return;
  if (inst.hold?.(() => against(inst, go))) return;
  const env = inst.env;
  if (env.ctx !== undefined) return go(env.ctx);
  if (env.cause === undefined) {
    env.waiting.push(() => {
      against(inst, go);
      endPass(inst);
    });
    return;
  }
  go(servicesOf(env));
};
/** @internal */
// oxlint-disable-next-line effect/no-unused-internal
export const sync = (inst, next) => {
  if (inst.closed || inst.tree.host.inert) return;
  const state = stateOf(inst);
  follows(inst, state, next);
  if (next === undefined && state.keyed.size > 0 && !inst.closed) {
    drainKeyed(inst, state);
  }
  endPass(inst);
};
const follows = (inst, state, next) => {
  const folds = watch(inst, state);
  if (inst.closed) return;
  if (inst.component.subscriptions !== undefined) subscriptionCore.loaded?.(inst);
  for (const fold of folds) fold();
  const lists = next?.lists;
  if (lists !== undefined) {
    for (const list of lists) issueList(inst, state, list);
  }
  if (state.keyed.size > 0) requestKeyed(inst, state);
};
/** @internal */
// oxlint-disable-next-line effect/no-unused-internal
export const first = inst => {
  if (inst.tree.host.inert) return;
  const state = stateOf(inst);
  state.mounting = true;
  for (const fold of watch(inst, state)) fold();
  if (state.keyed.size > 0) drainKeyed(inst, state);
  state.mounting = false;
  endPass(inst);
};
const watch = (inst, state) => {
  const bound = boundOf(inst);
  inst.results ??= bound.empty;
  let declared;
  try {
    declared = bound.context(inst.model, inst.props, inst.results).watches();
  } catch (error) {
    failWith(inst, error);
    return [];
  }
  const markers = new Map();
  for (const subscription of declared) {
    const marker = queryCore.markerOf(subscription);
    if (marker !== undefined) {
      if (!markers.has(subscription.key)) markers.set(subscription.key, marker);
      continue;
    }
    const group = queryCore.groupOf(subscription);
    const run = state.keyed.get(group.name);
    if (run !== undefined) run.group = group;else {
      state.keyed.set(group.name, {
        group,
        logKey: subscriptionCore.keyOf(`~query/${group.name}`),
        values: new Map(),
        changes: new Set()
      });
    }
  }
  const watches = state.watches;
  for (const [key, running] of watches) {
    if (markers.has(key)) continue;
    watches.delete(key);
    releaseWatch(running, inst);
    if (running.marker.keyed) {
      const run = state.keyed.get(running.marker.entry.name);
      run?.values.delete(running.marker.argsKey);
      run?.changes.delete(running.marker.argsKey);
    }
  }
  let folds = [];
  for (const [key, marker] of markers) {
    const existing = watches.get(key);
    if (existing !== undefined) {
      existing.marker = marker;
      continue;
    }
    const def = loaded().defOf(marker.entry.query);
    const fetchKey = marker.argsKey === undefined ? undefined : def.logKey(marker.args, marker.argsKey);
    const logKey = fetchKey === undefined ? key : subscriptionCore.keyOf(`~query/${marker.entry.name}`, fetchKey);
    const running = {
      marker,
      logKey,
      handle: undefined,
      released: false,
      debounce: undefined
    };
    watches.set(key, running);
    if (marker.argsKey === undefined) continue;
    inst.tree.watched?.(inst, def.name, marker.argsKey);
    const at = {
      args: marker.args,
      argsKey: marker.argsKey
    };
    let last;
    const send = (result, patched, more) => {
      if (running.released || inst.closed) return;
      if (last !== undefined && last.patched === patched && loaded().sameMore(last.more, more) && queryCore.sameResult(last.result, result)) return;
      last = {
        result,
        patched,
        more
      };
      if (running.marker.keyed) {
        const run = state.keyed.get(running.marker.entry.name);
        run.values.set(at.argsKey, {
          args: at.args,
          result,
          patched
        });
        run.changes.add(at.argsKey);
        return requestKeyed(inst, state);
      }
      follow(inst.tree)(() => {
        Kernel.renderAbove(inst);
        if (running.released || inst.closed) return;
        const entry = running.marker.entry;
        writeResult(inst, state, entry, bound.snapshot(entry, at, result, patched, more), [], logKey);
      });
    };
    const go = ctx => {
      if (inst.closed || running.released) return;
      const fetcher = Context.getOrUndefined(ctx, marker.entry.query);
      if (fetcher === undefined) {
        return failWith(inst, new Error(`${inst.path}: nothing provides the query ${JSON.stringify(def.name)}`), logKey);
      }
      const handle = holdOf(inst).cache.watch(def, marker.args, fetcher, send, cause => {
        if (!running.released) {
          follow(inst.tree)(() => failWith(inst, cause, logKey));
        }
      }, {
        patched: true
      });
      running.handle = handle;
      const fold = () => {
        const current = handle.patchedView();
        if (current.result._tag !== "Initial") {
          send(current.result, current.patched, handle.more());
        }
      };
      if (folds !== undefined) folds.push(fold);else fold();
    };
    const start = () => against(inst, go);
    if (marker.entry.debounce === undefined || !state.synced || inst.tree.host.server !== undefined || !wouldFetch(inst, def, marker.args)) {
      start();
      continue;
    }
    const resume = follow(inst.tree);
    running.debounce = fork(inst.tree, servicesOf(inst.env), Effect.andThen(Effect.sleep(Duration.millis(marker.entry.debounce)), Effect.sync(() => resume(() => {
      running.debounce = undefined;
      start();
      endPass(inst);
    }))));
  }
  if (!state.mounting) state.synced = true;
  const out = folds;
  folds = undefined;
  return out;
};
const wouldFetch = (inst, def, args) => {
  const info = rootOf(inst).cache.inspect(def, args);
  return info === undefined || info.watchers === 0 && info.fetch === "none" && info.stale;
};
const requestKeyed = (inst, state) => {
  if (state.queued) return;
  state.queued = true;
  defer(inst.tree, () => {
    state.queued = false;
    Kernel.renderAbove(inst);
    drainKeyed(inst, state);
  });
};
/** @internal */
// oxlint-disable-next-line effect/no-unused-internal
export const drain = inst => {
  const state = states.get(inst);
  if (state !== undefined && state.keyed.size > 0) drainKeyed(inst, state);
};
const drainKeyed = (inst, state) => {
  let sent = true;
  while (sent) {
    sent = false;
    for (const run of state.keyed.values()) {
      if (inst.closed) return;
      if (deliverKeyed(inst, state, run)) sent = true;
    }
  }
};
const deliverKeyed = (inst, state, run) => {
  const group = run.group;
  const declared = new Set(group.entries.map(entry => entry.argsKey));
  const changes = group.entries.flatMap(entry => {
    const value = run.changes.has(entry.argsKey) ? run.values.get(entry.argsKey) : undefined;
    return value === undefined ? [] : [{
      args: value.args,
      result: value.result
    }];
  });
  const results = inst.results;
  const held = loaded().snapshotMapData(results?.[group.name]);
  let prune = false;
  for (const key of held?.entries.keys() ?? []) {
    if (!declared.has(key)) {
      prune = true;
      break;
    }
  }
  run.changes.clear();
  if (!prune && changes.length === 0) return false;
  const bound = boundOf(inst);
  const entry = bound.byName.get(group.name);
  const snapshot = bound.snapshotMany(entry, group.entries.flatMap(at => {
    const value = run.values.get(at.argsKey);
    return value === undefined ? [] : [bound.snapshot(entry, at, value.result, value.patched, undefined)];
  }));
  follow(inst.tree)(() => writeResult(inst, state, entry, snapshot, changes, run.logKey));
  return true;
};
const writeResult = (inst, state, entry, result, changes, key) => {
  if (inst.closed) return;
  const bound = boundOf(inst);
  const results = inst.results ?? bound.empty;
  if (queryCore.sameResult(results[entry.name], result)) return;
  inst.results = {
    ...results,
    [entry.name]: result
  };
  const seq = inst.tree.log?.(inst, {
    _tag: "QueryChanged",
    name: entry.name,
    result
  });
  if (state.mounting) {
    for (const fold of watch(inst, state)) fold();
  } else {
    Kernel.markDirty(inst);
    follows(inst, state);
  }
  if (entry.onChange === undefined || inst.closed) return;
  let message;
  try {
    message = bound.context(inst.model, inst.props, inst.results).changed(entry.name, changes);
  } catch (error) {
    return failWith(inst, error, key);
  }
  if (message !== undefined) {
    Kernel.send(inst, message, {
      _tag: "Query",
      name: entry.name,
      seq
    });
  }
};
const issueList = (inst, state, list) => {
  if (inst.closed) return;
  const bound = boundOf(inst);
  const field = bound.byName.get(list.name);
  if (field === undefined || !field.list) return;
  let args;
  try {
    args = bound.context(inst.model, inst.props, inst.results).argsOf(field.name).args;
  } catch (error) {
    return failWith(inst, error);
  }
  if (args === undefined) return;
  const server = inst.tree.host.server;
  if (server !== undefined) {
    return server.drop(inst, `$.${list.op}(${JSON.stringify(list.name)})`, undefined);
  }
  const def = loaded().defOf(field.query);
  const cache = rootOf(inst).cache;
  if (list.op === "reset") return cache.reset(def, args);
  against(inst, ctx => {
    if (inst.closed) return;
    const fetcher = Context.getOrUndefined(ctx, field.query);
    if (fetcher === undefined) return;
    let done = false;
    let cancel;
    cancel = cache.loadMore(def, args, fetcher, () => {
      done = true;
      if (cancel !== undefined) state.loads.delete(cancel);
    });
    if (!done) state.loads.add(cancel);
  });
};
//# sourceMappingURL=queryRun.js.map