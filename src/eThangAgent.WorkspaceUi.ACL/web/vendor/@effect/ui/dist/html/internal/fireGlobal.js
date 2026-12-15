/**
 * How the test tools deliver a document or window event: `HtmlScene`'s
 * `fireDocument`, `fireCustomEvent` and `fireWindow`, and
 * `TestGlobalEvents`' `fire` and `fireCustomEvent`.
 *
 * @internal
 */
import * as scene from "../../internal/scene.js";
import * as defaults from "./defaults.js";
const key = /*#__PURE__*/defaults.keyPayload("", undefined);
const pointerEvents = /*#__PURE__*/new Set(["click", "pointerup", "pointercancel"]);
/**
 * Fires `event` at the capture listeners, then at the bubble ones, and
 * returns whether one cancelled the default.
 *
 * `listening` is asked for a phase's listeners as the phase starts, as a
 * browser reads them, so a bubble listener the capture phase added hears the
 * event. Each gets `given` over a key's or a pointer's defaults and a
 * `timeStamp` of `0`, with `defaultPrevented` true when given so or once an
 * earlier listener cancelled.
 *
 * @internal
 */
export const fire = (event, given, listening) => {
  const defaults = event === "keydown" || event === "keyup" ? key : event === "mousedown" || event === "mouseup" ? scene.mouse : pointerEvents.has(event) ? scene.pointer : undefined;
  const prevented = given?.defaultPrevented === true;
  let cancelled = false;
  const preventDefault = () => {
    cancelled = true;
  };
  for (const capture of [true, false]) {
    for (const listener of listening(capture)) {
      listener({
        modal: false,
        ...defaults,
        timeStamp: 0,
        ...given,
        defaultPrevented: prevented || cancelled
      }, preventDefault);
    }
  }
  return cancelled;
};
/**
 * Maps each `TestGlobalEvents` source to its phased dispatcher.
 * `atTarget` runs between capture and bubble listeners and returns whether
 * the target cancelled the default.
 *
 * @internal
 */
export const documents = /*#__PURE__*/new WeakMap();
export const custom = given => ({
  ...given,
  detail: given?.detail ?? null
});
//# sourceMappingURL=fireGlobal.js.map