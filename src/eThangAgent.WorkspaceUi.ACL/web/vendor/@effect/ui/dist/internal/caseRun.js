/** @internal */
import * as Effect from "effect/Effect";
import * as Layer from "effect/Layer";
const none = {
  hasSnapshot: false,
  init: () => undefined,
  restored: () => false,
  hold: () => undefined,
  attach: () => {},
  flushed: () => {},
  clear: () => {},
  detach: () => {}
};
/**
 * Discards the saved snapshot so a full reload replays messages from the
 * case's starting state, not the restored state. A supplied model replaces
 * init's result, including its Commands, events and sends.
 *
 * @internal
 */
export const session = (c, hot) => {
  hot?.clear();
  return c.model !== undefined ? {
    ...(hot ?? none),
    init: (inst, first) => inst.parent === undefined ? {
      model: c.model,
      commands: [],
      events: []
    } : hot?.init(inst, first)
  } : hot;
};
/**
 * Sends all messages in one synchronous pass so Command results arrive
 * after the list, even when a Command completes immediately.
 *
 * @internal
 */
export const mount = (c, mount) => {
  const messages = c.messages;
  const sent = messages === undefined ? mount : Effect.tap(mount, root => Effect.sync(() => {
    for (const message of messages) root.send(message);
  }));
  return c.layer === undefined ? sent : Effect.flatMap(Layer.build(c.layer), context => Effect.provide(sent, context));
};
//# sourceMappingURL=caseRun.js.map