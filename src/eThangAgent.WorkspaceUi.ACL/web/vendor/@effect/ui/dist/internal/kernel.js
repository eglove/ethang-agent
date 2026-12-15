import { checkContent, checkDeclarer, checkFallback, checkKeys, checkPaths, checkPlaced, checkShown, dev } from "#dev";
import * as Cause from "effect/Cause";
import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
import * as AsyncResult from "effect/reactivity/AsyncResult";
import { TypeId as FeatureId } from "../Feature.js";
import * as View from "../View.js";
import { propsEqual } from "./equal.js";
import { withScheduler } from "./fork.js";
import { segmentOf, slotSegment } from "./paths.js";
/** @internal */
export class Rec {
  constructor(v, node, kids, inst) {
    this.v = v;
    this.node = node;
    this.kids = kids;
    this.inst = inst;
    this.plain = false;
  }
}
/** @internal */
export class Instance {
  model = undefined;
  rendered = undefined;
  dirty = false;
  closed = false;
  failure = undefined;
  live = 0;
  lazy = undefined;
  placed = undefined;
  closers = undefined;
  writing = 0;
  named = undefined;
  constructor(tree, component, parent, at, props, env) {
    this.tree = tree;
    this.component = component;
    this.parent = parent;
    this.at = at;
    this.under = slot;
    this.depth = parent === undefined ? 0 : parent.depth + 1;
    this.props = props;
    this.env = env;
  }
  get path() {
    if (this.named !== undefined) return this.named;
    const at = this.at;
    if (at === undefined) {
      return this.named = "/" + this.component.definition.name;
    }
    const view = at.v;
    return this.named = (view.alive === undefined && this.under || this.parent.path) + "/" + segmentOf(view.component, view.key);
  }
  /**
   * The message `handler` produces, unsent: `undefined` when it produces none, fails or the instance is closed.
   * `read` is called only for a function handler, and a failed read is the handler's failure.
   */
  message(handler, read, where = "event") {
    if (this.closed) return undefined;
    if (typeof handler !== "function") return handler;
    try {
      return handler(read());
    } catch (error) {
      fail(this, where, Cause.die(error));
      return undefined;
    }
  }
  fire(handler, payload, source, where = "event") {
    const message = this.message(handler, () => payload, where);
    if (message === undefined) return false;
    send(this, message, source);
    return true;
  }
}
let slot;
let busy = 0;
let receiving;
let shown = 0;
const born = [];
let fallen;
/** @internal */
export const rendering = {
  _tag: "Render"
};
/** @internal */
export const rendered = {
  _tag: "Rendered"
};
const emptyText = {
  _tag: "Text",
  text: ""
};
// A held child's placeholder, compared by identity.
const heldText = {
  _tag: "Text",
  text: ""
};
const fallbackOf = (owner, view, cause) => {
  const fallback = view.fallback;
  if (dev) shown++;
  if (fallback === undefined) return emptyText;
  try {
    return View.children([fallback(cause === undefined ? AsyncResult.initial(true) : AsyncResult.failure(cause))])[0] ?? emptyText;
  } catch (error) {
    owner.tree.schedule(() => fail(owner, "fallback", Cause.die(error)));
    return emptyText;
  }
};
const loadingIn = (owner, view, cause, show) => {
  if (view.alive === undefined) {
    return inFallback(owner, () => show(fallbackOf(owner, view, cause)));
  }
  const outer = slot;
  slot = undefined;
  try {
    return inFallback(owner, () => {
      const fallback = fallbackOf(owner, view, cause);
      return show(dev ? keeperOf(view).shows(owner, view, fallback) : fallback);
    });
  } finally {
    slot = outer;
  }
};
const inFallback = (owner, f) => {
  const outer = fallen;
  fallen = owner;
  try {
    return f();
  } finally {
    fallen = outer;
  }
};
const rootFallback = (inst, cause) => {
  const tree = inst.tree;
  try {
    return tree.fallback?.(cause) ?? emptyText;
  } catch (error) {
    const failure = Cause.die(error);
    tree.log?.(inst, {
      _tag: "Failed",
      props: inst.props,
      in: "fallback",
      cause: failure
    });
    tree.report(inst.path, "fallback", failure);
    return emptyText;
  }
};
/** @internal */
export const stand = (inst, cause) => {
  const parent = inst.parent;
  const outer = slot;
  const from = born.length;
  slot = inst.under;
  try {
    return parent === undefined ? create(inst, rootFallback(inst, cause)) : create(parent, fallbackOf(parent, inst.at.v, cause));
  } catch (error) {
    orphans(from);
    // A root's crash is already `RootCrashed`.
    inst.tree.report(inst.path, "fallback", Cause.die(error), parent !== undefined);
    return create(inst, emptyText);
  } finally {
    slot = outer;
  }
};
/** @internal */
export const fail = (inst, where, cause, update, from, name, issued) => {
  if (inst.closed) return;
  const tree = inst.tree;
  const log = tree.log;
  if (log !== undefined) {
    log(inst, {
      _tag: "Failed",
      props: inst.props,
      in: where,
      name,
      cause,
      update,
      issued
    });
  }
  inst.failure = cause;
  const old = inst.rendered;
  const path = inst.path;
  close(inst);
  if (from !== undefined) orphans(from);
  const at = inst.at;
  if (old !== undefined) {
    const host = tree.host;
    const first = nodeOf(old);
    const parentNode = host.parentOf(first);
    const fallback = stand(inst, cause);
    if (parentNode != null) {
      place(host, parentNode, fallback, first);
      unplace(host, parentNode, old);
      wake(tree);
    }
    if (at === undefined) inst.rendered = fallback;else {
      inst.rendered = undefined;
      at.kids = [fallback];
      if (dev) tree.schedule(() => recheck(inst.parent));
    }
  }
  const view = at?.v;
  const onFailure = view?.onFailure;
  if (onFailure !== undefined) {
    const parent = upOf(inst);
    tree.schedule(() => parent.fire(onFailure, AsyncResult.failure(cause), inst, "onFailure"));
  }
  tree.report(path, where, cause, view !== undefined && onFailure === undefined && view.fallback === undefined);
};
const upOf = inst => inst.at.v.owner ?? inst.parent;
const recheckPlaced = author => {
  try {
    checkPlaced(author);
  } catch (error) {
    fail(author, "view", Cause.die(error));
  }
};
const recheck = inst => {
  if (inst.closed || inst.rendered === undefined) return;
  try {
    checkShown(inst.path, [inst.rendered]);
  } catch (error) {
    fail(inst, "view", Cause.die(error));
  }
};
const orphans = from => {
  for (let index = from; index < born.length; index += 2) {
    release(born[index], born[index + 1]);
  }
  born.length = from;
};
// A drain starts this many Commands, and the rest after a yield, so a loop of synchronous Commands can't freeze the page.
const inlineStarts = 100;
/**
 * Runs `f` as an entry into `tree`. The Commands issued while any entry
 * into it runs start in order when the outermost one returns.
 *
 * @internal
 */
export const enter = (tree, f) => {
  tree.entered++;
  try {
    return f();
  } finally {
    leave(tree);
  }
};
/**
 * Queues a Command's start for when the outermost entry into `tree` returns,
 * or starts it now outside any.
 *
 * @internal
 */
export const later = (tree, start) => {
  tree.starts.push(start);
  if (tree.entered === 0) {
    tree.entered = 1;
    leave(tree);
  }
};
/**
 * Ends an entry into `tree`. The outermost starts the queued Commands, as
 * from a task of their own.
 *
 * @internal
 */
export const leave = tree => {
  if (tree.entered > 1 || tree.starts.length === 0) tree.entered--;else if (tree.apart === undefined) drain(tree);else tree.apart(() => drain(tree));
};
const drain = tree => {
  const starts = tree.starts;
  let index = 0;
  try {
    while (index < starts.length && index < inlineStarts) starts[index++]();
  } finally {
    starts.splice(0, index);
    if (starts.length === 0) tree.entered--;
    // The rest start after a yield. The entry stays open until then, so new starts queue behind them.
    else {
      Effect.runForkWith(withScheduler(tree.context ?? Context.empty()))(Effect.andThen(Effect.yieldNow, Effect.sync(() => leave(tree))));
    }
  }
};
/** @internal */
export const send = (inst, message, source) => {
  const tree = inst.tree;
  tree.entered++;
  try {
    receive(inst, message, source);
  } finally {
    leave(tree);
  }
};
const receive = (inst, message, source) => {
  const transitions = inst.tree.transitions;
  if (transitions?.waits(inst)) {
    return transitions.wait(() => send(inst, message, source));
  }
  renderAbove(inst);
  if (inst.closed) return;
  const slow = inst.tree.slow;
  const from = slow?.update && slow.now();
  let next;
  try {
    next = inst.component.update(inst.model, message, inst.props, inst.results, inst.look, inst.owning?.collected);
  } catch (error) {
    return fail(inst, "update", Cause.die(error), {
      message,
      source
    });
  }
  if (from !== undefined) slow.update(from, inst, message);
  if (next === undefined) return;
  const seq = inst.tree.log?.(inst, {
    _tag: "Update",
    source,
    message,
    props: inst.props,
    model: next.model,
    commands: next.commands,
    events: next.events,
    lists: next.lists,
    sends: next.sends,
    viewTransition: next.viewTransition
  });
  if (next.model !== inst.model) {
    inst.model = next.model;
    markDirty(inst);
  }
  if (next.viewTransition !== undefined) {
    transitions?.request(next.viewTransition);
  }
  if (next.commands.length > 0) issueAll(inst, next, seq, messageTag(message));
  applied(inst, next, seq);
};
const messageTag = message => {
  if (typeof message !== "object" || message === null) return undefined;
  const tag = message._tag;
  return typeof tag === "string" ? tag : undefined;
};
const issueAll = (inst, next, seq, message) => {
  const commands = next.commands;
  for (let index = 0; index < commands.length; index++) {
    if (inst.closed) return;
    commands[index]["~run"](inst, seq, index, message);
  }
};
const applied = (inst, next, seq) => {
  if (inst.closed) return;
  inst.component["~sync"]?.(inst, next, seq);
  const events = next.events;
  if (events.length === 0) return;
  const at = inst.at;
  const to = at === undefined ? inst : upOf(inst);
  for (let index = 0; index < events.length; index++) {
    if (inst.closed) return;
    const onEmit = at === undefined ? inst.tree.onEmit : at.v.onEmit;
    if (onEmit === undefined) return;
    let message;
    try {
      message = onEmit(events[index]);
    } catch (error) {
      fail(to, "onEmit", Cause.die(error));
      return;
    }
    if (at !== undefined && message !== undefined) send(to, message, inst);
  }
};
/** @internal */
export const wake = tree => {
  if (tree.scheduled) return;
  tree.scheduled = true;
  tree.schedule(() => flush(tree));
};
/** @internal */
export const markDirty = inst => {
  if (inst.dirty) return;
  inst.dirty = true;
  inst.tree.dirty.push(inst);
  wake(inst.tree);
};
const byDepth = (a, b) => a.depth - b.depth;
/** @internal */
export const renderAbove = inst => {
  const dirty = inst.tree.dirty;
  if (busy > 0 || dirty.length === 0) return;
  const above = [];
  let top = -1;
  let drawn = inst.under !== undefined;
  for (let at = inst.parent; at !== undefined; at = at.parent) {
    if (at.dirty) top = above.length;
    above.push(at);
    if (at.under !== undefined) drawn = true;
  }
  if (drawn) {
    const path = inst.path;
    above.length = 0;
    for (let index = 0; index < dirty.length; index++) {
      const at = dirty[index];
      if (at.dirty && path.startsWith(at.path + "/")) above.push(at);
    }
    above.sort(byPathLength);
    top = above.length - 1;
  }
  if (top < 0) return;
  const outer = receiving;
  receiving = inst;
  try {
    for (let index = top; index >= 0; index--) {
      const next = above[index];
      if (next.closed) return;
      if (next.dirty) renderDirty(next);
    }
  } finally {
    receiving = outer;
  }
};
const byPathLength = (a, b) => b.path.length - a.path.length;
const renderDirty = inst => {
  const log = inst.tree.log;
  inst.tree.drew = true;
  if (log !== undefined) log(inst, rendering);
  render(inst);
  if (log !== undefined) log(inst, rendered);
};
/** @internal */
export const flush = (tree, from = tree.slow?.flush && tree.slow.now()) => {
  tree.entered++;
  try {
    flushNow(tree, from);
  } finally {
    leave(tree);
  }
};
const flushNow = (tree, from) => {
  tree.scheduled = true;
  tree.flushing = true;
  for (;;) {
    if (tree.closed) return;
    if (tree.transitions?.hold()) {
      tree.flushing = false;
      if (from !== undefined) tree.slow.flush(from, true);
      return;
    }
    const batch = tree.dirty;
    if (tree.work?.(batch.length === 0)) continue;
    if (batch.length === 0) {
      // Include renders triggered by `beforeCommit` mounts in this flush.
      const committing = tree.committing;
      if (committing === undefined) break;
      tree.committing = undefined;
      for (let index = 0; index < committing.length; index++) {
        committing[index]();
      }
      continue;
    }
    tree.dirty = [];
    if (batch.length > 1) batch.sort(byDepth);
    for (let index = 0; index < batch.length; index++) {
      const inst = batch[index];
      if (inst.dirty && !inst.closed) renderDirty(inst);
    }
  }
  tree.scheduled = tree.flushing = false;
  tree.host.commit?.();
  const committed = tree.committed;
  if (committed !== undefined) {
    tree.committed = undefined;
    for (let index = 0; index < committed.length; index++) committed[index]();
  }
  if (from !== undefined) tree.slow.flush(from);
};
// A view is called through this, as it may have a `call` of its own.
const callView = Function.prototype.call;
/**
 * Calls `component`'s view with the state of `inst`. `store` is where
 * `h.lazy` keeps its nodes.
 *
 * @internal
 */
export const draw = (inst, component, store) => {
  const view = component.view ?? component["~content"];
  return callView.call(view, component, inst.model, inst.props, inst.runs?.running, inst.results, View.takesPathSource(view) ? inst : inst.path, inst.look, store);
};
const viewOf = inst => {
  const slow = inst.tree.slow;
  const from = slow?.view && slow.now();
  try {
    const tree = draw(inst, inst.component, inst);
    if (from !== undefined) slow.view(from, inst);
    if (dev && tree !== undefined) {
      const author = checkPaths(inst, tree);
      if (author !== undefined) inst.tree.schedule(() => recheckPlaced(author));
    }
    return tree;
  } catch (error) {
    fail(inst, "view", Cause.die(error));
    return undefined;
  }
};
/** @internal */
export const authorOf = inst => inst.at !== undefined && inst.at.v.view !== undefined ? inst.parent : inst;
const start = inst => {
  let first;
  const component = inst.component;
  const outer = slot;
  const from = born.length;
  const fallbacks = shown;
  const by = authorOf(inst);
  slot = by === inst ? undefined : inst.path;
  busy++;
  try {
    try {
      inst.tree.drew = true;
      first = inst.tree.init(inst);
    } catch (error) {
      fail(inst, "init", Cause.die(error));
      return undefined;
    }
    inst.model = first.model;
    const seq = inst.tree.log?.(inst, {
      _tag: "Mounted",
      props: inst.props,
      model: first.model,
      commands: first.commands,
      events: first.events,
      adopted: false
    });
    component.boot?.(inst);
    issueAll(inst, first, seq, "init");
    component["~first"]?.(inst);
    if (inst.closed) return undefined;
    inst.dirty = false;
    const tree = viewOf(inst);
    if (tree === undefined) return undefined;
    let rendered;
    by.writing++;
    try {
      rendered = create(by, tree);
      if (dev && shown !== fallbacks) checkShown(inst.path, [rendered]);
    } catch (error) {
      fail(inst, "view", Cause.die(error), undefined, from);
      return undefined;
    } finally {
      by.writing--;
    }
    if (inst.closed) {
      release(inst, rendered);
      return undefined;
    }
    inst.rendered = rendered;
    inst.kept?.done();
    applied(inst, first, seq);
    return rendered;
  } finally {
    busy--;
    born.length = from;
    slot = outer;
  }
};
const render = inst => {
  inst.dirty = false;
  const outer = slot;
  const from = born.length;
  const fallbacks = shown;
  const by = authorOf(inst);
  slot = by === inst ? undefined : inst.path;
  busy++;
  by.writing++;
  try {
    inst.component["~render"]?.(inst);
    const tree = viewOf(inst);
    if (tree === undefined) return;
    inst.rendered = patch(by, inst.rendered, tree);
    inst.kept?.done();
    if (dev && shown !== fallbacks) checkShown(inst.path, [inst.rendered]);
  } catch (error) {
    fail(inst, "view", Cause.die(error), undefined, from);
  } finally {
    busy--;
    by.writing--;
    born.length = from;
    slot = outer;
  }
};
/** @internal */
export const clear = inst => {
  inst.rendered = patch(authorOf(inst), inst.rendered, emptyText);
};
/** @internal */
export const close = inst => {
  if (inst.closed) return;
  inst.closed = true;
  inst.tree.drew = true;
  inst.lazy = undefined;
  if (inst.parent !== undefined) inst.parent.live--;
  const by = authorOf(inst);
  if (inst.rendered !== undefined && by.live > 0) release(by, inst.rendered);
  const log = inst.tree.log;
  if (log !== undefined) log(inst, {
    _tag: "Unmounted"
  });
  const closers = inst.closers;
  if (closers !== undefined) {
    for (let index = closers.length - 1; index >= 0; index--) {
      closers[index]();
    }
  }
};
const released = undefined;
/** @internal */
export const release = (owner, rec) => {
  if (owner.live === 0) return;
  const view = rec.v;
  const kids = rec.kids;
  if (view._tag === "Child") {
    if (keeperOf(view)?.release(owner, rec)) return;
    if (kids === undefined) return close(rec.inst);
    if (rec.inst === owner) {
      owner.live--;
      rec.inst = released;
    }
  } else if (view._tag === "Element") {
    if (view.mount !== undefined) {
      owner.live--;
      view.mount["~detach"](rec);
    }
  } else if (view._tag === "Outlet") {
    if (rec.inst !== owner) return;
    rec.inst = released;
    owner.live--;
    if (owner.placed.get(view.name)?.rec === rec) {
      owner.placed.delete(view.name);
    }
    owner = owner.parent;
  }
  if (kids !== undefined) {
    for (let index = kids.length - 1; index >= 0; index--) {
      release(owner, kids[index]);
    }
  }
};
/** @internal */
export const nodeOf = rec => {
  while (rec.node === undefined) {
    rec = rec.kids !== undefined ? rec.kids[0] : rec.inst.rendered;
  }
  return rec.node;
};
const lastNodeOf = rec => {
  while (rec.node === undefined) {
    rec = rec.kids !== undefined ? rec.kids[rec.kids.length - 1] : rec.inst.rendered;
  }
  return rec.node;
};
/** @internal */
export const place = (host, parent, rec, before) => {
  if (rec.node !== undefined) host.insert(parent, rec.node, before);else if (rec.kids === undefined) {
    place(host, parent, rec.inst.rendered, before);
  } else {
    for (let index = 0; index < rec.kids.length; index++) {
      place(host, parent, rec.kids[index], before);
    }
  }
};
const remove = (inst, parent, rec) => {
  const nodes = nodesOf(rec, []);
  release(inst, rec);
  for (const node of nodes) inst.tree.host.remove(parent, node);
};
/** @internal */
export const nodesOf = (rec, out) => {
  if (rec.node !== undefined) out.push(rec.node);else if (rec.kids === undefined) nodesOf(rec.inst.rendered, out);else {
    for (let index = 0; index < rec.kids.length; index++) {
      nodesOf(rec.kids[index], out);
    }
  }
  return out;
};
/** @internal */
export const unplace = (host, parent, rec) => {
  for (const node of nodesOf(rec, [])) host.remove(parent, node);
};
const keeperOf = view => view.alive === undefined ? undefined : view.component["~kept"];
/** @internal */
export const mountChild = (owner, rec, fresh) => {
  const view = rec.v;
  let component = view.component;
  if (!fresh) {
    const keeper = keeperOf(view);
    if (keeper !== undefined) return keeper.mount(owner, rec, slot);
  }
  let env = owner.env;
  if (owner === fallen) {
    while (env.ctx === undefined && env.parent !== undefined) {
      env = env.parent;
    }
  }
  const at = slot;
  let held;
  const loaded = component["~load"] === undefined ? component : component["~load"](owner, rec, at);
  if (loaded === undefined) {
    held = loadingIn(owner, view, component["~cause"](), fallback => create(owner, fallback));
  } else if (loaded !== null && FeatureId in (component = loaded)) {
    const ctx = env.ctx;
    if (ctx === undefined) {
      if (dev) checkFallback(owner.path, view);
      held = inFallback(owner, () => create(owner, fallbackOf(owner, view, env.cause)));
      if (env.cause === undefined) {
        env.waiting.push(() => settle(owner, rec, at));
      }
    } else {
      const found = Context.getOrUndefined(ctx, component);
      if (found === undefined) {
        throw new Error(owner.path + ": nothing provides " + component.key);
      }
      component = found.component;
      env = {
        ctx: Context.merge(ctx, found.context),
        cause: undefined,
        waiting: []
      };
    }
  } else if (loaded === null || owner.tree.host.hold?.(owner, rec, at, component)) {
    held = create(owner, heldText);
  }
  const child = rec.inst = held === undefined ? new Instance(owner.tree, component, owner, rec, view.props, env) : owner;
  owner.live++;
  born.push(owner, rec);
  if (held !== undefined) rec.kids = [held];else if (start(child) === undefined) rec.kids = [stand(child, child.failure)];else if (owner.closed) close(child);
};
/** @internal */
export const settle = (owner, rec, at) => {
  if (rec.inst !== owner || owner.closed) return;
  const host = owner.tree.host;
  const old = rec.kids[0];
  const outer = slot;
  slot = at;
  try {
    if (owner.env.ctx === undefined && FeatureId in rec.v.component) {
      rec.kids[0] = inFallback(owner, () => patch(owner, old, fallbackOf(owner, rec.v, owner.env.cause)));
      return;
    }
    const first = nodeOf(old);
    const parentNode = host.parentOf(first);
    rec.kids = undefined;
    owner.live--;
    try {
      mountChild(owner, rec);
    } catch (error) {
      rec.kids = [old];
      owner.live++;
      throw error;
    }
    place(host, parentNode, rec, first);
    unplace(host, parentNode, old);
    release(owner, old);
  } catch (error) {
    fail(owner, "view", Cause.die(error));
  } finally {
    slot = outer;
  }
};
const noContent = [emptyText];
const contentOf = (view, content) => {
  if (content === undefined) return noContent;
  let views = View.children([content]);
  if (views.length === 0) return noContent;
  const noText = view.noText;
  if (noText !== undefined) {
    views = views.map(node => {
      if (node._tag === "Text") throw new Error(slot + ": " + noText);
      return node._tag === "Outlet" && node.noText !== noText ? {
        _tag: "Outlet",
        name: node.name,
        noText
      } : node;
    });
  }
  if (dev) checkContent(slot, views);
  return views;
};
/** @internal */
export const failLater = (inst, error) => inst.tree.schedule(() => fail(inst, "view", Cause.die(error)));
const slotOf = (receiver, name) => receiver.at === undefined ? undefined : receiver.at.v.slots?.[name];
const refresh = (receiver, placed) => {
  const rec = placed.rec;
  const view = rec.v;
  const content = slotOf(receiver, view.name);
  if (content === placed.content) return;
  placed.content = content;
  const declarer = receiver.parent;
  const host = receiver.tree.host;
  const olds = rec.kids;
  const after = host.nextOf(lastNodeOf(olds[olds.length - 1]));
  const outer = slot;
  const fallbacks = shown;
  slot = receiver.path + "/" + slotSegment(view.name);
  try {
    let views = noContent;
    try {
      views = contentOf(view, content);
    } catch (error) {
      failLater(declarer, error);
    }
    const kids = rec.kids = patchList(declarer, host.parentOf(nodeOf(olds[0])), olds, views, after);
    if (dev && shown !== fallbacks) {
      try {
        checkShown(slot, kids, true);
      } catch (error) {
        failLater(declarer, error);
      }
    }
  } finally {
    slot = outer;
  }
};
const setAttrs = (host, node, attrs) => {
  if (host.normalizeAttrs !== undefined) {
    attrs = host.normalizeAttrs(node, attrs);
  }
  for (const name in attrs) host.setAttr(node, name, attrs[name]);
};
const setProps = (host, node, props) => {
  for (const name in props) host.setProp(node, name, props[name]);
};
/** @internal */
export const create = (inst, view) => {
  const host = inst.tree.host;
  switch (view._tag) {
    case "Text":
      return new Rec(view, host.createText(view.text), undefined, inst);
    case "Element":
      {
        if (view.owned?.length) view = owned(inst, view, view.owned);
        const node = host.createElement(view.tag, view.props);
        if (view.attrs !== View.noFields) setAttrs(host, node, view.attrs);
        const views = view.children;
        let kids;
        if (dev && views.length > 1) checkKeys(inst.path, views);
        if (views.length > 0) {
          kids = new Array(views.length);
          for (let index = 0; index < views.length; index++) {
            place(host, node, kids[index] = create(inst, views[index]), null);
          }
        }
        if (view.props !== View.noFields) setProps(host, node, view.props);
        host.made?.(node, inst);
        const rec = new Rec(view, node, kids, inst);
        if (view.handlers !== View.noFields || view.eventOptions !== View.noFields) host.setEvents(node, rec, true);
        if (view.mount !== undefined) {
          inst.live++;
          view.mount["~attach"](rec);
        }
        return rec;
      }
    case "Child":
      {
        const rec = new Rec(view, undefined, undefined, inst);
        mountChild(inst, rec);
        return rec;
      }
    case "Outlet":
      return createOutlet(inst, view);
  }
};
const createOutlet = (inst, view) => {
  if (dev) checkDeclarer(inst, view);
  const declarer = inst.parent;
  const content = slotOf(inst, view.name);
  const rec = new Rec(view, undefined, undefined, inst);
  inst.live++;
  (inst.placed ??= new Map()).set(view.name, {
    rec,
    content
  });
  const outer = slot;
  const from = born.length;
  const fallbacks = shown;
  slot = inst.path + "/" + slotSegment(view.name);
  try {
    const views = contentOf(view, content);
    const kids = rec.kids = new Array(views.length);
    for (let index = 0; index < views.length; index++) {
      kids[index] = create(declarer, views[index]);
    }
    if (dev && shown !== fallbacks) checkShown(slot, kids, true);
  } catch (error) {
    orphans(from);
    rec.kids = [create(declarer, emptyText)];
    failLater(declarer, error);
  } finally {
    slot = outer;
  }
  return rec;
};
/** @internal */
export const pairs = (old, view) => {
  if (old === view) return true;
  switch (old._tag) {
    case "Element":
      return view._tag === "Element" && old.tag === view.tag && old.elementKey === view.elementKey;
    case "Text":
      return view._tag === "Text";
    case "Child":
      return view._tag === "Child" && old.component === view.component && old.key === view.key;
    case "Outlet":
      return view._tag === "Outlet" && old.name === view.name;
  }
};
const patch = (inst, old, view) => {
  const prev = old.v;
  if (prev === view) {
    if (inst.tree.host.controlled !== undefined && view._tag === "Element") {
      restore(inst.tree.host, old);
    }
    return old;
  }
  if (!pairs(prev, view)) return replace(inst, old, view);
  switch (view._tag) {
    case "Text":
      if (prev.text !== view.text) {
        inst.tree.host.setText(old.node, view.text);
      }
      old.v = view;
      return old;
    case "Element":
      patchElement(inst, old, prev, view);
      return old;
    case "Child":
      return (keeperOf(view) ?? keeperOf(prev))?.patch(inst, old, view, slot) ?? patchChild(inst, old, view);
    case "Outlet":
      {
        const placed = inst.placed.get(view.name);
        if (placed?.rec !== old) return old;
        if (prev.noText !== view.noText) {
          placed.content = refreshed;
        }
        old.v = view;
        refresh(inst, placed);
        return old;
      }
  }
};
const applyProps = (inst, props) => {
  if (inst.closed || propsEqual(inst.props, props)) return false;
  inst.props = props;
  inst.tree.log?.(inst, {
    _tag: "PropsChanged",
    props
  });
  inst.component["~sync"]?.(inst);
  return !inst.closed;
};
/** @internal */
export const patchChild = (inst, old, view) => {
  const child = old.inst;
  const shown = old.kids;
  if (shown === undefined && inst.tree.holds?.(child, inst, view) === true) {
    return old;
  }
  old.v = view;
  if (shown !== undefined) {
    // The host settles a held child with the latest view.
    if (shown[0].v === heldText) return old;
    shown[0] = child === inst ? view.component["~load"] === undefined ? inFallback(inst, () => patch(inst, shown[0], fallbackOf(inst, view, inst.env.cause))) : loadingIn(inst, view, view.component["~cause"]() ?? inst.env.cause, fallback => patch(inst, shown[0], fallback)) : patch(inst, shown[0], fallbackOf(inst, view, child.failure));
    return old;
  }
  const changed = applyProps(child, view.props);
  if (child.closed) return old;
  if (changed || view.view !== undefined) {
    if (child === receiving) markDirty(child);else render(child);
  }
  const placed = child.placed;
  if (placed !== undefined && !child.closed) {
    for (const entry of placed.values()) {
      refresh(child, entry);
    }
  }
  return old;
};
/** @internal */
export const replace = (inst, old, view) => {
  const host = inst.tree.host;
  const at = nodeOf(old);
  const parent = host.parentOf(at);
  const next = create(inst, view);
  place(host, parent, next, at);
  remove(inst, parent, old);
  return next;
};
const refreshed = {};
// Only element descendants are scanned. Patching a changed element also patches
// its element ancestors, clearing `plain` so the next restore scans them again.
const restore = (host, rec) => {
  if (rec.plain) return false;
  const view = rec.v;
  let found = false;
  const kids = rec.kids;
  if (kids !== undefined) {
    for (let index = 0; index < kids.length; index++) {
      const kid = kids[index];
      if (kid.v._tag === "Element" && restore(host, kid)) found = true;
    }
  }
  const props = view.props;
  for (const name in props) {
    if (host.controlled.has(name)) {
      host.setProp(rec.node, name, props[name]);
      found = true;
    }
  }
  rec.plain = !found;
  return found;
};
const sameAttrs = (before, attrs) => {
  let count = 0;
  for (const name in before) {
    if (before[name] !== attrs[name]) return false;
    count++;
  }
  for (const _ in attrs) count--;
  return count === 0;
};
const patchAttrs = (host, node, before, attrs) => {
  if (sameAttrs(before, attrs)) return;
  if (host.normalizeAttrs !== undefined) {
    before = host.normalizeAttrs(node, before);
    attrs = host.normalizeAttrs(node, attrs);
  }
  for (const name in before) {
    if (typeof attrs[name] !== "string") {
      host.setAttr(node, name, undefined, before[name]);
    }
  }
  for (const name in attrs) {
    const value = attrs[name];
    const previous = before[name];
    if (previous !== value) host.setAttr(node, name, value, previous);
  }
};
const patchProps = (host, node, was, props) => {
  const controlled = host.controlled;
  for (const name in was) {
    if (!(name in props)) host.setProp(node, name, undefined);
  }
  for (const name in props) {
    if (was[name] !== props[name] || controlled?.has(name) === true) {
      host.setProp(node, name, props[name]);
    }
  }
};
const patchElement = (inst, rec, prev, view) => {
  const host = inst.tree.host;
  const node = rec.node;
  const layers = view.owned?.length ? view.owned : prev.owned;
  if (layers?.length) view = owned(inst, view, layers);
  rec.v = view;
  rec.plain = false;
  if (prev.attrs !== view.attrs) patchAttrs(host, node, prev.attrs, view.attrs);
  if (view.handlers !== prev.handlers || view.eventOptions !== prev.eventOptions) {
    host.setEvents(node, rec, prev.handlers === View.noFields && prev.eventOptions === View.noFields);
  }
  const views = view.children;
  const olds = rec.kids;
  if (dev && views.length > 1) checkKeys(inst.path, views);
  if (olds === undefined) {
    if (views.length > 0) {
      const kids = new Array(views.length);
      for (let index = 0; index < views.length; index++) {
        place(host, node, kids[index] = create(inst, views[index]), null);
      }
      rec.kids = kids;
    }
  } else if (views.length === 0) {
    for (let index = 0; index < olds.length; index++) {
      release(inst, olds[index]);
    }
    if (host.clear !== undefined) host.clear(node);else {
      for (let index = 0; index < olds.length; index++) {
        unplace(host, node, olds[index]);
      }
    }
    rec.kids = undefined;
  } else if (views.length === 1 && olds.length === 1) {
    const old = olds[0];
    const next = views[0];
    if (next._tag === "Text" && old.v._tag === "Text") {
      if (old.v.text !== next.text) host.setText(old.node, next.text);
      old.v = next;
    } else if (next._tag === "Element" && old.v !== next && pairs(old.v, next)) {
      patchElement(inst, old, old.v, next);
    } else olds[0] = patch(inst, old, next);
  } else rec.kids = patchList(inst, node, olds, views, null, true);
  // After the children, so a select's value wins over its options'.
  if (prev.props !== view.props || host.controlled !== undefined && view.props !== View.noFields) {
    patchProps(host, node, prev.props, view.props);
  }
  const mount = view.mount;
  const was = prev.mount;
  if (mount !== was) {
    if (mount === undefined) {
      inst.live--;
      was["~detach"](rec);
    } else {
      if (was === undefined) inst.live++;
      mount["~attach"](rec);
    }
  }
};
const owned = (inst, view, layers) => layers[0].owner.component["~owned"](inst, view);
const keyOf = view => view._tag === "Element" ? view.elementKey : view._tag === "Child" ? view.key === "" ? view.component : view.key : undefined;
const patchList = (inst, parent, olds, views, after, whole) => {
  const host = inst.tree.host;
  let start = 0;
  let oldEnd = olds.length - 1;
  let end = views.length - 1;
  let out = oldEnd === end ? olds : new Array(views.length);
  while (start <= oldEnd && start <= end && pairs(olds[start].v, views[start])) {
    out[start] = patch(inst, olds[start], views[start]);
    start++;
  }
  if (out === olds) {
    if (start > end) return out;
    out = new Array(views.length);
    for (let index = 0; index < start; index++) out[index] = olds[index];
  }
  while (start <= oldEnd && start <= end && pairs(olds[oldEnd].v, views[end])) {
    oldEnd--;
    end--;
  }
  const count = end - start + 1;
  const sources = count > 0 && start <= oldEnd ? new Int32Array(count) : undefined;
  let byKey;
  let same;
  for (let index = sources === undefined ? -1 : end; index >= start; index--) {
    const key = keyOf(views[index]);
    if (key === undefined) continue;
    const next = (byKey ??= new Map()).get(key);
    if (next !== undefined) {
      ;
      (same ??= new Int32Array(count))[index - start] = next + 1;
    }
    byKey.set(key, index);
  }
  let moved = false;
  let last = 0;
  let gone;
  for (let index = start; index <= oldEnd; index++) {
    const old = olds[index];
    const key = keyOf(old.v);
    let to = key !== undefined ? byKey?.get(key) : index <= end ? index : undefined;
    while (to !== undefined && (sources[to - start] !== 0 || !pairs(old.v, views[to]))) {
      const next = key === undefined || same === undefined ? 0 : same[to - start];
      to = next === 0 ? undefined : next - 1;
    }
    if (to !== undefined) {
      sources[to - start] = index + 1;
      if (to < last) moved = true;else last = to;
    } else (gone ??= []).push(old);
  }
  for (let index = start; index <= end; index++) {
    const source = sources === undefined ? 0 : sources[index - start];
    out[index] = source === 0 ? create(inst, views[index]) : patch(inst, olds[source - 1], views[index]);
  }
  if (gone !== undefined) {
    if (whole && gone.length === olds.length && host.clear !== undefined) {
      for (let index = 0; index < olds.length; index++) {
        release(inst, olds[index]);
      }
      host.clear(parent);
    } else for (const old of gone) remove(inst, parent, old);
  }
  for (let index = end + 1; index < views.length; index++) {
    out[index] = patch(inst, olds[index + olds.length - views.length], views[index]);
  }
  if (!moved) {
    for (let index = start, from = start; index <= end + 1; index++) {
      if (index > end || sources !== undefined && sources[index - start] !== 0) {
        const ref = index < views.length ? nodeOf(out[index]) : after;
        while (from < index) place(host, parent, out[from++], ref);
        from = index + 1;
      }
    }
    return out;
  }
  const stay = increasing(sources);
  let at = stay.length - 1;
  let ref = end + 1 < views.length ? nodeOf(out[end + 1]) : after;
  for (let offset = count - 1; offset >= 0; offset--) {
    const index = start + offset;
    if (sources[offset] !== 0 && at >= 0 && stay[at] === offset) at--;else place(host, parent, out[index], ref);
    ref = nodeOf(out[index]);
  }
  return out;
};
const increasing = sources => {
  const before = new Int32Array(sources.length);
  const run = [];
  for (let index = 0; index < sources.length; index++) {
    const value = sources[index];
    if (value === 0) continue;
    let low = 0;
    let high = run.length;
    while (low < high) {
      const mid = low + high >> 1;
      if (sources[run[mid]] < value) low = mid + 1;else high = mid;
    }
    before[index] = low > 0 ? run[low - 1] : -1;
    run[low] = index;
  }
  for (let index = run.length - 1, at = run[index]; index >= 0; index--) {
    run[index] = at;
    at = before[at];
  }
  return run;
};
const initOf = inst => inst.component.init(inst.props);
/** @internal */
export const mount = (component, props, container, host, options) => {
  // The first mount is timed as one flush, from its first `init`.
  const from = options.slow?.flush && options.slow.now();
  const tree = {
    ...options,
    host,
    init: options.init ?? initOf,
    // Wrapped: called as the tree's method, the browser's `queueMicrotask` throws "Illegal invocation".
    schedule: options.schedule ?? (task => queueMicrotask(task)),
    dirty: [],
    scheduled: true,
    flushing: true,
    closed: false,
    entered: 1,
    starts: []
  };
  tree.transitions = host.transitions?.(tree);
  const ctx = options.context ?? Context.empty();
  const env = {
    ctx,
    cause: undefined,
    waiting: []
  };
  const instance = new Instance(tree, component, undefined, undefined, props, env);
  instance.named = options.path;
  if (start(instance) === undefined) {
    instance.rendered = stand(instance, instance.failure);
  }
  place(host, container, instance.rendered, null);
  flush(tree, from);
  if (options.unwired !== true) leave(tree);
  return {
    instance,
    send: (message, source) => send(instance, message, source),
    setProps: props => {
      if (applyProps(instance, props)) markDirty(instance);
    },
    close: () => {
      if (tree.closed) return;
      tree.closed = true;
      close(instance);
      unplace(host, container, instance.rendered);
      host.commit?.();
    }
  };
};
//# sourceMappingURL=kernel.js.map