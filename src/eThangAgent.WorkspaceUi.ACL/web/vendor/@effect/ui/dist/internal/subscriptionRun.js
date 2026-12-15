import * as Cause from "effect/Cause";
import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
import * as Exit from "effect/Exit";
import * as Fiber from "effect/Fiber";
import * as Scope from "effect/Scope";
import * as Stream from "effect/Stream";
import { going, hold } from "./closing.js";
import { follow, fork, servicesOf } from "./fork.js";
import * as Kernel from "./kernel.js";
import * as services from "./services.js";
import { duplicateKey } from "./subscriptions.js";
const drawn = inst => {
  for (let at = inst; at.parent !== undefined; at = at.parent) {
    if (at.parent.kept?.drawn(at) === false) return false;
  }
  return true;
};
const runningOf = /*#__PURE__*/new WeakMap();
const stop = running => {
  running.attached?.close();
  running.fiber?.interruptUnsafe(Fiber.getCurrent()?.id);
};
/** @internal */
export const sync = inst => {
  if (inst.closed || inst.tree.host.inert) return;
  const server = inst.tree.host.server;
  if (server !== undefined && (inst.parent !== undefined || checked.has(inst.tree))) return;
  let wanted;
  try {
    wanted = inst.component.subscriptions(inst.model, inst.props, inst.results);
  } catch (error) {
    if (server !== undefined) throw error;
    return Kernel.fail(inst, "subscription", Cause.die(error));
  }
  const byKey = new Map();
  let declaration;
  for (const subscription of wanted) {
    const declared = subscription[services.prefetch];
    if (declared !== undefined) {
      if (declaration !== undefined) {
        return Kernel.fail(inst, "subscription", Cause.die(new Error(`${inst.path}: subscriptions returned Router.prefetch twice. An instance declares its routes' reads in one map.`)), undefined, undefined, "@effect/ui/Router/prefetch");
      }
      declaration = declared;
      continue;
    }
    if (byKey.has(subscription.key)) {
      return Kernel.fail(inst, "subscription", Cause.die(duplicateKey(inst.path, subscription.key)), undefined, undefined, subscription.key);
    }
    byKey.set(subscription.key, subscription);
  }
  if (server !== undefined) return checkOnServer(inst, server, byKey);
  Context.get(servicesOf(inst.env), services.CurrentRoot)()?.declare?.(inst, declaration);
  let subscriptions = runningOf.get(inst);
  if (subscriptions === undefined) {
    if (byKey.size === 0) return;
    const made = subscriptions = new Map();
    runningOf.set(inst, made);
    (inst.closers ??= []).push(() => {
      const waits = [];
      stopAll(made, waits);
      hold(inst, waits);
    });
    (inst.swaps ??= []).push(waits => {
      for (const [key, running] of made) {
        inst.tree.log?.(inst, {
          _tag: "SubscriptionStopped",
          key,
          name: running.name,
          deps: running.deps
        });
      }
      stopAll(made, waits);
    });
  }
  const log = inst.tree.log;
  for (const [key, running] of subscriptions) {
    if (byKey.has(key)) continue;
    subscriptions.delete(key);
    log?.(inst, {
      _tag: "SubscriptionStopped",
      key,
      name: running.name,
      deps: running.deps
    });
    stop(running);
    if (running.fiber !== undefined && going(running.fiber)) {
      hold(inst, [running.fiber]);
    }
  }
  for (const [key, subscription] of byKey) {
    const existing = subscriptions.get(key);
    if (existing !== undefined) {
      existing.latest = subscription;
      existing.attached?.update?.(subscription);
      continue;
    }
    const {
      deps,
      name
    } = subscription;
    const running = {
      name,
      deps,
      latest: subscription,
      fiber: undefined,
      attached: undefined
    };
    subscriptions.set(key, running);
    log?.(inst, {
      _tag: "SubscriptionStarted",
      key,
      name,
      deps
    });
    start(inst, subscriptions, key, running);
  }
};
const checked = /*#__PURE__*/new WeakSet();
const checkOnServer = (inst, server, byKey) => {
  checked.add(inst.tree);
  for (const subscription of byKey.values()) {
    const hook = subscription[services.onServer];
    if (hook === undefined) continue;
    const env = inst.env;
    const run = () => env.ctx !== undefined && hook(env.ctx, server.report);
    if (env.cause === undefined && env.ctx === undefined) env.waiting.push(run);else run();
  }
};
const stopAll = (made, waits) => {
  for (const running of made.values()) {
    stop(running);
    if (running.fiber !== undefined && going(running.fiber)) {
      waits.push(running.fiber);
    }
  }
  made.clear();
};
const start = (inst, subscriptions, key, running) => {
  const current = () => !inst.closed && subscriptions.get(key) === running;
  const again = () => start(inst, subscriptions, key, running);
  if (!current() || inst.hold?.(again)) return;
  const env = inst.env;
  let ctx = env.ctx;
  if (ctx === undefined) {
    if (env.cause === undefined) {
      env.waiting.push(() => env.ctx !== undefined && again());
      return;
    }
    ctx = inst.hold === undefined ? servicesOf(env) : undefined;
    if (ctx === undefined) return;
  }
  const tree = inst.tree;
  const subscription = running.latest;
  const source = {
    _tag: "Subscription",
    key,
    name: running.name,
    deps: running.deps
  };
  const scope = Scope.makeUnsafe("sequential");
  const context = Context.add(ctx, Scope.Scope, scope);
  const enter = f => follow(tree)(() => {
    Kernel.renderAbove(inst);
    if (current()) f(running.latest);
  });
  const deliver = (message, accepted) => enter(() => {
    accepted?.();
    Kernel.send(inst, message, source);
  });
  const failed = cause => follow(tree)(() => Kernel.fail(inst, "subscription", cause, undefined, undefined, key));
  const attached = subscription[services.direct]?.(context, (message, accepted) => {
    if (current()) deliver(message, accepted);
  }, cause => {
    if (current()) failed(cause);
  }, enter, () => drawn(inst));
  running.attached = attached;
  const fiber = fork(tree, context, Effect.onExit(attached !== undefined ? attached.initial : Stream.runForEach(subscription.stream, message => Effect.sync(() => deliver(message))), exit => Scope.close(scope, exit)));
  running.fiber = fiber;
  fiber.addObserver(exit => {
    if (Exit.isFailure(exit) && !Cause.hasInterruptsOnly(exit.cause) && current()) failed(exit.cause);
  });
};
//# sourceMappingURL=subscriptionRun.js.map