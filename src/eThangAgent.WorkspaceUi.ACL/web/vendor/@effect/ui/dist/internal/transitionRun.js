import { defer } from "./due.js";
import * as Kernel from "./kernel.js";
class Running {
  tree;
  start;
  types = undefined;
  holding = false;
  starting = false;
  stilled = 0;
  waiting = [];
  constructor(tree, start) {
    this.tree = tree;
    this.start = start;
  }
  request(types) {
    if (this.holding || this.stilled > 0) return;
    const set = this.types ??= new Set();
    for (const type of types) set.add(type);
  }
  still(on) {
    if (on) {
      this.stilled++;
      this.types = undefined;
      if (!this.holding) this.drain(true);
    } else if (this.stilled > 0) {
      this.stilled--;
    }
  }
  waits(inst) {
    if (!this.holding && this.types === undefined) return false;
    for (let at = inst.parent; at !== undefined; at = at.parent) {
      if (at.dirty) return true;
    }
    return false;
  }
  quiet(f) {
    return () => {
      this.stilled++;
      try {
        f();
      } finally {
        this.stilled--;
      }
    };
  }
  wait(f) {
    this.waiting.push(this.stilled > 0 ? this.quiet(f) : f);
  }
  hold() {
    const types = this.types;
    if (types === undefined) return false;
    this.types = undefined;
    this.holding = this.starting = true;
    this.start(() => this.resume(), [...types]);
    this.starting = false;
    return this.holding;
  }
  settle() {
    this.types = undefined;
    this.resume();
  }
  drain(quiet) {
    const tree = this.tree;
    if (tree.closed) return;
    const waiting = this.waiting;
    if (waiting.length === 0) return;
    this.waiting = [];
    for (let index = 0; index < waiting.length; index++) {
      const f = waiting[index];
      defer(tree, quiet ? this.quiet(f) : f);
    }
  }
  resume() {
    if (!this.holding) return;
    this.holding = false;
    this.drain(false);
    if (!this.starting && !this.tree.closed) Kernel.flush(this.tree);
  }
}
/** @internal */
export const make = start => tree => new Running(tree, start);
//# sourceMappingURL=transitionRun.js.map