/**
 * The cursor behind `Scene` and `HtmlScene`: the shared steps, plus the
 * steps that drive the rendered view and assert on it.
 *
 * @internal
 */
import { dev } from "#dev";
import * as AsyncResult from "effect/reactivity/AsyncResult";
import * as Mount from "../Mount.js";
import * as Locator from "../testing/Locator.js";
import { matcher, own } from "./attrs.js";
import * as match from "./match.js";
import { noop } from "./noop.js";
import { Cursor } from "./steps.js";
import * as cursor from "./steps.js";
import * as engine from "./story.js";
const findDeclared = (state, child, key, step) => {
  const found = engine.findChild(state.view(), child, key, step);
  const owner = found.child.owner;
  if (owner !== undefined && owner.path !== "/" + state.component.definition.name) {
    throw new Error(`${step}: ${engine.pathOf(state, found)} is declared with p.child by ${owner.path}, whose update takes its events. ` + "A scene doesn't run a child's update: write a scene of that component, or a TestHost test.");
  }
  return found;
};
/**
 * One element, for the matchers that check a single one.
 *
 * @internal
 */
export const single = check => (nodes, root) => nodes.length === 1 ? check(nodes[0], root) : `${nodes.length} elements match`;
const compare = (value, expected, name, kind) => {
  const pass = expected === false ? value === undefined : value !== undefined && (expected === undefined || matcher(expected)(value));
  if (pass) return undefined;
  const what = JSON.stringify(name) + " " + kind;
  return value === undefined ? `it has no ${what}` : `its ${what} is ${JSON.stringify(value)}`;
};
/**
 * `key` normalizes expected names for both lookup and failure messages.
 *
 * @internal
 */
export const record = (expected, kind, read, key = name => name) => single(node => {
  const values = read(node);
  const failures = [];
  for (const [name, value] of Object.entries(expected)) {
    const at = key(name);
    const failure = value === undefined ? `${JSON.stringify(at)} is undefined, use false for an absent ${kind}` : compare(own(values, at), value, at, kind);
    if (failure !== undefined) failures.push(failure);
  }
  return failures.length === 0 ? undefined : failures.join(", ");
});
/**
 * The matchers every scene's `expect` has, each made from the arguments the test gave it.
 *
 * @internal
 */
export const matchers = {
  toExist: () => nodes => nodes.length === 0 ? "nothing matches" : undefined,
  toBeAbsent: () => nodes => nodes.length === 0 ? undefined : `${nodes.length} elements match`,
  toHaveCount: count => nodes => nodes.length === count ? undefined : `${nodes.length} elements match`,
  toHaveText: expected => single(node => {
    const text = Locator.textOf(node).replace(/\s+/g, " ").trim();
    return matcher(expected)(text) ? undefined : `its text is ${JSON.stringify(text)}`;
  }),
  toHaveAttribute: (name, expected) => single(({
    attrs
  }) => compare(own(attrs, name), expected, name, "attribute")),
  toHaveAttributes: expected => record(expected, "attribute", ({
    attrs
  }) => attrs)
};
const describeExpected = expected => expected instanceof RegExp ? String(expected) : typeof expected === "object" && expected !== null ? `{${Object.entries(expected).map(([name, value]) => JSON.stringify(name) + ": " + describeExpected(value)).join(", ")}}` : JSON.stringify(expected);
/** @internal */
export const makeExpectation = (step, locator, matchers, run) => {
  const out = {};
  for (const [name, make] of Object.entries(matchers)) {
    const method = (...args) => run((nodes, root, listed = root) => {
      const failure = make(...args)(nodes, root);
      if (failure !== undefined) {
        throw new Error(`${step}(${locator.description}).${name}(${args.map(describeExpected).join(", ")}): ${failure}; ${engine.describeCandidates(listed)}`);
      }
    }, method);
    out[name] = method;
  }
  return out;
};
/** `state` with the slot of `found` recorded as `result`: the view shows its `fallback` of it. */
const withSlot = (state, found, result) => {
  const statuses = new Map(engine.childStatuses.get(state));
  statuses.set(engine.pathOf(state, found), result);
  return engine.update(state, {
    childStatus: statuses
  });
};
const keyAnd = args => args.length === 1 ? [undefined, args[0]] : args;
// ---------------------------------------------------------------------------
// mounts
// ---------------------------------------------------------------------------
/** A node as its siblings match it: an expanded headless child by the outermost child it was. */
const asSibling = node => engine.expansionOf.get(node)?.[0]?.child ?? node;
/**
 * Whether `node` patches `old` once matched, as the runtime decides. A child that
 * switches from its view to its fallback is new: the runtime creates the fallback.
 */
const continues = (old, node) => {
  const olds = engine.expansionOf.get(old) ?? [];
  const news = engine.expansionOf.get(node) ?? [];
  return olds.length === news.length && news.every((each, index) => each.fallback === olds[index].fallback && match.patches(olds[index].child, each.child)) && match.patches(old, node);
};
const childrenOf = node => node.children ?? [];
/** A slotted child's `children` by slot, else the one list. */
const groups = node => {
  const children = childrenOf(node);
  const lengths = engine.slotLengths.get(node);
  if (lengths === undefined) return new Map([["", children]]);
  const out = new Map();
  let at = 0;
  for (const [name, length] of lengths) {
    out.set(name, children.slice(at, at + length));
    at += length;
  }
  return out;
};
const nodePath = (root, target) => {
  if (root === target) return [];
  for (const [name, list] of groups(root)) {
    for (let index = 0; index < list.length; index++) {
      const rest = nodePath(list[index], target);
      if (rest !== undefined) return [[name, index], ...rest];
    }
  }
  return undefined;
};
/** @internal */
export const followNode = (oldRoot, node, newRoot) => {
  if (oldRoot === newRoot) return node;
  const path = nodePath(oldRoot, node);
  if (path === undefined || !continues(oldRoot, newRoot)) return undefined;
  let oldAt = oldRoot;
  let newAt = newRoot;
  for (const [slot, oldIndex] of path) {
    const olds = groups(oldAt).get(slot) ?? [];
    const news = groups(newAt).get(slot) ?? [];
    const paired = match.matchSiblings(olds.map(asSibling), news.map(asSibling));
    const newIndex = paired.indexOf(oldIndex);
    if (newIndex < 0) return undefined;
    const oldChild = olds[oldIndex];
    const newChild = news[newIndex];
    if (!continues(oldChild, newChild)) return undefined;
    oldAt = oldChild;
    newAt = newChild;
  }
  return newAt;
};
/**
 * The scene's mounts in `tree`, each followed from the render before as the runtime keeps a mount
 * running: on an element the runtime patched, an element's own mount for the same definition, and a
 * part's for the same owner and definition. Any other is new, and in flight until a step acknowledges
 * it. Only the component's own mounts count: its elements', those in content it passed to a child's
 * slots, and those of the parts it owns.
 */
const followMounts = (state, tree) => {
  const own = "/" + state.component.definition.name;
  const before = new Map();
  for (const live of state.ack.mounts) {
    const list = before.get(live.element);
    if (list === undefined) before.set(live.element, [live]);else list.push(live);
  }
  const mounts = [];
  const continued = new Set();
  const follow = (mount, owner, element, old) => {
    const kept = old.find(live => live.owner === owner && live.mount.name === mount.name);
    if (kept !== undefined) continued.add(kept);
    mounts.push(kept === undefined ? {
      mount,
      owner,
      element,
      acknowledged: false,
      ended: false
    } : {
      ...kept,
      mount,
      element
    });
  };
  const walk = (old, node, authored) => {
    if (node._tag === "Element") {
      const olds = old === undefined ? [] : before.get(old) ?? [];
      if (authored && node.mount !== undefined) {
        follow(node.mount, undefined, node, olds);
      }
      for (const layer of node.owned ?? []) {
        if (layer.mount !== undefined && layer.owner.path === own) {
          follow(layer.mount, own, node, olds);
        }
      }
    }
    // A slotted child and an outlet show their content under `children`: an outlet's is a parent's.
    const below = authored && node._tag !== "Outlet";
    if (old === undefined) {
      // Nothing to match against: every mount below is new.
      for (const child of childrenOf(node)) walk(undefined, child, below);
      return;
    }
    const oldGroups = groups(old);
    for (const [name, news] of groups(node)) {
      const olds = oldGroups.get(name) ?? [];
      const paired = match.matchSiblings(olds.map(asSibling), news.map(asSibling));
      news.forEach((child, index) => {
        const was = paired[index] < 0 ? undefined : olds[paired[index]];
        walk(was !== undefined && continues(was, child) ? was : undefined, child, below);
      });
    }
  };
  // With no mount to follow, every mount in `tree` is new.
  const root = state.ack.mounts.length === 0 ? undefined : state.ack.tree;
  walk(root !== undefined && continues(root, tree) ? root : undefined, tree, true);
  return {
    mounts,
    removed: state.ack.mounts.filter(live => !continued.has(live))
  };
};
/**
 * Records the scene's mounts in its view after a step. Throws when the step removed a mount nothing
 * acknowledged: a test that never named it couldn't know it was there.
 */
const trackMounts = (state, step) => {
  const tree = state.view();
  if (tree === state.ack.tree) return state;
  const {
    mounts,
    removed
  } = followMounts(state, tree);
  const lost = removed.filter(live => !live.acknowledged);
  if (lost.length > 0) {
    throw new Error(`${step}: the step removed a mount nothing acknowledged:\n  - ${lost.map(live => `${engine.describeMount(live.mount)} on <${live.element.tag}>: end it with mounted, or acknowledge it running with expectMount, before the step that removes it`).join("\n  - ")}`);
  }
  return engine.update(state, {
    ack: {
      ...state.ack,
      mounts,
      tree
    }
  });
};
/**
 * The one of `candidates` matching `target`. Throws when none or several do,
 * listing `all` with `describe`.
 *
 * @internal
 */
export const pickMount = (step, kind, target, all, candidates = all, describe = live => engine.describeMount(live.mount)) => {
  const byName = Mount.isDefinition(target);
  const found = candidates.filter(live => byName ? live.mount.name === target.name : Mount.sameArgs(live.mount, target));
  if (found.length === 1) return found[0];
  const wanted = byName ? target.name : engine.describeMount(target);
  const list = all.length === 0 ? "nothing" : all.map(describe).join(", ");
  throw new Error(found.length === 0 ? `${step}: no ${kind} mount matches ${wanted}; mounts: ${list}` : `${step}: ${found.length} ${kind} mounts match ${wanted}; mounts: ${list}`);
};
const withMount = (state, live, next) => engine.update(state, {
  ack: {
    ...state.ack,
    mounts: state.ack.mounts.map(each => each === live ? next : each)
  }
});
/**
 * The cursor of a scene.
 *
 * @internal
 */
export class SceneCursor extends Cursor {
  project(state) {
    return {
      ...cursor.baseRecord(state),
      defaultPrevented: state.defaultPrevented,
      view: state.view,
      get root() {
        return state.root;
      },
      get: state.get,
      query: state.query,
      all: state.all
    };
  }
  get defaultPrevented() {
    return this.state.defaultPrevented;
  }
  get view() {
    return this.state.view();
  }
  get root() {
    return this.state.root;
  }
  get(locator) {
    return this.state.get(locator);
  }
  query(locator) {
    return this.state.query(locator);
  }
  all(locator) {
    return this.state.all(locator);
  }
  settled(state, step) {
    // Rendered once the step has settled, so a defect in `view` fails it.
    return trackMounts(state, step);
  }
  /**
   * Runs one interaction made of several events on elements of the view, in order. `events` plans them
   * from the view the interaction starts on. Each event goes to the view as it is after the one before.
   * The interaction is ignored only when none of them produced a message, and its default is cancelled
   * when any was.
   */
  interact(step, events) {
    let prevented = false;
    let handled = false;
    return this.act(step, "message", state => {
      let out = state;
      for (const {
        description,
        event,
        node,
        payload
      } of events(state)) {
        const target = node(out);
        const fired = engine.fireNode(out, target, event, payload(out, target), this.name(step), description);
        prevented ||= fired.prevented;
        handled ||= fired.handled;
        out = fired.story;
      }
      return out;
    }, () => ({
      interaction: handled ? "handled" : "ignored",
      defaultPrevented: prevented
    }));
  }
  findOne(state, locator, step) {
    return engine.findOne(state, locator, this.name(step));
  }
  /** An interaction of one event, on the one element `locator` matches. */
  one(step, locator, event, payload) {
    return this.interact(step, state => {
      const node = this.findOne(state, locator, step);
      return [{
        node: () => node,
        description: locator.description,
        event,
        payload: () => payload(node, state)
      }];
    });
  }
  click(target) {
    return this.one("click", typeof target === "string" ? Locator.text(target) : target, "click", () => pointer);
  }
  fire(locator, event, payload = {}) {
    return this.one("fire", locator, event, () => payload);
  }
  childEmit(child, ...args) {
    const [key, event] = keyAnd(args);
    return this.act("childEmit", "message", state => {
      const found = findDeclared(state, child, key, this.name("childEmit")).child;
      return engine.dispatch(state, found.onEmit(event));
    });
  }
  childFailure(child, ...args) {
    const [key, cause] = keyAnd(args);
    return this.act("childFailure", "message", state => {
      const found = findDeclared(state, child, key, this.name("childFailure"));
      const failure = AsyncResult.failure(cause);
      return engine.dispatch(withSlot(state, found, failure), found.child.onFailure?.(failure));
    });
  }
  childPending(child, key) {
    const step = this.name("childPending");
    return this.act("childPending", "acting", state => {
      const found = findDeclared(state, child, key, step);
      if (found.child.fallback === undefined) {
        throw new Error(`${step}: the child has no fallback to show while it's pending`);
      }
      return withSlot(state, found, AsyncResult.initial(true));
    });
  }
  givenChild(child, ...args) {
    const [key, model] = keyAnd(args);
    const step = this.name("givenChild");
    // The Model is for the instance the step selected: the one at its path, as the runtime keys instances.
    const path = engine.findChild(this.state.view(), child, key, step).path;
    if (path === undefined) {
      throw new Error(`${step}: the child isn't one the scene expands`);
    }
    return this.act("givenChild", "acting", state => {
      const given = new Map(engine.childModels.get(state));
      given.set(path, model);
      return engine.update(state, {
        childModels: given
      });
    });
  }
  collected(reports) {
    const step = this.name("collected");
    return this.act("collected", "message", state => engine.withReports(state, reports, step));
  }
  givenShared(state, step) {
    // Another `shared` step may give a value the view still misses.
    return engine.renderSharing(state) ? trackMounts(state, step) : state;
  }
  mounted(target, ...result) {
    const step = this.name("mounted");
    const live = pickMount(step, "rendered", target, this.state.ack.mounts);
    if (live.ended && !live.mount.stream) {
      throw new Error(`${step}: the mount ${engine.describeMount(live.mount)} already ended: one that isn't from Mount.makeStream ends once`);
    }
    // `findMount` matched `target`, so `result` is the Source of this mount. A mount that ends with
    // `Component.noop` takes no result, but `undefined` given is a result.
    const message = live.mount.resolve(result.length === 0 ? noop : result[0]);
    return this.act("mounted", "acting", state => engine.dispatch(withMount(state, live, {
      ...live,
      acknowledged: true,
      ended: true
    }), message));
  }
  expectMount(mount) {
    const live = pickMount(this.name("expectMount"), "rendered", mount, this.state.ack.mounts);
    return this.replace(withMount(this.state, live, {
      ...live,
      acknowledged: true
    }));
  }
  parts(f) {
    const component = this.state.component;
    if (component.parts === undefined) {
      throw new Error(`${this.name("parts")}: ${this.state.component.definition.name} is not a headless component`);
    }
    f(engine.rootParts(component, this.state.model, this.state.props, this.state));
    return this;
  }
  expect(locator) {
    return this.expectation(locator, matchers);
  }
  /** An expectation over `locator`: one method per matcher, each returning the cursor. */
  expectation(locator, matchers) {
    return makeExpectation(this.name("expect"), locator, matchers, check => {
      check(this.state.all(locator), this.state.root);
      return this;
    });
  }
  expectHandled() {
    if (this.state.ack.interaction !== "handled") {
      throw new Error(`${this.name("expectHandled")}: ${describeInteraction(this.state)}`);
    }
    return this;
  }
  expectIgnored() {
    if (this.state.ack.interaction !== "ignored") {
      throw new Error(`${this.name("expectIgnored")}: ${describeInteraction(this.state)}`);
    }
    return this.replace(engine.update(this.state, {
      ack: {
        ...this.state.ack,
        ignored: false
      }
    }));
  }
  expectDefaultPrevented(expected = true) {
    if (this.state.defaultPrevented !== expected) {
      throw new Error(`${this.name("expectDefaultPrevented")}: the default was ${this.state.defaultPrevented ? "" : "not "}cancelled`);
    }
    return this;
  }
  expectLazyReused() {
    const step = this.name("expectLazyReused");
    if (!dev) {
      throw new Error(`${step}: requires a non-production build of @effect/ui`);
    }
    const store = {
      lazy: undefined
    };
    const shared = engine.stableRootShared(this.state);
    const collected = engine.collectedOf(this.state);
    engine.viewOfFields(this.state, shared, store, collected);
    const lazies = store.lazy;
    if (lazies === undefined) {
      throw new Error(`${step}: the view didn't call h.lazy`);
    }
    const counts = new Map();
    lazies.missed = (entry, fn, args) => {
      const reason = classifyLazyMiss(entry, lazies.round, fn, args);
      counts.set(reason, (counts.get(reason) ?? 0) + 1);
    };
    engine.viewOfFields(this.state, shared, store, collected);
    engine.report(step, "h.lazy calls missed on a repeat render", Array.from(counts, ([reason, count]) => count === 1 ? reason : `${reason} (${count} calls)`));
    return this;
  }
}
const fnName = fn => fn.name || "<anonymous>";
const classifyLazyMiss = (entry, round, fn, args) => {
  const name = fnName(fn);
  if (entry === undefined) {
    return args.length === 0 ? `${name}: no entry (function identity changed or not called on first render)` : `${name}: no entry for first argument`;
  }
  if (entry.round === round) {
    return `${name}: first argument shared with an earlier call (${fnName(entry.fn)})`;
  }
  if (entry.fn !== fn) return `${name}: function changed`;
  const changed = [];
  const length = Math.max(entry.args.length, args.length);
  for (let i = 0; i < length; i++) {
    if (i >= entry.args.length || i >= args.length || args[i] !== entry.args[i]) {
      changed.push(i);
    }
  }
  return changed.length === 1 ? `${name}: argument ${changed[0]} changed` : `${name}: arguments ${changed.join(", ")} changed`;
};
const describeInteraction = state => state.ack.interaction === undefined ? "the last step wasn't an interaction" : state.ack.interaction === "handled" ? "the last interaction produced a message" : "the last interaction produced no message";
/**
 * What a click sends when nothing says otherwise: the primary button, at the origin, with no modifier.
 *
 * @internal
 */
export const pointer = {
  button: 0,
  x: 0,
  y: 0,
  shift: false,
  ctrl: false,
  alt: false,
  meta: false,
  pointerId: 1,
  pointerType: "mouse"
};
/**
 * What a click's `mousedown` and `mouseup` send: `pointer`, without a pointer id, as a browser's mouse events.
 *
 * @internal
 */
export const mouse = {
  ...pointer,
  pointerId: -1
};
/**
 * Starts a scene cursor over `component`, or over the stand-in a headless or slotted scene builds from
 * `options`.
 *
 * @internal
 */
export const begin = (Ctor, module, component, props, options) => {
  const made = options === undefined ? component : options.slots !== undefined ? engine.withSlots(component, options.slots, options.elements) : engine.withView(component, options.view, options.elements);
  const state = cursor.initial(made, props);
  // A missing shared value can't be given before the first step.
  return new Ctor(module, engine.renderSharing(state) ? trackMounts(state, `${module}.start`) : state);
};
//# sourceMappingURL=scene.js.map