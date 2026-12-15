/**
 * The checks `Story.check` and `Story.explore` run after each step.
 *
 * @internal
 */
import * as Schema from "effect/Schema";
import { keyOf } from "./shared.js";
import * as engine from "./story.js";
/** @internal */
export const make = (component, options) => {
  const updates = [];
  const {
    transition
  } = options;
  return {
    // Another story started during a step runs its own component, so it isn't recorded.
    component: transition === undefined ? component
    // Defined, not assigned: assignment can't shadow a frozen component's `update`.
    : Object.create(component, {
      update: {
        value: (model, message, ...rest) => {
          const next = component.update(model, message, ...rest);
          updates.push({
            before: model,
            message,
            after: next.model
          });
          return next;
        }
      }
    }),
    updates,
    isModel: Schema.is(component.model),
    isEvent: Schema.is(component.events),
    transition,
    invariant: options.invariant
  };
};
const messageOf = error => error instanceof Error ? error.message : String(error);
const run = (name, f) => {
  try {
    return f() === false ? `the ${name} returned false` : undefined;
  } catch (error) {
    return `the ${name} threw: ${messageOf(error)}`;
  }
};
/**
 * Runs `f`, then checks the Model's Schema, `transition`, `invariant`, events and sends (adding
 * their acknowledgements to `lines`), then `after`. The invariant runs before acknowledging so it
 * can inspect events and sends.
 *
 * @internal
 */
export const step = (rules, story, f, record, lines, after) => {
  rules.updates.length = 0;
  try {
    f();
    const problem = check(rules, story, record, lines);
    if (problem !== undefined) return problem;
    const reason = after?.();
    return reason === undefined ? undefined : {
      reason
    };
  } catch (error) {
    return {
      reason: `the step threw: ${messageOf(error)}`
    };
  }
};
/**
 * The end of a report: the failing `update` call, if any, the Model and what's pending.
 *
 * @internal
 */
export const describe = (problem, state) => [...(problem.detail ?? []), `model: ${engine.show(state.component.model, state.model)}`, `pending: ${engine.describePending(state.pending)}`].join("\n  ");
const check = (rules, story, record, lines) => {
  const state = story.state;
  const component = state.component;
  if (!rules.isModel(state.model)) {
    return {
      reason: "the Model doesn't satisfy its Schema"
    };
  }
  const {
    invariant,
    transition
  } = rules;
  if (transition !== undefined) {
    for (const update of rules.updates) {
      const reason = run("transition rule", () => transition(update));
      if (reason !== undefined) {
        return {
          reason,
          detail: [`update: ${engine.show(component.message, update.message)}`, `  before: ${engine.show(component.model, update.before)}`, `  after: ${engine.show(component.model, update.after)}`]
        };
      }
    }
  }
  if (invariant !== undefined) {
    const reason = run("invariant", () => invariant(record()));
    if (reason !== undefined) return {
      reason
    };
  }
  const events = component.events;
  for (const event of state.emitted) {
    if (!rules.isEvent(event)) {
      return {
        reason: `the event ${engine.show(events, event)} doesn't satisfy the events Schema`
      };
    }
  }
  if (state.emitted.length > 0) {
    lines.push(`.emitted(${state.emitted.map(event => engine.show(events, event)).join(", ")})`);
    story.emitted(...state.emitted);
  }
  for (const send of state.sent) {
    const receives = send.owner.receives;
    const shown = engine.show(receives, send.message);
    if (!Schema.is(receives)(send.message)) {
      return {
        reason: `the send ${shown} doesn't satisfy the receives Schema of ${keyOf(send.owner).name}`
      };
    }
    lines.push(`.sent(${keyOf(send.owner).name}, ${shown})`);
    story.sent(send.owner, send.message);
  }
  return undefined;
};
//# sourceMappingURL=storyRules.js.map