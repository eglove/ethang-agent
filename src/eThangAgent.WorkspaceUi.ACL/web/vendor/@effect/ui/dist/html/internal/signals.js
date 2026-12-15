/** @internal */
export const visibility = /*#__PURE__*/Symbol.for("@effect/ui/html/HtmlSubscription/visibility");
/** @internal */
export const connectivity = /*#__PURE__*/Symbol.for("@effect/ui/html/HtmlSubscription/connectivity");
/** @internal */
export const visibilityHandlerOf = subscription => subscription[visibility];
/** @internal */
export const connectivityHandlerOf = subscription => subscription[connectivity];
//# sourceMappingURL=signals.js.map