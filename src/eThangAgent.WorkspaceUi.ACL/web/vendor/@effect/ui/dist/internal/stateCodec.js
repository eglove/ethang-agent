import * as Effect from "effect/Effect";
import * as Schema from "effect/Schema";
import * as SchemaIssue from "effect/SchemaIssue";
import * as SchemaParser from "effect/SchemaParser";
import * as queryCore from "./queryCore.js";
import { holdsRedacted } from "./schemaRedact.js";
import { noReports, reportsSchemaOf } from "./shared.js";
const jsonCodecs = /*#__PURE__*/new WeakMap();
// A Schema with no JSON form, such as one with a symbol key, throws when its
// codec is built, which a suspended Schema defers until it parses that value.
const forbid = defect => Effect.fail(new SchemaIssue.Forbidden({
  message: String(defect)
}));
/** @internal */
export const jsonCodecOf = schema => {
  let found = jsonCodecs.get(schema);
  if (found === undefined) {
    let codec;
    const json = () => codec ??= Schema.toCodecJson(schema);
    const guarded = make => {
      let parse;
      return input => Effect.catchDefect(Effect.suspend(() => (parse ??= make())(input)), forbid);
    };
    found = {
      encode: guarded(() => SchemaParser.encodeUnknownEffect(json())),
      decode: guarded(() => SchemaParser.decodeUnknownEffect(json()))
    };
    jsonCodecs.set(schema, found);
  }
  return found;
};
const stateCodecs = /*#__PURE__*/new WeakMap();
/** @internal */
export const redactedIssue = /*#__PURE__*/new SchemaIssue.Forbidden({
  message: "the Schema holds a Schema.Redacted"
});
const failRedacted = /*#__PURE__*/Effect.fail(redactedIssue);
const redactedState = {
  redacted: true,
  encode: () => failRedacted,
  decode: () => failRedacted
};
/** @internal */
export const stateCodecOf = component => {
  let found = stateCodecs.get(component);
  if (found === undefined) {
    const schema = component.model;
    const bound = queryCore.boundOf(component);
    if (holdsRedacted(schema.ast) || bound !== undefined && holdsRedacted(bound.schema.ast)) {
      found = redactedState;
    } else if (bound === undefined) {
      const codec = jsonCodecOf(schema);
      found = {
        redacted: false,
        encode: model => codec.encode(model),
        decode: encoded => Effect.mapEager(codec.decode(encoded), model => ({
          model,
          results: undefined
        }))
      };
    } else {
      const codec = jsonCodecOf(Schema.Struct({
        model: schema,
        queries: bound.schema
      }));
      found = {
        redacted: false,
        encode: (model, results) => codec.encode({
          model,
          queries: results ?? bound.empty
        }),
        decode: encoded => Effect.mapEager(codec.decode(encoded), state => ({
          model: state.model,
          results: state.queries
        }))
      };
    }
    stateCodecs.set(component, found);
  }
  return found;
};
/** @internal */
export const forgetStateCodec = component => {
  stateCodecs.delete(component);
};
/** @internal */
export const encodeJson = (schema, value) => holdsRedacted(schema.ast) ? failRedacted : jsonCodecOf(schema).encode(value);
/** @internal */
export const encodePage = (component, model, results, collected) => {
  const state = stateCodecOf(component).encode(model, results);
  // No reports is where an owner starts on the client anyway.
  if (collected === undefined || collected.length === 0 || component.definition.collects === undefined) return Effect.mapEager(state, state => ({
    state,
    reported: undefined
  }));
  const reported = encodeJson(reportsSchemaOf(component.definition), collected);
  return Effect.flatMapEager(state, state => Effect.mapEager(reported, reported => ({
    state,
    reported
  })));
};
/** @internal */
export const decodePage = (component, state, reported) => {
  const decoded = stateCodecOf(component).decode(state);
  if (component.definition.collects === undefined) return decoded;
  const collected = reported === undefined ? Effect.succeed(noReports) : jsonCodecOf(reportsSchemaOf(component.definition)).decode(reported);
  return Effect.flatMapEager(decoded, decoded => Effect.mapEager(collected, collected => ({
    ...decoded,
    collected: collected
  })));
};
//# sourceMappingURL=stateCodec.js.map