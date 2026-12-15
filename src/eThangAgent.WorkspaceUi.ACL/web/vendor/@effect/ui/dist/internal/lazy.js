/** @internal */
import * as Cause from "effect/Cause";
import * as Predicate from "effect/Predicate";
import * as child from "./child.js";
import * as Kernel from "./kernel.js";
import { LazyTypeId as TypeId } from "./paths.js";
/** @internal */
export { TypeId };
/** @internal */
export const isLazy = u => Predicate.hasProperty(u, TypeId);
/** @internal */
export const stateOf = lazy => lazy.state;
/** @internal */
export const componentOf = component => {
  if (!isLazy(component)) return component;
  const state = stateOf(component);
  return state._tag === "Loaded" ? state.component : undefined;
};
/** @internal */
export const watch = (lazy, listener) => {
  const listeners = lazy.listeners;
  listeners.add(listener);
  return () => listeners.delete(listener);
};
const ComponentTypeId = "~@effect/ui/Component";
const isRenderable = u => Predicate.hasProperty(u, ComponentTypeId);
const watched = /*#__PURE__*/new WeakMap();
const held = /*#__PURE__*/new WeakSet();
function loaded(owner, rec, at) {
  const state = this.state;
  if (state._tag === "Loaded") return state.component;
  if (watched.has(rec) || owner.tree.host.inert) return undefined;
  const failed = state._tag === "Failed";
  if (!failed && owner.tree.host.hold?.(owner, rec, at, this)) {
    held.add(rec);
    return null;
  }
  const unwatch = watch(this, () => {
    const loaded = this.state._tag === "Loaded";
    if (rec.inst !== owner || owner.closed || loaded) {
      unwatch();
      watched.delete(rec);
    }
    if (rec.inst !== owner || owner.closed) return;
    Kernel.settle(owner, rec, at);
    Kernel.wake(owner.tree);
  });
  watched.set(rec, unwatch);
  // A held child whose load failed shows the failure without reloading.
  if (failed ? !held.delete(rec) : state._tag === "Idle") this.preload();
  return undefined;
}
/** @internal */
export const unwatch = rec => {
  watched.get(rec)?.();
  watched.delete(rec);
};
function failure() {
  const state = this.state;
  return state._tag === "Failed" ? Cause.die(state.error) : undefined;
}
const variance = {
  _Props: _ => _,
  _Events: _ => _,
  _R: _ => _,
  _Sl: _ => _
};
/** @internal */
export const make = (name, load, kept) => {
  const preload = () => {
    const state = self.state;
    if (state._tag === "Loaded") return Promise.resolve();
    if (state._tag === "Loading") return state.promise;
    const settle = state => {
      self.state = state;
      for (const listener of self.listeners) listener();
    };
    const promise = new Promise(resolve => resolve(load())).then(component => settle(isRenderable(component) ? {
      _tag: "Loaded",
      component
    } : {
      _tag: "Failed",
      error: new Error(`Component.lazy: "${name}" loaded no component that can be called`)
    }), error => settle({
      _tag: "Failed",
      error
    }));
    self.state = {
      _tag: "Loading",
      promise
    };
    return promise;
  };
  const call = (h, options) => child.make(self, options, h["~alive"]);
  const self = Object.assign(call, {
    [TypeId]: {
      ...variance,
      name
    },
    state: {
      _tag: "Idle"
    },
    listeners: new Set(),
    preload,
    "~load": loaded,
    "~cause": failure,
    "~kept": kept
  });
  return self;
};
//# sourceMappingURL=lazy.js.map