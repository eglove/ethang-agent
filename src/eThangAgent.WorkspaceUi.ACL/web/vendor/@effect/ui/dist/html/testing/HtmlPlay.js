/**
 * `Play` with the HTML vocabulary: steps that send what the browser host
 * sends for each user action, and assertions on fields.
 *
 * `HtmlPlay.HtmlPlay` extends `Play.Play`, so every Play step works here.
 * Each step is the `HtmlScene` step of the same name, sent to the tree on
 * `TestHost`. `click` sends `pointerdown`, `mousedown`, `pointerup`, `mouseup` and `click`,
 * then runs the browser's defaults as `HtmlScene.click` does: it throws on a
 * disabled control, a submit button submits its form with the fields read from
 * the tree, a checkbox or radio button fires `input` and `change`, a
 * `popovertarget` button toggles its popover, and a label clicks its control.
 *
 * Some things differ from a Scene, as they do in a browser. `type` and
 * `change` write the field's `value`, and a click on a checkbox or radio
 * button its `checked`, unchecking the rest of a radio group, before the
 * event, so an uncontrolled field keeps what the user entered. A controlled
 * field goes back to what the view set once the step settles, unless the
 * Model took the edit. A `popovertarget` click opens or closes the popover,
 * so the next click sees it. `click` settles between the press (`pointerdown`,
 * `mousedown`) and the release (`pointerup`, `mouseup`, `click`, defaults), while the
 * release events run with no render between them, so a submit reads the fields
 * as they were before the click's own message. And `focus`, `blur` and the
 * browser's other events that don't bubble go to the matched element only.
 *
 * **Example** (Signing in)
 *
 * ```ts import.meta.vitest
 * import { UiSchema } from "@effect/ui"
 * import { Html } from "@effect/ui/html"
 * import { HtmlLocator, HtmlPlay } from "@effect/ui/html/testing"
 * import { Locator, TestHost } from "@effect/ui/testing"
 * import { Effect, Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({
 *   ChangedEmail: { value: Schema.String },
 *   SubmittedForm: {}
 * })
 *
 * const SignIn = Html.component({
 *   name: "SignIn",
 *   model: Schema.Struct({ email: Schema.String, signedIn: Schema.Boolean }),
 *   message: Message
 * }).make({
 *   init: () => ({ email: "", signedIn: false }),
 *   update: ($, message) =>
 *     Message.match(message, {
 *       ChangedEmail: ({ value }) => $.evolve({ email: value }),
 *       SubmittedForm: () => $.evolve({ signedIn: true })
 *     }),
 *   view: (h, model) =>
 *     model.signedIn
 *       ? h.p(`Welcome, ${model.email}`)
 *       : h.form.on("submit", Message.SubmittedForm()).children(
 *         h.label.attr("for", "email").children("Email"),
 *         h.input.attr("id", "email").value(model.email).on("input", ({ value }) => Message.ChangedEmail({ value })),
 *         h.button.children("Sign In")
 *       )
 * })
 *
 * Effect.gen(function*() {
 *   const play = yield* HtmlPlay.make(SignIn, {})
 *   yield* play.type(HtmlLocator.label("Email"), "alice@example.com")
 *   yield* play.click(HtmlLocator.role("button", { name: "Sign In" }))
 *   yield* play.expect(Locator.text("Welcome, alice@example.com")).toExist()
 * }).pipe(Effect.scoped, Effect.provide(TestHost.layer()), Effect.runPromise)
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
import * as Option from "effect/Option";
import * as controlled from "../../internal/controlled.js";
import * as internal from "../../internal/play.js";
import * as scene from "../../internal/scene.js";
import * as Renderer from "../../Renderer.js";
import * as Locator from "../../testing/Locator.js";
import * as Play from "../../testing/Play.js";
import * as TestHost from "../../testing/TestHost.js";
import * as Html from "../Html.js";
import * as HtmlSubscription from "../HtmlSubscription.js";
import * as defaults from "../internal/defaults.js";
import { isCustomTag } from "../internal/elements.js";
import * as fireGlobal from "../internal/fireGlobal.js";
import * as globalEvents from "../internal/globalEvents.js";
import { ownEvents } from "../internal/ownEvents.js";
import { controls } from "../internal/testFocus.js";
import * as HtmlLocator from "./HtmlLocator.js";
import * as TestGlobalEvents from "./TestGlobalEvents.js";
import * as TestHtmlHost from "./TestHtmlHost.js";
const htmlSteps = (driver, {
  focus,
  keys
}) => {
  const tracked = step => {
    if (focus === undefined) {
      throw new Error(`HtmlPlay.${step}: focus isn't tracked, as the Html.Host provided isn't a TestHtmlHost`);
    }
    return focus;
  };
  const input = pointer => focus?.input(pointer);
  const focusFrom = path => {
    if (focus === undefined) return undefined;
    input(true);
    const index = path.findIndex((_, i) => defaults.isFocusable(path.slice(i)));
    return focus.move(index === -1 ? undefined : path[index]);
  };
  return {
    click(target) {
      const locator = typeof target === "string" ? Locator.text(target) : target;
      return driver.step("click", function* (action) {
        let reached = false;
        let handled = false;
        let captured;
        // Focus events can handle a click even without a click listener.
        const focused = heard => {
          if (heard === undefined) return;
          reached = true;
          handled ||= heard;
          action.heard(heard);
        };
        const send = (node, event, payload = scene.pointer) => {
          const fired = action.send(node, event, payload);
          if (fired === undefined) return false;
          reached = true;
          handled ||= fired.handled;
          captured ??= fired.captured;
          return fired.prevented;
        };
        const found = action.find(locator);
        if (defaults.isClickDisabled(internal.ancestors(found))) {
          throw new Error(`HtmlPlay.click: ${locator.description} is disabled`);
        }
        const skipMouse = send(found, "pointerdown");
        if (!skipMouse && !send(found, "mousedown", scene.mouse)) {
          focused(focusFrom(internal.ancestors(found)));
        }
        const node = captured ?? found;
        if (handled) yield;
        const container = driver.root.container;
        const path = internal.ancestors(node);
        if (path.includes(container) && !defaults.isClickDisabled(path) && !HtmlLocator.isInert(path)) {
          const label = defaults.activatedLabel(container, path);
          const plan = label === undefined ? defaults.planClickDefaults(container, node, path, locator.description) : [];
          send(node, "pointerup");
          if (!skipMouse) send(node, "mouseup", scene.mouse);
          const apply = plan => {
            for (const {
              checks,
              event,
              node,
              payload
            } of plan) {
              const element = node;
              if (checks !== undefined) {
                for (const [other, checked] of checks()) {
                  const control = other;
                  control.props.checked = checked;
                }
              }
              // After the checks, so a form's fields read the new state.
              const sent = payload(container, node => node);
              if (event === "toggle") {
                element.props.popoverOpen = sent.open;
              }
              send(element, event, sent);
            }
          };
          if (!send(node, "click")) {
            apply(plan);
            const forwarded = label !== undefined && internal.ancestors(label).includes(container) ? defaults.labelledClick(container, label, locator.description) : undefined;
            if (forwarded !== undefined) {
              const control = forwarded.node;
              focused(focus?.move(control));
              if (!send(control, "click")) apply(forwarded.plan);
            }
          }
        }
        if (!reached) {
          throw new Error(`HtmlPlay.click: nothing handles "click" at ${locator.description}`);
        }
      });
    },
    type(locator, value) {
      return driver.step("type", action => {
        const node = action.find(locator);
        input(false);
        const payload = defaults.inputPayload(node, value);
        node.props.value = value;
        action.send(node, "input", payload);
      });
    },
    change(locator, value) {
      return driver.step("change", action => {
        const node = action.find(locator);
        const payload = defaults.changePayload(node, value);
        node.props.value = payload.value;
        if ("checked" in payload) node.props.checked = payload.checked;
        action.send(node, "change", payload);
      });
    },
    keydown(locator, key, details) {
      return driver.step("keydown", action => {
        const node = action.find(locator);
        input(false);
        action.send(node, "keydown", defaults.keyPayload(key, details, internal.ancestors(node)));
      });
    },
    press(key, details) {
      return driver.step("press", action => {
        input(false);
        const node = focus?.active();
        const {
          modal,
          timeStamp,
          ...rest
        } = details ?? {};
        const payload = defaults.keyPayload(key, rest, node === undefined ? [] : internal.ancestors(node));
        let sent;
        const handled = keys.down({
          ...payload,
          timeStamp: timeStamp ?? 0,
          modal: modal ?? HtmlLocator.isInert([], driver.root.container)
        }, () => {
          if (node !== undefined) sent = action.send(node, "keydown", payload);
          return sent?.prevented === true;
        });
        if (handled !== undefined) action.heard(handled);else if (sent === undefined) {
          throw new Error(`HtmlPlay.press: nothing listens for "keydown"`);
        }
      });
    },
    submit(locator) {
      return driver.step("submit", action => {
        const node = action.find(locator);
        const container = driver.root.container;
        const form = defaults.formOf(internal.ancestors(node), container);
        if (form === undefined) {
          throw new Error(`HtmlPlay.submit: ${locator.description} isn't in a form`);
        }
        action.send(form, "submit", defaults.formFields(container, form, undefined));
      });
    },
    focus(locator) {
      return driver.step("focus", action => {
        const node = action.find(locator);
        const control = tracked("focus");
        if (!defaults.isFocusable(internal.ancestors(node))) {
          throw new Error(`HtmlPlay.focus: ${locator.description} can't take focus: it isn't focusable, or it is disabled or hidden`);
        }
        input(false);
        control.move(node);
        action.heard(true);
      });
    },
    blur(locator) {
      return driver.step("blur", action => {
        const node = action.find(locator);
        const host = tracked("blur");
        if (host.active() !== node) {
          throw new Error(`HtmlPlay.blur: ${locator.description} doesn't have focus`);
        }
        host.move(undefined);
        action.heard(true);
      });
    },
    fireElement(_element, locator, event, detail) {
      return driver.step("fireElement", action => {
        action.send(action.find(locator), event, {
          detail
        });
      });
    },
    drop(locator, payload) {
      const drop = defaults.drop(payload);
      return driver.step("drop", action => {
        const target = internal.ancestors(action.find(locator)).find(at => Object.hasOwn(at.handlers, "drop") && drop.accepts(at.eventOptions.drop));
        if (target === undefined) {
          throw drop.noTarget("HtmlPlay.drop", locator.description);
        }
        action.send(target, "drop", drop.payload);
      });
    },
    expect(locator) {
      return driver.expect(locator, {
        ...defaults.matchers,
        toBeFocused: (expected = true) => scene.single(node => {
          const active = tracked("expect").active();
          if (active === node === expected) return undefined;
          return active === undefined ? "nothing has focus" : active === node ? "it has focus" : `focus is on ${describe(active)}`;
        })
      });
    }
  };
};
const describe = node => {
  const path = internal.ancestors(node);
  const name = HtmlLocator.nameOf(path[path.length - 1], node);
  return `<${node.tag}>${name === "" ? "" : ` ${JSON.stringify(name)}`}`;
};
// A listener is added to `upstream` too, so the events a test fires there still arrive.
const documentKeys = (upstream, shared) => {
  const own = TestGlobalEvents.make();
  const document = shared ?? own;
  return {
    source: {
      listen: (target, event, options, listener) => {
        const offUpstream = upstream.listen(target, event, options, listener);
        const offOwn = own.listen(target, event, options, listener);
        return () => {
          offOwn();
          offUpstream();
        };
      }
    },
    down: (payload, atTarget) => {
      const phased = fireGlobal.documents.get(document);
      const result = globalEvents.observe(() => {
        if (phased !== undefined) phased("keydown", payload, atTarget);else {
          // Custom sources do not expose separate capture and bubble phases.
          const prevented = atTarget();
          document.fire("document", "keydown", {
            ...payload,
            defaultPrevented: prevented
          });
        }
      });
      return result.heard === false ? undefined : result.handled;
    }
  };
};
const htmlHost = base => {
  const plain = new WeakMap();
  return {
    ...base,
    setProp(node, name, value) {
      const element = node;
      if (base.controlled.has(name) && name !== "popoverOpen" && isCustomTag(element.tag)) {
        let values = plain.get(element);
        if (values === undefined) plain.set(element, values = new Map());
        if (values.has(name) && values.get(name) === value) return;
        values.set(name, value);
        base.setProp(node, name, value);
        controlled.want(element, name, undefined);
        return;
      }
      base.setProp(node, name, value);
    }
  };
};
/**
 * Mounts `component` on `TestHost` with `props`, settles, and returns an
 * HTML cursor over it. It takes what `Play.make` takes, and runs the same
 * end check when the scope closes.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (component, props) => start({
  component,
  props
}, make);
/**
 * Mounts a `Case` on `TestHost`, sends its messages, settles, and returns
 * an `HtmlPlay` cursor over it, as `Play.fromCase` does.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const fromCase = c => start(c, fromCase);
const Services = /*#__PURE__*/Context.Service("@effect/ui/html/testing/HtmlPlay/Services");
const start = (start, caller) => Play.custom({
  module: "HtmlPlay",
  caller,
  start,
  bubbles: event => !ownEvents.has(event),
  refuse: (element, step) => defaults.refusal(step, internal.ancestors(element)),
  steps: driver => Effect.map(Effect.service(Services), services => htmlSteps(driver, services)),
  around: Effect.fnUntraced(function* (run) {
    const {
      host
    } = yield* TestHost.TestHost;
    const keys = documentKeys(yield* HtmlSubscription.GlobalEvents, Option.getOrUndefined(yield* Effect.serviceOption(TestGlobalEvents.TestGlobalEvents)));
    const html = Option.getOrElse(yield* Effect.serviceOption(Html.Host), () => TestHtmlHost.make());
    const focus = controls.get(html);
    const provided = run.pipe(Effect.provideService(Services, {
      keys,
      focus
    }), Effect.provideService(Renderer.Renderer, {
      host: htmlHost(host)
    }), Effect.provideService(HtmlSubscription.GlobalEvents, keys.source), Effect.provideService(Html.Host, html));
    return yield* focus === undefined ? provided : provided.pipe(Effect.provideService(TestHtmlHost.TestHtmlHost, html));
  })
});
//# sourceMappingURL=HtmlPlay.js.map