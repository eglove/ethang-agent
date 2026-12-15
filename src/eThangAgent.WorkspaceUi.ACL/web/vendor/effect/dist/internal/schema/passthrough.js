import * as Schema from "../../Schema.js";
import * as SchemaGetter from "../../SchemaGetter.js";
/** @internal */
export const passthroughLink = /*#__PURE__*/Schema.link()(Schema.Any, {
  decode: /*#__PURE__*/SchemaGetter.passthrough(),
  encode: /*#__PURE__*/SchemaGetter.passthrough()
});
//# sourceMappingURL=passthrough.js.map