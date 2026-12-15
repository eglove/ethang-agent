import * as Context from "effect/Context";
/** @internal */
export const MediaQueries = /*#__PURE__*/Context.Reference("@effect/ui/html/HtmlSubscription/MediaQueries", {
  defaultValue: () => silent
});
/** @internal */
export const silent = {
  matches: () => undefined,
  listen: () => () => {}
};
/** @internal */
export const mediaQuery = /*#__PURE__*/Symbol.for("@effect/ui/html/HtmlSubscription/mediaQuery");
/** @internal */
export const listenerOf = subscription => subscription[mediaQuery];
//# sourceMappingURL=mediaQueries.js.map