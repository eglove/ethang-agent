/** @internal */
import * as Effect from "effect/Effect";
import * as Exit from "effect/Exit";
import * as Layer from "effect/Layer";
import * as Mount from "../Mount.js";
import * as Locator from "../testing/Locator.js";
import * as TestHost from "../testing/TestHost.js";
import * as caseRun from "./caseRun.js";
import { noop } from "./noop.js";
import * as scene from "./scene.js";
import { atSite, callSite } from "./steps.js";
import * as engine from "./story.js";
/** @internal */
export const ancestors = node => {
  const out = [];
  for (let at = node._tag === "Element" ? node : node.parent; at !== undefined; at = at.parent) out.push(at);
  return out;
};
/** @internal */
export class PlayCursor {
  interaction;
  ignored;
  root;
  settle;
  /** The public Play. A failure points at the caller of its method. */
  play;
  options;
  mounts;
  constructor(options, root, testHost) {
    this.options = options;
    this.root = root;
    this.mounts = testHost.host.mounts;
    this.settle = Effect.provideService(TestHost.settle, TestHost.TestHost, testHost);
  }
  name(step) {
    return `${this.options.module}.${step}`;
  }
  listed() {
    return {
      children: this.root.container.children
    };
  }
  findOne(locator, step) {
    const node = engine.findOne({
      all: this.root.all,
      root: this.listed()
    }, locator, this.name(step));
    const reason = this.options.refuse?.(node, step);
    if (reason !== undefined) {
      throw new Error(`${this.name(step)}: ${locator.description} ${reason}`);
    }
    return node;
  }
  send(node, event, payload) {
    const path = ancestors(node);
    const target = (this.options.bubbles?.(event) === false ? path.slice(0, 1) : path).find(at => Object.hasOwn(at.handlers, event));
    if (target === undefined) return undefined;
    let prevented = event === "submit" || target.eventOptions[event]?.preventDefault === "always";
    let captured;
    const handled = target.dispatch(event, target.handlers[event], payload, options => {
      if (options.preventDefault === true) prevented = true;
      if (options.capturePointer === true && event === "pointerdown") {
        captured = target;
      }
    });
    return {
      handled,
      prevented,
      captured
    };
  }
  checkReady(name) {
    if (this.ignored !== undefined) {
      throw new Error(`${name}: the ${this.ignored} before it produced no message: acknowledge it with expectIgnored()`);
    }
  }
  step(step, body) {
    const site = callSite(this.play[step]);
    const name = this.name(step);
    const run = f => Effect.sync(() => atSite(site, f));
    return Effect.gen({
      self: this
    }, function* () {
      let reached = false;
      let handled = false;
      let event;
      let description;
      const action = {
        find: locator => {
          description ??= locator.description;
          return this.findOne(locator, step);
        },
        send: (node, sent, payload) => {
          event ??= sent;
          const out = this.send(node, sent, payload);
          if (out !== undefined) {
            reached = true;
            handled ||= out.handled;
          }
          return out;
        },
        heard: produced => {
          reached = true;
          handled ||= produced;
        }
      };
      yield* this.settle;
      const parts = yield* run(() => {
        this.checkReady(name);
        return body(action)?.[Symbol.iterator]();
      });
      if (parts !== undefined) {
        while (!(yield* run(() => parts.next().done))) yield* this.settle;
      }
      yield* run(() => {
        if (!reached) {
          throw new Error(`${name}: nothing handles "${event}" at ${description}`);
        }
        this.interaction = handled ? "handled" : "ignored";
        this.ignored = handled ? undefined : step;
      });
      yield* this.settle;
    });
  }
  /** The one live mount in the tree matching `target`, and on `element` when given. */
  findMount(target, element, step) {
    const live = this.mounts().filter(mount => ancestors(mount.node).includes(this.root.container));
    return scene.pickMount(this.name(step), "live", target, live, element === undefined ? live : live.filter(mount => mount.node === element), mount => `${engine.describeMount(mount.mount)} at ${mount.path} on <${mount.node.tag}>`);
  }
  expectation(locator, matchers) {
    return scene.makeExpectation(this.name("expect"), locator, matchers, (check, method) => {
      const site = callSite(method);
      return Effect.andThen(this.settle, Effect.sync(() => atSite(site, () => check(this.root.all(locator), this.root.container, this.listed()))));
    });
  }
  finish(site) {
    return Effect.andThen(Effect.orDie(this.settle), Effect.sync(() => atSite(site, () => {
      if (this.ignored !== undefined) {
        throw new Error(`${this.name("make")}: the last ${this.ignored} produced no message: acknowledge it with expectIgnored()`);
      }
    })));
  }
}
/** The Play's own steps. The host's are set on top, never on the cursor. */
class PlaySteps {
  #cursor;
  root;
  constructor(cursor) {
    this.#cursor = cursor;
    this.root = cursor.root;
    cursor.play = this;
  }
  click(target) {
    const locator = typeof target === "string" ? Locator.text(target) : target;
    return this.#cursor.step("click", action => {
      action.send(action.find(locator), "click", scene.pointer);
    });
  }
  fire(locator, event, payload = {}) {
    return this.#cursor.step("fire", action => {
      action.send(action.find(locator), event, payload);
    });
  }
  mounted(...args) {
    const site = callSite(this.mounted);
    const targeted = Mount.isDefinition(args[0]) || Mount.isMount(args[0]);
    const locator = targeted ? undefined : args[0];
    const [target, ...result] = targeted ? args : args.slice(1);
    return Effect.gen({
      self: this
    }, function* () {
      yield* this.#cursor.settle;
      yield* Effect.sync(() => atSite(site, () => {
        this.#cursor.checkReady(this.#cursor.name("mounted"));
        const element = locator && this.#cursor.findOne(locator, "mounted");
        this.#cursor.findMount(target, element, "mounted").answer(result.length === 0 ? noop : result[0]);
      }));
      yield* this.#cursor.settle;
    });
  }
  expectMount(mount) {
    const site = callSite(this.expectMount);
    return Effect.andThen(this.#cursor.settle, Effect.sync(() => atSite(site, () => {
      this.#cursor.findMount(mount, undefined, "expectMount");
    })));
  }
  expect(locator) {
    return this.#cursor.expectation(locator, scene.matchers);
  }
  expectIgnored() {
    const site = callSite(this.expectIgnored);
    return Effect.sync(() => atSite(site, () => {
      if (this.#cursor.interaction !== "ignored") {
        throw new Error(`${this.#cursor.name("expectIgnored")}: ${this.#cursor.interaction === undefined ? "no interaction has run" : "the last interaction produced a message"}`);
      }
      this.#cursor.ignored = undefined;
    }));
  }
}
/** @internal */
export const custom = options => {
  const site = callSite(options.caller);
  const {
    layer,
    ...c
  } = options.start;
  const run = Effect.gen(function* () {
    const testHost = yield* TestHost.TestHost;
    const root = yield* caseRun.mount(c, TestHost.mount(c.component, c.props, {
      hot: caseRun.session(c)
    }));
    const cursor = new PlayCursor(options, root, testHost);
    const play = new PlaySteps(cursor);
    const steps = options.steps({
      root,
      settle: cursor.settle,
      step: (step, body) => cursor.step(step, body),
      expect: (locator, matchers) => cursor.expectation(locator, {
        ...scene.matchers,
        ...matchers
      })
    });
    Object.defineProperties(play, Object.getOwnPropertyDescriptors(Effect.isEffect(steps) ? yield* steps : steps));
    yield* cursor.settle;
    yield* Effect.addFinalizer(exit => Exit.isSuccess(exit) ? cursor.finish(site) : Effect.void);
    return play;
  });
  const wrap = options.around;
  // Suspended, so each run gets what the wrapper makes.
  const around = wrap === undefined ? run : Effect.suspend(() => wrap(run));
  // The layer wraps the host's part too, so the host and the mount see one set of services.
  return layer === undefined ? around : Effect.flatMap(Layer.build(layer), context => Effect.provide(around, context));
};
//# sourceMappingURL=play.js.map