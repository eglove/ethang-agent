/**
 * @internal
 */
import * as hotSessions from "#hot";
import * as Clock from "effect/Clock";
import * as Context from "effect/Context";
import * as Duration from "effect/Duration";
import * as Effect from "effect/Effect";
import * as Fiber from "effect/Fiber";
import * as AsyncResult from "effect/reactivity/AsyncResult";
import * as Scheduler from "effect/Scheduler";
import * as Scope from "effect/Scope";
import * as Command from "../Command.js";
import * as View from "../View.js";
import * as domHost from "./domHost.js";
import * as Executor from "./executor.js";
import { inline } from "./fork.js";
import * as heads from "./heads.js";
import * as Kernel from "./kernel.js";
import * as lazy from "./lazy.js";
import * as messageLog from "./messageLog.js";
import * as owners from "./owners.js";
import { childName, rootPath, segment, slotSegment } from "./paths.js";
import * as queryCore from "./queryCore.js";
import { scopeAddFinalizerUnsafe } from "./scope.js";
import * as serialize from "./serialize.js";
import * as serverHost from "./serverHost.js";
import * as services from "./services.js";
import * as transitionRun from "./transitionRun.js";
export { stateCodecOf } from "./stateCodec.js";
/** @internal */
export const eventOwners = handlers => {
  const out = {};
  for (const event in handlers) {
    const handler = handlers[event];
    if (handler?.["~fire"] !== undefined) {
      out[event] = handler.layers.map(layer => layer.inst.path);
    }
  }
  return out;
};
const noCommands = [];
const unchanged = {
  _tag: "Ignored",
  reason: "unchanged"
};
const noHead = {
  title: undefined
};
let sessions = 0;
const bridge = (host, step, ownsHead) => ({
  createElement: (tag, props) => {
    const node = host.createElement(tag, props);
    if (tag.length === 4 && node?.nodeName === "FORM") {
      host.setEvents(node, View.noFields, () => false, View.noFields);
    }
    return node;
  },
  createText: text => host.createText(text),
  setText: (node, text) => host.setText(node, text),
  setAttr: (node, name, value, previous) => host.setAttr(node, name, value, previous),
  normalizeAttrs: host.normalizeAttrs === undefined ? undefined : (node, attrs) => host.normalizeAttrs(node, attrs),
  setProp: (node, name, value) => host.setProp(node, name, value),
  setEvents: (node, rec) => {
    const view = rec.v;
    host.setEvents(node, view.handlers, (event, handler, payload, onMessage) => step(() => {
      const inst = rec.inst;
      if (inst.closed) return false;
      if (handler?.["~fire"] !== undefined) {
        return handler["~fire"](payload, event, onMessage);
      }
      const message = inst.message(handler, () => payload);
      if (message === undefined) return false;
      onMessage?.(rec.v.eventOptions[event] ?? View.noFields);
      Kernel.send(inst, message, event);
      return true;
    }), view.eventOptions);
    host.events?.listen(view.handlers, view.eventOptions);
  },
  insert: (parent, node, before) => host.insertBefore(parent, node, before ?? undefined),
  remove: (_parent, node) => host.remove(node),
  createContainer: host.createContainer === undefined ? undefined : () => host.createContainer(),
  parentOf: node => host.parentOf(node),
  nextOf: node => host.nextOf(node) ?? null,
  commit: host.commit === undefined ? undefined : () => host.commit(),
  controlled: host.controlled.size === 0 ? undefined : host.controlled,
  runsMounts: host.runsMounts,
  head: ownsHead && host.head !== undefined ? head => host.head(head) : undefined,
  transitions: host.viewTransition === undefined ? undefined : transitionRun.make(host.viewTransition),
  unmounting: host.unmounting === undefined ? undefined : (container, nodes) => host.unmounting(container, nodes)
});
const reportTo = (ctx, failures) => {
  const onUnhandled = Context.getOrUndefined(ctx, services.Unhandled);
  return (path, where, cause, unhandled) => {
    const failure = {
      path,
      in: where,
      cause
    };
    failures?.push(failure);
    if (unhandled) onUnhandled?.(failure);
    Effect.runForkWith(ctx)(Effect.logError(`${path} failed in ${where}`, cause));
  };
};
const serverHooks = (ctx, record, deferred) => {
  const report = problem => queryCore.report(ctx, problem);
  return {
    drop: (inst, name, issued) => {
      if (issued !== undefined) {
        record(inst, {
          _tag: "CommandDropped",
          name,
          issued,
          reason: "server"
        });
      }
      report(new Command.ServerCommandIssued({
        path: inst.path,
        command: name,
        message: issued === undefined ? `[@effect/ui] ${inst.path}'s update issued ${name} during server rendering, and it was dropped. The server renders a list's first page only.` : `[@effect/ui] ${inst.path}'s update issued ${name} during server rendering, and it was dropped. No Command runs on the server: read data with a query.`
      }));
    },
    defer: inst => {
      deferred.add(inst);
    },
    report
  };
};
const idleOf = (executor, root, cache) => {
  const waiters = [];
  let checking = false;
  const check = () => {
    if (waiters.length === 0 || checking) return;
    checking = true;
    executor.schedule(() => {
      checking = false;
      const instance = root();
      const tree = instance?.tree;
      if (tree === undefined || tree.scheduled || tree.dirty.length > 0 || (tree.building?.size ?? 0) > 0) return;
      const made = cache();
      if (made !== undefined && made.pending().length > 0) return;
      if (loadsOf(instance).length > 0) return;
      for (const f of waiters.splice(0)) f();
    });
  };
  return {
    check,
    when: f => {
      waiters.push(f);
      check();
    }
  };
};
const makeCell = (ctx, options, server, onMake) => {
  let made;
  const get = () => {
    if (made === undefined) {
      made = queryCore.loaded.buildCache(ctx, {
        visibility: Context.get(ctx, queryCore.Visibility),
        connectivity: Context.get(ctx, queryCore.Connectivity),
        report: Context.get(ctx, queryCore.Problems),
        idleTimeToLive: options?.query?.idleTimeToLive,
        settleOnce: server !== undefined,
        fetches: server === undefined || server.fetches
      });
      onMake(made.cache);
    }
    return made.cache;
  };
  const cell = {
    [queryCore.CacheTypeId]: queryCore.CacheTypeId,
    [queryCore.CacheCellTypeId]: get
  };
  return {
    cell,
    cache: () => queryCore.loaded === undefined ? undefined : get(),
    made: () => made?.cache,
    dispose: Effect.suspend(() => made?.dispose ?? Effect.void)
  };
};
const isClosed = scope => scope.state._tag === "Closed";
const withProps = (rootProps, f) => Effect.isEffect(rootProps) ? Effect.flatMap(rootProps, f) : f(rootProps);
const fromRenderer = ctx => {
  const host = Context.get(ctx, services.Renderer).host;
  return {
    elements: host.elements,
    mounts: domHost.doms.has(host) ? owners.dom : owners.mountsOf(host),
    make: (container, ownsHead, step) => {
      const dom = domHost.doms.get(host)?.make(container, {
        head: ownsHead,
        step
      });
      return {
        base: dom ?? bridge(host, step, ownsHead),
        dom
      };
    }
  };
};
const fromDom = (makeDom, elements) => ({
  elements,
  mounts: owners.dom,
  make: (container, ownsHead, step) => {
    const dom = makeDom(container, {
      head: ownsHead,
      step
    });
    return {
      base: dom,
      dom
    };
  }
});
const mountCore = (component, props, container, hostOf, options) => {
  const path = rootPath(component, options?.key);
  const go = decoded => Effect.uninterruptible(Effect.contextWith(ctx => {
    const owner = Context.get(ctx, Scope.Scope);
    if (isClosed(owner)) return Effect.interrupt;
    let made;
    let ready = false;
    let waiters;
    scopeAddFinalizerUnsafe(owner, {}, () => {
      const close = Effect.suspend(() => made?.close ?? Effect.void);
      return Effect.suspend(() => ready ? close : Effect.flatMap(Effect.callback(resume => {
        if (ready) resume(Effect.void);else (waiters ??= []).push(() => resume(Effect.void));
      }), () => close));
    });
    try {
      made = start(component, path, props, container, ctx, options, hostOf(ctx), undefined, decoded && [path, decoded]);
    } finally {
      ready = true;
      if (waiters !== undefined) {
        for (const wake of waiters) wake();
      }
    }
    return isClosed(owner) ? Effect.interrupt : Effect.succeed(made.root);
  }));
  const hydrate = options?.hydrate;
  return hydrate === undefined ? go(undefined) : hydrate.decode(component, path, go);
};
/** @internal */
export const mount = (component, rootProps, container, options) => Effect.contextWith(ctx => withProps(rootProps, props => mountCore(component, props, container, fromRenderer, Context.get(ctx, services.Renderer).host.hot === true ? {
  ...options,
  hot: hotSessions.openHost()
} : options)));
/**
 * Takes resolved props: `BrowserHost.mountRoot` runs a props Effect before
 * a hot snapshot clears the container.
 *
 * @internal
 */
export const mountDom = (component, props, container, makeDom, elements, options) => mountCore(component, props, container, () => fromDom(makeDom, elements), options);
const start = (component, path, props, container, caller, options, hostInput, server, decodedRoot) => {
  const ctx = onScheduler(caller, options?.scheduler);
  const logService = Context.get(ctx, messageLog.MessageLog);
  const executor = Context.get(ctx, Executor.CurrentExecutor);
  const clock = Context.get(ctx, Clock.Clock);
  const session = `${clock.currentTimeMillisUnsafe().toString(36)}-k${(sessions++).toString(36)}`;
  let flushes = 0;
  let inFlush = true;
  const since = () => inFlush ? flushes : flushes + 1;
  const recording = messageLog.recorder === undefined ? messageLog.silent : messageLog.recorder(logService, clock, session, component.definition.name);
  let initCommands;
  const hydrate = options?.hydrate;
  const hot = options?.hot;
  const record = (inst, draft) => {
    if (initCommands !== undefined && draft._tag === "Mounted") {
      draft = {
        ...draft,
        commands: initCommands
      };
      initCommands = undefined;
    }
    if (hydrating !== undefined) {
      const next = hydrating.record(inst, draft);
      if (!("_tag" in next)) return next.seq;
      draft = next;
    }
    if (draft._tag === "Mounted" && (routing?.restored(inst) === true || hot?.restored(inst) === true)) {
      draft = {
        ...draft,
        adopted: true
      };
    }
    const seq = recording.record(inst, draft);
    if (inst === dispatching && outcome === undefined && (draft._tag === "Update" || draft._tag === "Failed")) {
      outcome = {
        _tag: draft._tag === "Update" ? "Updated" : "Failed",
        seq: seq ?? -1
      };
    }
    return seq;
  };
  let dispatching;
  let outcome;
  const dispatchTo = (inst, message) => {
    const reason = inst.closed ? "closed" : hydrating?.isWaiting(inst) === true ? "waiting" : frozen ? "frozen" : undefined;
    if (reason !== undefined) return {
      _tag: "Ignored",
      reason
    };
    dispatching = inst;
    outcome = undefined;
    try {
      recording.step(() => Kernel.send(inst, message));
    } finally {
      dispatching = undefined;
    }
    return outcome ?? unchanged;
  };
  const hooks = Context.getOrUndefined(ctx, services.RootHooks);
  const building = flush => {
    let count = 0;
    for (const stamp of kernelRoot?.instance.tree.building ?? []) {
      if (stamp.flush >= flush) count++;
    }
    return count;
  };
  const ownsHead = options?.head !== false;
  const {
    base,
    dom
  } = hostInput.make(container, ownsHead, recording.step);
  const deferred = new Set();
  let hydrating;
  const routing = hooks?.kernel?.(hooks, {
    path,
    container,
    context: ctx,
    flush: () => flushes,
    since,
    buildsPendingSince: building,
    hydrated: () => kernelRoot !== undefined && hydrating?.adopts(kernelRoot.instance) === true,
    static: hydrate?.static === true,
    navigated: () => {
      hydrating?.closeWindow();
      hot?.clear();
    }
  });
  const bridged = {
    ...base,
    hold: hot === undefined ? routing?.hold : (owner, rec, at, component) => hot.hold(owner, rec, at, component) ?? routing?.hold(owner, rec, at, component) ?? false,
    commit: () => {
      base.commit?.();
      hydrating?.commit();
      routing?.flushed();
      hot?.flushed(building);
      idle?.check();
    },
    server: server?.hooks(ctx, record, deferred)
  };
  hydrating = hydrate?.open({
    path,
    container,
    bridged,
    base,
    dom: dom !== undefined,
    record: recording.record,
    at: clock.currentTimeMillisUnsafe(),
    decodedRoot,
    heldFor: routing?.heldFor,
    cache: () => queries.made()
  });
  const idle = server?.idle(executor, () => kernelRoot?.instance, () => queries.made());
  const fallback = options?.fallback;
  let frozen = false;
  const queries = makeCell(ctx, options, server, cache => {
    cache.onFetch(event => {
      if (!frozen) recording.tree({
        _tag: "FetchStarted",
        ...event
      });
    });
    if (idle !== undefined) cache.onFetchEnd(idle.check);
    hydrating?.onCache(cache);
  });
  if (hydrating?.hasQuery) queries.cache();
  let kernelRoot;
  kernelRoot = recording.session(() => Kernel.mount(component, props, container, bridged, {
    path,
    context: Context.add(Context.add(ctx, queryCore.CacheKey, queries.cell), services.CurrentRoot, () => routing?.handle),
    init: inst => {
      const made = inst.component;
      const elements = made.elements;
      if (elements !== undefined && hostInput.elements !== "any" && !hostInput.elements.includes(elements.name)) {
        throw new Error(`${made.definition.name} renders ${elements.name} elements, and this host shows ${hostInput.elements.join(", ")}`);
      }
      const first = inst.component.init(inst.props);
      const adopted = hydrating?.init(inst, first) ?? hot?.init(inst, first);
      if (adopted !== undefined) {
        return routing === undefined ? adopted : routing.init(inst, adopted, true);
      }
      if (server !== undefined && first.commands.length > 0) {
        initCommands = first.commands;
        return {
          model: first.model,
          commands: noCommands,
          events: first.events,
          lists: first.lists,
          sends: first.sends,
          viewTransition: first.viewTransition
        };
      }
      return routing === undefined ? first : routing.init(inst, first);
    },
    log: record,
    slow: Context.get(ctx, services.SlowPhases)?.(ctx),
    onEmit: options?.onEmit,
    schedule: task => {
      const run = recording.follow();
      executor.schedule(() => {
        flushes++;
        inFlush = true;
        try {
          run(task);
        } finally {
          inFlush = false;
        }
      });
    },
    follow: recording.follow,
    apart: recording.apart,
    unwired: true,
    report: reportTo(ctx, server?.failures),
    fallback: fallback === undefined ? undefined : cause => View.toNode(fallback(AsyncResult.failure(cause), View.makeHelper({}, component.elements)))
  }));
  inFlush = false;
  hydrating?.end();
  const mounted = kernelRoot;
  const instance = mounted.instance;
  const tree = instance.tree;
  if (routing !== undefined) {
    routing.attach(instance);
    routing.flushed();
  }
  if (hot !== undefined) {
    hot.attach(instance);
    hot.flushed(building);
  }
  tree.flush = since;
  const head = () => tree.head?.value ?? component.elements?.head?.merge({
    entries: [],
    children: []
  }) ?? noHead;
  const root = {
    path: instance.path,
    session,
    container,
    mounts: hostInput.mounts,
    instance: instance,
    model: () => instance.failure === undefined ? instance.model : undefined,
    send: message => recording.step(() => mounted.send(message)),
    setProps: props => recording.step(() => mounted.setProps(props)),
    find: born => findIn(instance, born, recording.numberOf),
    numberOf: recording.numberOf,
    dispatch: (inst, message) => Effect.callback(resume => {
      const target = inst;
      const go = () => resume(Effect.succeed(dispatchTo(target, message)));
      if (tree.transitions?.waits(target)) tree.transitions.wait(go);else go();
    }),
    get cache() {
      return queries.cache() ?? {
        pending: () => []
      };
    },
    crashed: () => instance.failure,
    flush: () => flushes,
    buildsPendingSince: building,
    head,
    adoptionHead: () => hydrating === undefined ? head() : hydrating.adoptionHead(),
    adopted: hydrating === undefined ? Effect.void : hydrating.adopted,
    waiting: () => hydrating === undefined ? noCommands : hydrating.waiting(),
    freeze: () => {
      if (!frozen) {
        tree.transitions?.settle();
        if (!tree.closed && (tree.scheduled || tree.dirty.length > 0)) {
          Kernel.flush(tree);
        }
        frozen = tree.closed = true;
      }
      return queries.made();
    }
  };
  hydrating?.finish(root.head);
  owners.count(hostInput.mounts, container, 1);
  const awaitOwned = Effect.suspend(() => tree.owned === undefined || tree.owned.size === 0 ? Effect.void : Effect.andThen(Fiber.awaitAll([...tree.owned]), awaitOwned));
  // Init Commands start once the host is wired: after hydration ends and routing attaches.
  Kernel.leave(tree);
  return {
    root,
    deferred,
    idle,
    close: Effect.suspend(() => {
      owners.count(hostInput.mounts, container, -1);
      hydrating?.close();
      routing?.detach();
      hot?.detach();
      dom?.dispose();
      if (frozen) tree.closed = false;
      // A hook's throw surfaces only after teardown and cleanup.
      let failed = Effect.void;
      try {
        base.unmounting?.(container, Kernel.nodesOf(instance.rendered, []));
      } catch (error) {
        failed = Effect.die(error);
      }
      mounted.close();
      return Effect.andThen(awaitOwned, Effect.andThen(queries.dispose, failed));
    })
  };
};
const findIn = (inst, born, numberOf) => {
  if (inst.closed) return undefined;
  if (numberOf(inst) === born) return inst;
  const found = inst.rendered === undefined ? undefined : findInRec(inst.rendered, born, numberOf);
  if (found !== undefined) return found;
  for (const entry of inst.kept?.children() ?? []) {
    const found = findIn(entry.inst, born, numberOf);
    if (found !== undefined) return found;
  }
  return undefined;
};
const findInRec = (rec, born, numberOf) => {
  if (rec.v._tag === "Child" && rec.inst.at === rec) {
    return findIn(rec.inst, born, numberOf);
  }
  const kids = rec.kids;
  if (kids === undefined) return undefined;
  for (const kid of kids) {
    const found = findInRec(kid, born, numberOf);
    if (found !== undefined) return found;
  }
  return undefined;
};
/** @internal */
export const pending = root => pendingOf(root.instance);
/** @internal */
export const loads = root => loadsOf(root.instance);
const pendingOf = (inst, out = []) => {
  const runs = inst.runs;
  if (runs !== undefined) {
    for (const run of runs.pending()) {
      out.push({
        path: inst.path,
        ...run
      });
    }
  }
  if (inst.rendered !== undefined) pendingIn(inst.rendered, out);
  return out;
};
const pendingIn = (rec, out) => {
  const kids = rec.kids;
  if (kids !== undefined) {
    for (const kid of kids) pendingIn(kid, out);
  } else if (rec.v._tag === "Child" && !rec.inst.closed) pendingOf(rec.inst, out);
};
const loadsOf = root => {
  const out = [];
  // Stack entries are (mount path, Rec) pairs.
  const todo = [];
  const enter = inst => {
    if (inst.kept !== undefined) {
      const parked = inst.kept.parked();
      for (let index = parked.length - 1; index >= 0; index--) {
        todo.push(inst.path, parked[index]);
      }
    }
    if (inst.rendered !== undefined) todo.push(inst.path, inst.rendered);
  };
  enter(root);
  while (todo.length > 0) {
    const rec = todo.pop();
    let under = todo.pop();
    const view = rec.v;
    const kids = rec.kids;
    if (kids === undefined) {
      if (view._tag === "Child" && !rec.inst.closed) enter(rec.inst);
      continue;
    }
    if (view._tag === "Outlet") {
      under = rec.inst.path + "/" + slotSegment(view.name);
    } else if (view._tag === "Child" && lazy.isLazy(view.component) && lazy.stateOf(view.component)._tag === "Loading") {
      // A kept child mounts under its holder.
      if (view.alive !== undefined) under = rec.inst.path;
      out.push({
        path: under + "/" + segment(view),
        name: childName(view.component)
      });
    }
    for (let index = kids.length - 1; index >= 0; index--) {
      todo.push(under, kids[index]);
    }
  }
  return out;
};
const onScheduler = (ctx, callers = Context.get(ctx, Scheduler.Scheduler)) => {
  let dispatcher;
  return Context.add(ctx, Scheduler.Scheduler, Context.get(ctx, Executor.CurrentExecutor).scheduler ?? {
    executionMode: callers.executionMode,
    shouldYield: fiber => inline > 0 ? fiber.currentOpCount >= fiber.cache.maxOpsBeforeYield : callers.shouldYield(fiber),
    makeDispatcher: () => dispatcher ??= callers.makeDispatcher()
  });
};
/**
 * Renders a tree on the server: on a host that keeps nothing,
 * waiting for provided Layers and the per-request cache's fetches until
 * nothing is in flight or the budget runs out, then serialising it once.
 *
 * @internal
 */
export const prerender = (component, rootProps, options) => withProps(rootProps, props => Effect.acquireUseRelease(Scope.make("sequential"), Effect.fnUntraced(function* (scope) {
  const budget = Duration.fromInputUnsafe(options.budget);
  const started = !Duration.isZero(budget);
  const ctx = Context.add(yield* Effect.context(), Scope.Scope, scope);
  const failures = [];
  const made = start(component, rootPath(component, options.key), props, serverHost.node, ctx, undefined, {
    elements: options.elements,
    mounts: new Map(),
    make: () => ({
      base: serverHost.host,
      dom: undefined
    })
  }, {
    fetches: started,
    failures,
    hooks: serverHooks,
    idle: idleOf
  });
  yield* Scope.addFinalizer(scope, made.close);
  const root = made.root;
  if (started) {
    yield* Effect.raceFirst(Effect.callback(resume => {
      made.idle.when(() => resume(Effect.void));
    }), Effect.sleep(budget));
  }
  const cache = root.freeze();
  if (cache !== undefined) options.onFinish?.(cache);
  const query = cache === undefined ? {} : cache.dehydrate();
  const instance = root.instance;
  const snap = serialize.snapshot(instance, made.deferred, cache?.shipped);
  const nodes = [];
  const state = yield* serialize.write(snap, query, ctx, options.static === true, options.sink ?? serialize.nodeSink(nodes), options.key, options.includeProps === true ? yield* serialize.encodeProps(instance, props, ctx) : undefined);
  return {
    nodes,
    state,
    model: root.model(),
    head: headOf(root),
    failures
  };
}), (scope, exit) => Scope.close(scope, exit)));
/** @internal */
export const headOf = root => {
  const elements = root.instance.component.elements;
  const head = root.head();
  return elements?.name === "html" && elements.head === undefined && head.meta === undefined ? {
    ...heads.emptyHtml,
    ...head
  } : head;
};
const unmoved = {
  request: () => {},
  still: () => {},
  waits: () => true,
  wait: () => {},
  hold: () => false,
  settle: () => {}
};
const paintCore = (component, rootProps, container, state, hostOf, path) => Effect.contextWith(caller => {
  const ctx = onScheduler(caller);
  const executor = Context.get(ctx, Executor.CurrentExecutor);
  const fellBack = [];
  const skipped = new Set();
  let broke;
  const {
    base,
    dom
  } = hostOf(ctx).make(container, false, messageLog.silent.step);
  const close = () => {
    painted.close();
    dom?.dispose();
  };
  const painted = Kernel.mount(component, rootProps, container, {
    ...base,
    setEvents: () => {},
    transitions: () => unmoved,
    inert: true,
    skipped: path => skipped.add(path)
  }, {
    path,
    context: ctx,
    init: inst => {
      let recorded;
      try {
        recorded = state(inst.path);
      } catch (error) {
        broke = {
          error
        };
        throw error;
      }
      if (recorded === undefined) {
        fellBack.push(inst.path);
        recorded = inst.component.init(inst.props);
      } else {
        if (Object.hasOwn(recorded, "props")) inst.props = recorded.props;
        inst.results = recorded.queries;
      }
      return {
        model: recorded.model,
        commands: noCommands,
        events: noCommands
      };
    },
    schedule: task => executor.schedule(task),
    report: reportTo(ctx)
  });
  if (broke !== undefined) {
    close();
    return Effect.die(broke.error);
  }
  const fallbacks = new Set();
  fallbacksIn(painted.instance, fallbacks);
  return Effect.as(Scope.addFinalizer(Context.get(ctx, Scope.Scope), Effect.sync(close)), {
    fellBack,
    fallbacks: Array.from(fallbacks),
    skipped: Array.from(skipped)
  });
});
/** @internal */
// oxlint-disable-next-line effect/no-unused-internal
export const paint = (component, rootProps, container, state) => paintCore(component, rootProps, container, state, fromRenderer);
/** @internal */
export const paintDom = (component, rootProps, container, state, makeDom, elements, path) => paintCore(component, rootProps, container, state, () => fromDom(makeDom, elements), path);
const fallbacksIn = (inst, out) => {
  if (!inst.closed && inst.rendered !== undefined) {
    fallbacksInRec(inst.rendered, out);
  }
};
const fallbacksInRec = (rec, out) => {
  if (rec.v._tag === "Child") {
    if (rec.inst.at === rec) return fallbacksIn(rec.inst, out);
    out.add(rec.inst.path);
  }
  const kids = rec.kids;
  if (kids !== undefined) {
    for (const kid of kids) fallbacksInRec(kid, out);
  }
};
//# sourceMappingURL=runtime.js.map