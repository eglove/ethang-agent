import * as Cause from "effect/Cause";
import * as View from "../View.js";
import { sharedEqual } from "./equal.js";
import * as Kernel from "./kernel.js";
import { keyOf, noReports, ownerValue, readsOf } from "./shared.js";
const max = 100;
const sharedOf = tree => {
  let shared = tree.shared;
  if (shared === undefined) {
    const made = shared = {
      owners: new Set(),
      readers: new Set(),
      hidden: new WeakSet(),
      rounds: [],
      due: new Set(),
      passes: new Map(),
      sends: new Map()
    };
    tree.shared = made;
    const work = tree.work;
    tree.work = idle => work?.(idle) === true || run(made, idle);
    const told = tree.drawn;
    tree.drawn = (kept, drawn) => {
      told?.(kept, drawn);
      for (const reader of made.readers) {
        if (reader.failure !== undefined || !within(reader, kept)) continue;
        if (drawn) made.hidden.delete(reader);else made.hidden.add(reader);
        if (!drawn || bindAll(reader)) report(reader);
      }
    };
  }
  return shared;
};
const run = (shared, idle) => {
  if (shared.rounds.length > 0) {
    for (const owner of shared.rounds.splice(0)) round(owner);
    return true;
  }
  if (!idle) return false;
  if (shared.due.size > 0) {
    for (const owner of Array.from(shared.due)) {
      shared.due.delete(owner);
      collect(owner);
    }
    return true;
  }
  shared.passes.clear();
  shared.sends.clear();
  return false;
};
const fail = (inst, where, error, name) => Kernel.fail(inst, where, Cause.die(error), undefined, undefined, name);
const definitionOf = inst => inst.component.definition;
const within = (inst, top) => {
  for (let at = inst; at !== undefined; at = at.parent) {
    if (at === top) return true;
  }
  return false;
};
const above = (inst, test) => {
  let found;
  const paths = [inst.path];
  for (let at = inst.parent; at !== undefined; at = at.parent) {
    if (at.under !== undefined) paths.push(at.under + "/");
  }
  if (inst.under !== undefined) paths.push(inst.under + "/");
  for (const owner of sharedOf(inst.tree).owners) {
    const prefix = owner.path + "/";
    if (!owner.closed && paths.some(path => path.startsWith(prefix)) && test(owner) && (found === undefined || owner.path.length > found.path.length)) found = owner;
  }
  return found;
};
const nearest = (inst, key) => above(inst, owner => keyOf(definitionOf(owner)) === key);
const absent = (inst, key) => {
  const other = above(inst, owner => definitionOf(owner).name === key.name);
  return other === undefined ? "and no " + key.name + " is above it" : "but a different component with the same name is above it at " + other.path;
};
const bindAll = inst => {
  const reading = inst.reading;
  for (const read of readsOf(definitionOf(inst))) {
    const owned = read.key;
    const was = reading.owners.get(owned);
    const owner = owned["~owner"]?.(inst) ?? nearest(inst, owned);
    if (owner === was && (owner !== undefined || read.optional)) continue;
    Kernel.markDirty(inst);
    if (was !== undefined) {
      reading.owners.delete(owned);
      reading.seen.delete(was);
      was.owning.readers.delete(inst);
      if (read.report !== undefined) due(was);
    }
    if (owner === undefined) {
      if (read.optional) continue;
      fail(inst, "shared", new Error(inst.path + " reads the shared state of " + owned.name + ", " + absent(inst, owned)));
      return false;
    }
    const owning = owner.owning;
    reading.owners.set(owned, owner);
    owning.readers.add(inst);
    if (read.onChange !== undefined) reading.seen.set(owner, owning.value);
  }
  return true;
};
/**
 * Binds a reader to its owners again, once the services it found one through have settled or been replaced.
 *
 * @internal
 */
export const rebind = inst => {
  if (!inst.closed && bindAll(inst)) report(inst);
};
/** @internal */
export const first = inst => {
  const definition = definitionOf(inst);
  const reads = readsOf(definition);
  if (reads.length > 0) {
    const reading = {
      owners: new Map(),
      seen: new Map()
    };
    inst.reading = reading;
    if (!bindAll(inst)) return leave(inst);
    sharedOf(inst.tree).readers.add(inst);
    inst.look = owner => reading.owners.get(keyOf(owner))?.owning?.value;
  }
  if (definition.shares !== undefined) {
    const saved = inst.owning;
    const owning = {
      value: undefined,
      readers: new Set(),
      seq: undefined,
      round: false,
      collected: saved?.collected ?? noReports,
      held: saved?.held ?? false
    };
    inst.owning = owning;
    sharedOf(inst.tree).owners.add(inst);
    refresh(inst, undefined);
    if (saved?.collected !== undefined && !saved.held) due(inst);
  }
  report(inst);
  (inst.closers ??= []).push(() => leave(inst));
};
/** @internal */
export const restored = owner => {
  const owning = owner.owning;
  if (owning === undefined || owner.closed) return;
  owning.held = false;
  due(owner);
};
const due = owner => {
  const tree = owner.tree;
  sharedOf(tree).due.add(owner);
  Kernel.wake(tree);
};
const leave = inst => {
  report(inst);
  const reading = inst.reading;
  if (reading !== undefined) {
    for (const owner of reading.owners.values()) {
      ;
      owner.owning.readers.delete(inst);
    }
  }
  const shared = sharedOf(inst.tree);
  shared.readers.delete(inst);
  if (inst.owning !== undefined) shared.owners.delete(inst);
};
/** @internal */
export const sync = (inst, next, seq) => {
  inst.reselect?.();
  if (inst.owning !== undefined && !refresh(inst, seq)) return;
  report(inst);
  const sends = next?.sends;
  if (sends !== undefined && sends.length > 0) send(inst, sends, seq);
};
const refresh = (inst, seq) => {
  const owning = inst.owning;
  let value;
  try {
    value = ownerValue(definitionOf(inst), inst.model, inst.props, inst.look, owning.collected);
  } catch (error) {
    fail(inst, "shares", error);
    return false;
  }
  if (sharedEqual(owning.value, value)) return true;
  owning.value = value;
  owning.seq = seq;
  let listened = false;
  for (const reader of owning.readers) {
    if (reader.closed) continue;
    Kernel.markDirty(reader);
    if (reader.reading.seen.has(inst)) listened = true;
  }
  if (listened && !owning.round) {
    owning.round = true;
    sharedOf(inst.tree).rounds.push(inst);
  }
  return true;
};
/**
 * @internal
 *
 * An owner that reads others refreshes as it renders, once its props are final. Refreshing when an owner above
 * changes would give its readers' `onChange` a value made from old props.
 */
export const rendered = inst => {
  if (inst.owning !== undefined && inst.reading !== undefined) {
    refresh(inst, undefined);
  }
};
const report = inst => {
  const reading = inst.reading;
  if (reading === undefined) return;
  for (const read of readsOf(definitionOf(inst))) {
    if (read.report === undefined) continue;
    const owner = reading.owners.get(read.key);
    if (owner !== undefined && definitionOf(owner).collects !== undefined) {
      due(owner);
    }
  }
};
const count = (passes, inst, where, message) => {
  const passed = (passes.get(inst) ?? 0) + 1;
  passes.set(inst, passed);
  if (passed <= max) return true;
  fail(inst, where, new Error(inst.path + message));
  return false;
};
const countShared = owner => count(sharedOf(owner.tree).passes, owner, "shares", " sent its readers' onChange or changed its reports " + max + " times in one flush. A reader whose onChange or report answers the shared value with a change of it loops: answer with a value that settles.");
const round = owner => {
  const owning = owner.owning;
  owning.round = false;
  if (owner.closed) return;
  const value = owning.value;
  const seq = owning.seq;
  let counted = false;
  for (const reader of Array.from(owning.readers)) {
    const reading = reader.reading;
    if (reader.closed || !reading.seen.has(owner) || sharedEqual(reading.seen.get(owner), value)) continue;
    if (!counted) {
      counted = true;
      if (!countShared(owner)) return;
    }
    reading.seen.set(owner, value);
    const read = readsOf(definitionOf(reader)).find(read => read.onChange !== undefined && reading.owners.get(read.key) === owner);
    let message;
    try {
      message = read.onChange(value);
    } catch (error) {
      fail(reader, "shared", error, read.name);
    }
    if (message !== undefined && !reader.closed) {
      Kernel.send(reader, message, {
        _tag: "Shared",
        name: read.name,
        path: owner.path,
        seq
      });
    }
    if (owner.closed) return;
  }
};
const collect = owner => {
  const collects = definitionOf(owner).collects;
  const owning = owner.owning;
  if (collects === undefined || owner.closed || owning.held) return;
  const reports = [];
  const hidden = sharedOf(owner.tree).hidden;
  for (const reader of owning.readers) {
    if (reader.closed || hidden.has(reader)) continue;
    const reading = reader.reading;
    for (const read of readsOf(definitionOf(reader))) {
      if (read.report === undefined || reading.owners.get(read.key) !== owner) continue;
      try {
        reports.push(read.report(reader.model, reader.props, (name, key) => View.idOf(reader.path, name, key)));
      } catch (error) {
        return fail(reader, "shared", error, read.name);
      }
    }
  }
  if (sharedEqual(owning.collected, reports) || !countShared(owner)) return;
  owning.collected = reports;
  // Its parts read `p.collected`, and its shared value may derive from it.
  Kernel.markDirty(owner);
  if (!refresh(owner, undefined) || collects.onChange === undefined) return;
  let message;
  try {
    message = collects.onChange(reports);
  } catch (error) {
    return fail(owner, "shares", error);
  }
  Kernel.send(owner, message, {
    _tag: "Collected"
  });
};
const send = (inst, sends, seq) => {
  if (!count(sharedOf(inst.tree).sends, inst, "send", " sent to its owners " + max + " times in one flush. Updates that answer each other loop: answer a send with state, or send from a user event.")) return;
  for (let index = 0; index < sends.length; index++) {
    if (inst.closed) return;
    const key = keyOf(sends[index].owner);
    const owner = nearest(inst, key);
    if (owner !== undefined) {
      Kernel.send(owner, sends[index].message, {
        _tag: "Send",
        path: inst.path,
        seq
      });
    } else if (readsOf(definitionOf(inst)).some(read => read.optional && read.key === key)) {
      inst.tree.log?.(inst, {
        _tag: "SendDropped",
        owner: key.name,
        issued: {
          seq,
          index
        }
      });
    } else {
      return fail(inst, "send", new Error(inst.path + " sent to " + key.name + ", " + absent(inst, key)));
    }
  }
};
//# sourceMappingURL=sharedRun.js.map