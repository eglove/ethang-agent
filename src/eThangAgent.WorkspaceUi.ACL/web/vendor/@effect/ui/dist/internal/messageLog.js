import * as Context from "effect/Context";
/** @internal */
export const noop = {
  enabled: false,
  record: () => {}
};
/** @internal */
export const MessageLog = /*#__PURE__*/Context.Reference("@effect/ui/MessageLog", {
  defaultValue: () => noop
});
const run = f => f();
/** @internal */
export const silent = {
  record: () => undefined,
  step: run,
  session: run,
  follow: () => run,
  apart: run,
  tree: () => {},
  numberOf: () => undefined
};
/** @internal */
export let recorder;
/** @internal */
export const load = make => {
  recorder = make;
};
//# sourceMappingURL=messageLog.js.map