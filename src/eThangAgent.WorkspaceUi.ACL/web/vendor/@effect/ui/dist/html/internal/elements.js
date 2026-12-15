/** Shared HTML element rules for the browser host and server serializer. */
/** @internal */
export const svgTags = ["svg", "g", "path", "circle", "ellipse", "line", "polyline", "polygon", "rect", "text", "tspan", "textPath", "defs", "use", "symbol", "clipPath", "mask", "pattern", "marker", "linearGradient", "radialGradient", "stop", "filter", "image", "foreignObject"];
/** @internal */
export const svgTagSet = /*#__PURE__*/new Set(svgTags);
/** @internal */
export const isCustomTag = tag => tag.includes("-");
export { attributeName } from "../../internal/attributeName.js";
//# sourceMappingURL=elements.js.map