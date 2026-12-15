import { Clock } from "../../Clock.js";
import * as Context from "../../Context.js";
import * as Effect from "../../Effect.js";
import * as Latch from "../../Latch.js";
import * as Layer from "../../Layer.js";
/**
 * @internal
 */
export class EntityReaper extends /*#__PURE__*/Context.Service()("effect/cluster/EntityReaper", {
  make: /*#__PURE__*/Effect.gen(function* () {
    let currentResolution = 30_000;
    const registered = [];
    const latch = Latch.makeUnsafe();
    const register = options => Effect.sync(() => {
      currentResolution = Math.max(Math.min(currentResolution, options.maxIdleTime), 5000);
      registered.push(options);
    });
    const clock = yield* Clock;
    yield* Effect.gen(function* () {
      while (true) {
        yield* latch.await;
        yield* Effect.sleep(currentResolution);
        const now = clock.currentTimeMillisUnsafe();
        for (const {
          entities,
          maxIdleTime,
          servers
        } of registered) {
          for (const state of servers.values()) {
            if (!isIdle(state, now, maxIdleTime)) continue;
            // Recheck when the entry is detached, as a request may have arrived since.
            yield* Effect.forkChild(entities.removeIgnore(state.address, current => current === state && isIdle(state, clock.currentTimeMillisUnsafe(), maxIdleTime)));
          }
        }
        // Check and close without yielding to avoid losing an activation's wakeup.
        if (registered.every(({
          servers
        }) => servers.size === 0)) latch.closeUnsafe();
      }
    }).pipe(Effect.forkScoped);
    return {
      register,
      wakeUnsafe: () => latch.openUnsafe()
    };
  })
}) {
  static layer = /*#__PURE__*/Layer.effect(this)(this.make);
}
const isIdle = (state, now, maxIdleTime) => state.keepAliveRequestId === undefined && state.activeRequests.size === 0 && now - state.lastActiveCheck >= maxIdleTime;
//# sourceMappingURL=entityReaper.js.map