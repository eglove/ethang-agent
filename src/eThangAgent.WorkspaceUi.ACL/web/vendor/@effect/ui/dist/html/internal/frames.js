import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
/** @internal */
export const AnimationFrames = /*#__PURE__*/Context.Reference("@effect/ui/html/HtmlSubscription/AnimationFrames", {
  defaultValue: () => still
});
const still = {
  now: () => 0,
  listen: () => () => {}
};
/** @internal */
export const nextFrame = /*#__PURE__*/AnimationFrames.use(source => Effect.callback(resume => {
  // The source may call back before `listen` returns `off`.
  let fired = false;
  let off = undefined;
  off = source.listen(() => {
    if (fired) return;
    fired = true;
    off?.();
    resume(Effect.void);
  });
  if (fired) off();
  return Effect.sync(off);
}));
export const frame = /*#__PURE__*/Symbol.for("@effect/ui/html/HtmlSubscription/animationFrame");
export const handlerOf = subscription => subscription[frame];
//# sourceMappingURL=frames.js.map