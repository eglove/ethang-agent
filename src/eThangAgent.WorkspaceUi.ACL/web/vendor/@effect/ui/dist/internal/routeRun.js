import * as Cause from "effect/Cause";
import * as Clock from "effect/Clock";
import * as Context from "effect/Context";
import { warnOnce, warnUnencoded } from "./codecRun.js";
import { routed } from "./due.js";
import * as queryCore from "./queryCore.js";
import * as stateRestore from "./stateRestore.js";
const entryKey = (query, argsKey) => `${query}\u0000${argsKey}`;
/** @internal */
export const make = (hooks, root) => {
  const ctx = root.context;
  const report = Context.get(ctx, queryCore.Problems);
  let instance;
  let detach;
  const state = stateRestore.make({
    rootPath: root.path,
    entry: hooks.entry,
    restore: hooks.restore,
    onEncodeFailure: (inst, cause) => warnUnencoded(inst, ctx, cause),
    onAsyncEncode: inst => {
      warnOnce("late", inst, ctx, () => "its state encodes asynchronously, so history keeps it in memory only. Back and forward restore it, and " + "after a reload it starts from init.");
      return true;
    },
    onRestoreThrow: (inst, error) => warnOnce("restore", inst, ctx, () => "its restore threw, so history doesn't restore it. " + Cause.pretty(Cause.die(error)))
  });
  let made = 0;
  let recording = 0;
  const recorded = new Set();
  const views = new WeakMap();
  const viewOf = inst => {
    let view = views.get(inst);
    if (view === undefined) {
      view = {
        path: inst.path,
        get closed() {
          return inst.closed;
        },
        get failure() {
          return inst.failure;
        },
        get parent() {
          return inst.parent === undefined ? undefined : viewOf(inst.parent);
        },
        get env() {
          return inst.env;
        },
        component: inst.component,
        get children() {
          return stateRestore.childrenOf(inst.rendered).map(viewOf);
        },
        born: ++made,
        shares: undefined,
        watched: undefined
      };
      views.set(inst, view);
    }
    return view;
  };
  let walk;
  const runtime = () => walk ??= {
    now: () => Context.get(ctx, Clock.Clock).currentTimeMillisUnsafe(),
    report: problem => queryCore.report(ctx, problem),
    cache: () => queryCore.loaded.run.cacheOf(instance),
    entryKey,
    root: () => viewOf(instance),
    since: () => ({
      born: made,
      build: instance?.tree.builds ?? 0
    }),
    lastFailedBuild: () => instance?.tree.failedBuild ?? 0,
    record: () => {
      recording++;
      let open = true;
      return () => {
        if (!open) return;
        open = false;
        if (--recording > 0) return;
        for (const at of recorded) at.watched = undefined;
        recorded.clear();
      };
    },
    recorded
  };
  const declared = new WeakMap();
  const declare = (inst, declaration) => {
    const current = declared.get(inst);
    if (declaration === undefined) {
      if (current === undefined) return;
      declared.delete(inst);
      return current.release?.();
    }
    if (current !== undefined) {
      current.declaration = declaration;
      return;
    }
    const added = {
      declaration,
      release: undefined
    };
    declared.set(inst, added);
    added.release = hooks.prefetch(runtime(), viewOf(inst), added);
    (inst.closers ??= []).push(() => declare(inst, undefined));
  };
  const handle = {
    get hydrated() {
      return root.hydrated?.() ?? false;
    },
    static: root.static ?? false,
    path: root.path,
    container: root.container,
    flush: root.flush,
    since: root.since,
    snapshot: out => {
      if (instance !== undefined) state.snapshot(instance, out);
    },
    navigated: () => {
      root.navigated?.();
      state.pop();
    },
    restored: () => {
      state.clear();
    },
    still: on => {
      instance?.tree.transitions?.still(on);
    },
    report,
    declare: declare
  };
  return {
    handle,
    init: (inst, first, adopted) => {
      const view = viewOf(inst);
      if (recording > 0) {
        view.watched = new Set();
        recorded.add(view);
      }
      return state.init(inst, first, adopted);
    },
    restored: state.restored,
    hold: state.hold,
    heldFor: state.heldFor,
    attach: inst => {
      instance = inst;
      routed.add(inst.tree);
      inst.tree.watched = (at, query, argsKey) => views.get(at)?.watched?.add(entryKey(query, argsKey));
      state.watch(inst.tree);
      detach = hooks.attach(handle);
    },
    flushed: () => {
      if (instance === undefined) return;
      hooks.afterFlush(handle, {
        flush: root.flush(),
        title: instance.tree.head?.title,
        buildsPendingSince: root.buildsPendingSince,
        decoding: state.holding
      });
    },
    detach: () => {
      instance = undefined;
      detach?.();
      detach = undefined;
    }
  };
};
//# sourceMappingURL=routeRun.js.map