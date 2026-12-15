import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
/** @internal */
export const Files = /*#__PURE__*/Context.Reference("@effect/ui/html/HtmlFiles/Files", {
  defaultValue: () => fallback
});
const fallback = {
  pick: () => Effect.never,
  download: () => Effect.void
};
/** @internal */
export let browser;
/** @internal */
export const load = files => {
  browser = files;
};
//# sourceMappingURL=files.js.map