import { handle } from "../../internal/handler.js";
import * as internal from "../../internal/scene.js";
import * as cursor from "../../internal/steps.js";
import * as engine from "../../internal/story.js";
import * as Locator from "../../testing/Locator.js";
import * as defaults from "../internal/defaults.js";
import * as fireGlobal from "../internal/fireGlobal.js";
import * as frames from "../internal/frames.js";
import * as globalEvents from "../internal/globalEvents.js";
import * as mediaQueries from "../internal/mediaQueries.js";
import * as signals from "../internal/signals.js";
import * as HtmlLocator from "./HtmlLocator.js";
const follow = (root, node, state) => internal.followNode(root, node, state.root);
const ancestry = (state, node) => engine.ancestry(state, node);
class StepsImpl extends internal.SceneCursor {
  findOne(state, locator, step) {
    const node = super.findOne(state, locator, step);
    const reason = defaults.refusal(step, ancestry(state, node));
    if (reason !== undefined) {
      throw new Error(`${this.name(step)}: ${locator.description} ${reason}`);
    }
    return node;
  }
  click(target) {
    const locator = typeof target === "string" ? Locator.text(target) : target;
    let prevented = false;
    let handled = false;
    return this.act("click", "message", state => {
      const step = this.name("click");
      const description = locator.description;
      let out = state;
      let reached = false;
      let childOnly;
      let captured;
      const send = (node, event, payload = internal.pointer, at = description) => {
        const fired = engine.tryFireNode(out, node, event, payload, step, at);
        if (fired === undefined) return false;
        if ("error" in fired) {
          if (childOnly === undefined || event === "click") {
            childOnly = fired.error;
          }
        } else {
          reached = true;
          handled ||= fired.handled;
          captured ??= fired.captured;
          out = fired.story;
        }
        return fired.prevented;
      };
      const pathOf = node => ancestry(out, node);
      const enabled = (root, node) => {
        const now = follow(root, node, out);
        if (now === undefined) return undefined;
        const path = pathOf(now);
        return defaults.isClickDisabled(path) || HtmlLocator.isInert(path) ? undefined : now;
      };
      const run = () => {
        const found = this.findOne(state, locator, "click");
        if (defaults.isClickDisabled(pathOf(found))) {
          throw new Error(`${step}: ${description} is disabled`);
        }
        const skipMouse = send(found, "pointerdown");
        if (!skipMouse) {
          const held = enabled(state.root, found);
          if (held !== undefined) send(held, "mousedown", internal.mouse);
        }
        const pressed = enabled(state.root, captured ?? found);
        if (pressed === undefined) return;
        const root = out.root;
        const plan = defaults.planClickDefaults(root, pressed, pathOf(pressed), description);
        send(pressed, "pointerup");
        if (!skipMouse) {
          const up = enabled(root, pressed);
          if (up === undefined) return;
          send(up, "mouseup", internal.mouse);
        }
        const released = enabled(root, pressed);
        if (released === undefined) return;
        const clicked = out.root;
        const label = defaults.activatedLabel(clicked, pathOf(released));
        prevented = send(released, "click");
        if (prevented) return;
        if (label === undefined) return apply(root, plan);
        // The label's click may have changed its control.
        const now = follow(clicked, label, out);
        const at = out.root;
        const forwarded = now && defaults.labelledClick(at, now, description);
        if (forwarded === undefined) return;
        if (send(forwarded.node, "click", internal.pointer, forwarded.description)) {
          prevented = true;
        } else apply(at, forwarded.plan);
      };
      const apply = (root, plan) => {
        for (const planned of plan) {
          const now = follow(root, planned.node, out);
          if (now === undefined) continue;
          const payload = planned.payload(out.root, (node, description) => {
            const at = follow(root, node, out);
            if (at === undefined) {
              throw new Error(`${step}: ${description} is no longer in the view`);
            }
            return at;
          });
          if (send(now, planned.event, payload, planned.description)) {
            prevented = true;
          }
        }
      };
      run();
      if (!reached) {
        throw new Error(childOnly ?? `${step}: nothing handles "click" at ${description}`);
      }
      return out;
    }, () => ({
      interaction: handled ? "handled" : "ignored",
      defaultPrevented: prevented
    }));
  }
  type(locator, value, details) {
    return this.one("type", locator, "input", node => defaults.inputPayload(node, value, details));
  }
  change(locator, value) {
    return this.one("change", locator, "change", node => defaults.changePayload(node, value));
  }
  compositionEnd(locator, value) {
    return this.one("compositionEnd", locator, "compositionend", node => ({
      value: value ?? HtmlLocator.value(node) ?? ""
    }));
  }
  keydown(locator, key, details) {
    return this.one("keydown", locator, "keydown", (node, state) => defaults.keyPayload(key, details, ancestry(state, node)));
  }
  submit(locator) {
    return this.interact("submit", state => {
      const step = this.name("submit");
      const node = this.findOne(state, locator, "submit");
      const form = defaults.formOf(ancestry(state, node), state.root);
      if (form === undefined) {
        throw new Error(`${step}: ${locator.description} isn't in a form`);
      }
      return [{
        node: () => form,
        description: `the form of ${locator.description}`,
        event: "submit",
        payload: () => defaults.formFields(state.root, form, undefined)
      }];
    });
  }
  focus(locator) {
    return this.one("focus", locator, "focus", () => ({
      focusVisible: true
    }));
  }
  blur(locator) {
    return this.one("blur", locator, "blur", () => ({}));
  }
  drop(locator, payload) {
    const drop = defaults.drop(payload);
    return this.interact("drop", state => {
      const step = this.name("drop");
      const node = this.findOne(state, locator, "drop");
      // Any layer's `dropTarget` makes a target, a part's included. The scene then decides which layers run.
      const target = engine.ancestry(state, node).find(at => at._tag === "Element" && [at, ...(at.owned ?? [])].some(layer => Object.hasOwn(layer.handlers, "drop") && drop.accepts(layer.eventOptions.drop)));
      if (target === undefined) throw drop.noTarget(step, locator.description);
      return [{
        node: () => target,
        description: `the drop target at ${locator.description}`,
        event: "drop",
        payload: () => drop.payload
      }];
    }).markPrevented();
  }
  /** A drop on a target is always cancelled by the host. */
  markPrevented() {
    return this.replace(engine.update(this.state, {
      defaultPrevented: true
    }));
  }
  fireElement(_element, locator, event, detail) {
    return this.one("fireElement", locator, event, () => ({
      detail
    }));
  }
  fireDocument(event, payload) {
    return this.fireGlobal("fireDocument", "document", event, payload);
  }
  fireWindow(event, payload) {
    return this.fireGlobal("fireWindow", "window", event, payload);
  }
  fireCustomEvent(event, payload) {
    return this.fireGlobal("fireCustomEvent", "document", event, fireGlobal.custom(payload));
  }
  fireGlobal(step, target, event, given) {
    let cancelled = false;
    let handled = false;
    return this.act(step, "message", state => {
      let out = state;
      let heard = false;
      cancelled = fireGlobal.fire(event, given, capture => {
        const sub = out.declared().find(sub => {
          const declared = globalEvents.listenerOf(sub);
          return declared !== undefined && declared.target === target && declared.event === event && declared.capture === capture;
        });
        if (sub === undefined) return [];
        heard = true;
        return [(payload, preventDefault) => {
          const before = engine.heldBy.get(out)?.get(sub.key);
          const held = {
            value: before
          };
          // A press a held listener consumed is handled too, with no message.
          handled = globalEvents.observe(() => globalEvents.run(globalEvents.listenerOf(sub), payload, preventDefault, (message, cancel) => {
            cancel();
            out = engine.dispatch(out, message);
          }, held)).handled || handled;
          if (held.value !== before) {
            const next = new Map(engine.heldBy.get(out));
            if (held.value === undefined) next.delete(sub.key);else next.set(sub.key, held.value);
            out = engine.update(out, {
              held: next
            });
          }
        }];
      });
      if (!heard) {
        throw new Error(`${this.name(step)}: nothing listens for ${JSON.stringify(event)} on the ${target}; active keys: ${JSON.stringify(state.subscriptions())}`);
      }
      return out;
    }, () => ({
      interaction: handled ? "handled" : "ignored",
      defaultPrevented: cancelled
    }));
  }
  // A held listener's state ends with its entry, or once the key's declaration isn't held, as in the runtime.
  settled(state, step) {
    const held = engine.heldBy.get(state);
    if (held !== undefined && held.size > 0) {
      const kept = new Map();
      for (const sub of state.declared()) {
        if (held.has(sub.key) && globalEvents.listenerOf(sub)?.held) {
          kept.set(sub.key, held.get(sub.key));
        }
      }
      if (kept.size < held.size) state = engine.update(state, {
        held: kept
      });
    }
    return super.settled(state, step);
  }
  frame(delta = 16) {
    return this.fireDeclared("frame", "animation frames", delta, frames.handlerOf);
  }
  mediaQuery(query, matches) {
    return this.fireDeclared("mediaQuery", `media query ${JSON.stringify(query)}`, matches, subscription => {
      const declared = mediaQueries.listenerOf(subscription);
      return declared?.query === query ? declared.handler : undefined;
    });
  }
  visibility(visible) {
    return this.fireDeclared("visibility", "visibility", visible, signals.visibilityHandlerOf);
  }
  connectivity(online) {
    return this.fireDeclared("connectivity", "connectivity", online, signals.connectivityHandlerOf);
  }
  fireDeclared(step, what, payload, handlerOf) {
    let handled = false;
    return this.act(step, "message", state => {
      const handler = state.declared().map(handlerOf).find(handler => handler !== undefined);
      if (handler === undefined) {
        throw new Error(`${this.name(step)}: nothing listens for ${what}; active keys: ${JSON.stringify(state.subscriptions())}`);
      }
      const message = handle(handler, payload);
      if (message === undefined) return state;
      handled = true;
      return engine.dispatch(state, message);
    }, () => ({
      interaction: handled ? "handled" : "ignored"
    }));
  }
  expect(locator) {
    return this.expectation(locator, defaults.matchers);
  }
}
/**
 * Starts an HTML scene: `init` with `props`, as a cursor in a scope. It
 * takes what `Scene.make` takes, and runs the same end check when the scope
 * closes.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (component, props, options) => cursor.scoped(make, () => internal.begin(StepsImpl, "HtmlScene", component, props, options));
/**
 * The cursor after `init`. Its steps follow the acknowledgement rule, but
 * nothing checks what's pending or unacknowledged at the end.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const start = (component, props, options) => internal.begin(StepsImpl, "HtmlScene", component, props, options);
//# sourceMappingURL=HtmlScene.js.map