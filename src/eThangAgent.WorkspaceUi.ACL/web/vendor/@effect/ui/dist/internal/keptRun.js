import * as View from "../View.js";
import * as Kernel from "./kernel.js";
import * as lazy from "./lazy.js";
import { checkFallbackPaths, heldPaths, segment } from "./paths.js";
const atOf = entry => entry.loading ?? entry.inst.at;
const underOf = entry => entry.loading === undefined ? entry.inst.under : entry.under;
const off = /*#__PURE__*/new WeakSet();
const blankView = /*#__PURE__*/View.text("");
const aliveOf = view => view.alive === true ? undefined : view.alive;
/** @internal */
export class Table {
  author;
  kids = /*#__PURE__*/new Map();
  round = 0;
  constructor(author) {
    this.author = author;
    (author.closers ??= []).push(() => {
      for (const entry of this.kids.values()) drop(author, entry);
    });
  }
  // Exclude loading entries: they hold the author, not the lazy child.
  children() {
    const out = [];
    for (const entry of this.kids.values()) {
      if (entry.loading === undefined) out.push(entry);
    }
    return out;
  }
  parked() {
    const out = [];
    for (const entry of this.kids.values()) {
      if (entry.loading !== undefined && entry.rec === undefined) {
        out.push(entry.loading);
      }
    }
    return out;
  }
  drawn(child) {
    if (off.has(child)) return false;
    const entry = this.kids.get(segment(child.at.v));
    return entry?.inst !== child || entry.rec !== undefined;
  }
  done() {
    const author = this.author;
    const plain = new Set();
    if (author.rendered !== undefined) plainOf(author.rendered, plain);
    for (const [named, entry] of this.kids) {
      if (entry.round === this.round) {
        if (plain.has(named)) failTwice(author, named);
      } else if (entry.alive !== undefined) {
        const under = underOf(entry);
        if (under === undefined || author.tree.held?.(under) !== true) {
          this.ask(entry.alive, atOf(entry).v, entry);
        }
      }
    }
    this.round++;
  }
  ask(alive, view, entry) {
    const author = this.author;
    let read = false;
    try {
      const result = alive({
        key: view.key,
        get model() {
          read = true;
          return author.model;
        },
        get props() {
          read = true;
          return author.props;
        },
        get queries() {
          read = true;
          return author.results;
        }
      });
      if (!read) {
        throw new Error(author.path + ": an h.keepAlive predicate reads the Model from its argument: ({ model, key }) => key in model.items");
      }
      if (result === true) return true;
    } catch (error) {
      Kernel.failLater(author, error);
    }
    author.tree.ended?.(author, author.path + "/" + segment(view));
    if (entry !== undefined) end(this, segment(view), entry);
    return false;
  }
}
const end = (table, named, entry) => {
  table.kids.delete(named);
  if (entry.rec !== undefined) vacate(table.author, entry.rec, true);
  entry.rec = undefined;
  drop(table.author, entry);
};
const unplaceParked = (host, rec) => {
  const first = Kernel.nodeOf(rec);
  const parent = host.parentOf(first);
  if (parent != null) Kernel.unplace(host, parent, rec);
};
const clearKids = (author, rec, unplace) => {
  const kids = rec.kids;
  if (kids === undefined) return;
  rec.kids = undefined;
  for (let index = kids.length - 1; index >= 0; index--) {
    const kid = kids[index];
    Kernel.release(author, kid);
    if (unplace) unplaceParked(author.tree.host, kid);
  }
};
const drop = (author, entry) => {
  const at = entry.loading;
  if (at === undefined) {
    const parked = entry.rec === undefined && off.has(entry.inst);
    const rendered = entry.inst.rendered;
    if (parked) off.delete(entry.inst);
    Kernel.close(entry.inst);
    if (parked && rendered !== undefined) {
      unplaceParked(author.tree.host, rendered);
    }
    const last = entry.inst.at;
    if (entry.rec === undefined && last !== undefined && last.inst === entry.inst) {
      clearKids(author, last, parked);
    }
    return;
  }
  lazy.unwatch(at);
  if (entry.rec === undefined) {
    const parked = entry.parked;
    const fallback = at.kids?.[0];
    entry.parked = false;
    Kernel.release(author, at);
    if (parked && fallback !== undefined) {
      unplaceParked(author.tree.host, fallback);
    }
  }
};
const plainOf = (rec, out) => {
  const view = rec.v;
  if (view._tag === "Child") {
    if (view.alive === undefined) out.add(segment(view));
  } else if (view._tag === "Element" && rec.kids !== undefined) {
    for (let index = 0; index < rec.kids.length; index++) {
      plainOf(rec.kids[index], out);
    }
  }
};
const failTwice = (author, named) => Kernel.failLater(author, new Error(author.path + " writes " + named + " twice in one render"));
const vacate = (author, rec, drop) => {
  const host = author.tree.host;
  const first = Kernel.nodeOf(rec);
  const parent = host.parentOf(first);
  const blank = Kernel.create(author, blankView);
  const kids = rec.kids;
  if (parent != null) {
    host.insert(parent, blank.node, first);
    if (drop || kids !== undefined) Kernel.unplace(host, parent, rec);
  }
  if (kids !== undefined) {
    for (let index = kids.length - 1; index >= 0; index--) {
      Kernel.release(author, kids[index]);
    }
  }
  rec.kids = [blank];
  rec.inst = author;
};
const toggle = (rec, on) => {
  const view = rec.v;
  if (view._tag === "Child") {
    if (on) off.delete(rec.inst);else off.add(rec.inst);
  }
  if (view._tag === "Element" && view.mount !== undefined) {
    const mount = view.mount;
    if (on) mount["~attach"](rec);else mount["~detach"](rec);
  }
  const kids = rec.kids;
  if (kids !== undefined) {
    for (let index = 0; index < kids.length; index++) toggle(kids[index], on);
  } else if (view._tag === "Child" && rec.inst.rendered !== undefined) {
    toggle(rec.inst.rendered, on);
  }
};
const keeping = /*#__PURE__*/new WeakMap();
const parkLoading = (tree, entry) => {
  const author = entry.inst;
  const at = entry.loading;
  const named = segment(at.v);
  if (entry.rec !== undefined || entry.parked || author.closed || author.kept.kids.get(named) !== entry) return;
  const make = tree.host.createContainer;
  if (make === undefined) {
    return Kernel.failLater(author, new Error(author.path + "/" + named + " is kept, and this host has no createContainer"));
  }
  const fallback = at.kids[0];
  Kernel.place(tree.host, make(), fallback, null);
  entry.parked = true;
  toggle(fallback, false);
};
const park = (tree, entries) => {
  for (const entry of entries.splice(0)) {
    if (entry.loading !== undefined) {
      parkLoading(tree, entry);
      continue;
    }
    const child = entry.inst;
    if (entry.rec !== undefined || child.closed || off.has(child)) continue;
    const make = tree.host.createContainer;
    if (make === undefined) {
      Kernel.failLater(child.parent, new Error(child.path + " is kept, and this host has no createContainer"));
      continue;
    }
    Kernel.place(tree.host, make(), child.rendered, null);
    off.add(child);
    toggle(child.rendered, false);
    tree.drawn?.(child, false);
    tree.log?.(child, {
      _tag: "Kept"
    });
  }
};
const keep = (tree, entry) => {
  let entries = keeping.get(tree);
  if (entries === undefined) {
    const list = entries = [];
    keeping.set(tree, list);
    const work = tree.work;
    tree.work = idle => {
      park(tree, list);
      return work?.(idle) === true;
    };
  }
  entries.push(entry);
  Kernel.wake(tree);
};
const held = (author, rec) => rec.inst === author && rec.kids[0].v !== blankView;
const blank = (author, rec) => {
  rec.kids = [Kernel.create(author, blankView)];
};
const draw = (author, entry, rec, at, view) => {
  const from = entry.loading;
  const fallback = from.kids[0];
  lazy.unwatch(from);
  if (entry.rec === undefined) from.kids = undefined;else {
    const host = author.tree.host;
    const first = Kernel.nodeOf(fallback);
    const parent = host.parentOf(first);
    const left = Kernel.create(author, blankView);
    if (parent != null) {
      host.insert(parent, left.node, first);
      Kernel.unplace(host, parent, fallback);
    }
    from.kids = [left];
  }
  rec.inst = author;
  rec.kids = [fallback];
  entry.loading = entry.rec = rec;
  entry.under = at;
  if (entry.parked) {
    entry.parked = false;
    toggle(fallback, true);
  }
  if (lazy.stateOf(view.component)._tag !== "Failed") {
    ;
    view.component["~load"](author, rec, at);
  }
  Kernel.patchChild(author, rec, view);
};
const holders = (author, rec, out) => {
  const view = rec.v;
  const kids = rec.kids;
  if (view._tag === "Element") {
    if (kids !== undefined) {
      for (let index = 0; index < kids.length; index++) {
        holders(author, kids[index], out);
      }
    }
  } else if (view._tag === "Child" && view.alive === undefined) {
    if (kids === undefined) out.push(view);else {
      if (rec.inst === author) out.push(view);
      holders(author, kids[0], out);
    }
  }
};
const heldBy = (author, named) => {
  const out = [];
  if (author.rendered !== undefined) holders(author, author.rendered, out);
  const table = author.kept;
  if (table !== undefined) {
    for (const [key, entry] of table.kids) {
      if (key === named) continue;
      out.push(atOf(entry).v);
      if (entry.loading !== undefined) {
        holders(author, entry.loading.kids[0], out);
      }
    }
  }
  return out;
};
/** @internal */
export const keeper = {
  mount(author, rec, at) {
    const view = rec.v;
    const tree = author.tree;
    const table = author.kept ??= new Table(author);
    const named = segment(view);
    let entry = table.kids.get(named);
    if (entry !== undefined && entry.loading === rec) {
      table.kids.delete(named);
      entry = undefined;
    }
    const alive = aliveOf(view);
    const round = author.writing > 0 ? table.round : -1;
    if (entry !== undefined && (round === entry.round && round >= 0 && entry.rec !== undefined || atOf(entry).v.component !== view.component)) {
      failTwice(author, named);
      return blank(author, rec);
    }
    if (round < 0 && at !== undefined && (entry === undefined || atOf(entry).v !== view)) {
      for (const other of table.kids.values()) {
        if (other.loading === undefined && off.has(other.inst) && at.startsWith(other.inst.path + "/")) {
          return blank(author, rec);
        }
      }
    }
    if (alive !== undefined && !table.ask(alive, view, entry)) {
      return blank(author, rec);
    }
    if (entry?.loading !== undefined && lazy.componentOf(view.component) !== undefined) {
      end(table, named, entry);
      entry = undefined;
    }
    if (entry === undefined) {
      Kernel.mountChild(author, rec, true);
      if (rec.inst !== author) {
        table.kids.set(named, {
          inst: rec.inst,
          rec,
          loading: undefined,
          under: undefined,
          parked: false,
          alive,
          round
        });
      } else if (lazy.componentOf(view.component) === undefined) {
        table.kids.set(named, {
          inst: author,
          rec,
          loading: rec,
          under: at,
          parked: false,
          alive,
          round
        });
      }
      return;
    }
    entry.alive = alive;
    entry.round = round;
    if (entry.loading !== undefined) return draw(author, entry, rec, at, view);
    const child = entry.inst;
    const last = child.at;
    if (entry.rec !== undefined) vacate(author, entry.rec, false);else clearKids(author, last, off.has(child));
    rec.inst = child;
    child.at = rec;
    child.under = at;
    entry.rec = rec;
    if (child.closed) {
      off.delete(child);
      rec.kids = [Kernel.stand(child, child.failure)];
      return;
    }
    if (off.has(child)) {
      off.delete(child);
      toggle(child.rendered, true);
      tree.log?.(child, {
        _tag: "Drawn"
      });
    }
    tree.drawn?.(child, true);
    Kernel.patchChild(author, rec, view);
  },
  patch(inst, old, view, at) {
    const named = segment(view);
    let table = inst.kept;
    let entry = table?.kids.get(named);
    if (view.alive === undefined) {
      if (entry === undefined || entry.rec !== old) {
        return Kernel.replace(inst, old, view);
      }
      table.kids.delete(named);
      return underOf(entry) === undefined ? undefined : Kernel.replace(inst, old, view);
    }
    const loading = old.inst === inst && old.kids !== undefined;
    if (old.v.alive === undefined && entry === undefined && !old.inst.closed && (loading ? at === undefined : old.kids === undefined && old.inst.parent === inst && old.inst.under === undefined)) {
      table = inst.kept ??= new Table(inst);
      table.kids.set(named, entry = {
        inst: old.inst,
        rec: old,
        loading: loading ? old : undefined,
        under: undefined,
        parked: false,
        alive: undefined,
        round: -1
      });
    }
    if (entry === undefined || entry.rec !== old) {
      if (held(inst, old)) return undefined;
      return Kernel.replace(inst, old, view);
    }
    const alive = aliveOf(view);
    if (alive !== undefined && !table.ask(alive, view, entry)) {
      old.v = view;
      return old;
    }
    entry.alive = alive;
    entry.round = inst.writing > 0 ? table.round : -1;
    return undefined;
  },
  release(owner, rec) {
    const entry = owner.kept?.kids.get(segment(rec.v));
    if (rec.inst === owner) {
      if (entry === undefined || entry.loading !== rec || entry.rec !== rec || owner.closed) return !held(owner, rec);
      entry.rec = undefined;
      lazy.unwatch(rec);
      keep(owner.tree, entry);
      return true;
    }
    if (entry === undefined || entry.rec !== rec || owner.closed) return false;
    entry.rec = undefined;
    if (!entry.inst.closed) keep(owner.tree, entry);else {
      const kids = rec.kids;
      for (let index = kids.length - 1; index >= 0; index--) {
        Kernel.release(owner, kids[index]);
      }
      rec.kids = undefined;
    }
    return true;
  },
  shows(author, view, fallback) {
    try {
      checkFallbackPaths(heldPaths(author, heldBy(author, segment(view))), view, fallback);
      return fallback;
    } catch (error) {
      Kernel.failLater(author, error);
      return blankView;
    }
  }
};
//# sourceMappingURL=keptRun.js.map