import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
/** @internal */
export const Images = /*#__PURE__*/Context.Reference("@effect/ui/html/HtmlImages/Images", {
  defaultValue: () => pending
});
const pending = {
  load: () => Effect.never
};
/** @internal */
export let loader;
/** @internal */
export const load = image => {
  loader = image;
};
//# sourceMappingURL=images.js.map