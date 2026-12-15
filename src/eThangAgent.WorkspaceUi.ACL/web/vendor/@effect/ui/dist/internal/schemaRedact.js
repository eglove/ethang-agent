/**
 * The redacting walk shared by the message log and the query's log keys, and
 * the check that keeps a `Schema.Redacted` out of serialised state.
 *
 * @internal
 */
import { memoize } from "effect/Function";
import * as Schema from "effect/Schema";
import * as SchemaAST from "effect/SchemaAST";
import * as SchemaGetter from "effect/SchemaGetter";
import * as AST from "./schemaAST.js";
const isRedactedAST = ast => ast._tag === "Declaration" && ast.annotations?.representation?.id === "effect/schema/Redacted";
const redactedLink = /*#__PURE__*/Schema.link()(/*#__PURE__*/Schema.Struct({
  "~redacted": /*#__PURE__*/Schema.Literal(true)
}), {
  decode: /*#__PURE__*/SchemaGetter.forbidden(() => "a redacted value was sent as a placeholder and can't be decoded"),
  encode: /*#__PURE__*/SchemaGetter.transform(() => ({
    "~redacted": true
  }))
});
/**
 * Replaces every `Schema.Redacted` node's encoding with a placeholder, including
 * fields, elements, union members, declaration type parameters, suspended schemas
 * and transformations' encoded sides. Replacing the node's own codec prevents
 * `RedactedFromValue` from unwrapping its value. Declaration type parameters
 * (such as those of `Option` and `ReadonlyMap`) encode contents before the
 * declaration's derived JSON codec runs, so they must also be redacted.
 *
 * Suspended nodes are rebuilt lazily, even when their bodies contain no
 * `Schema.Redacted`. Use `holdsRedacted` for a presence check.
 *
 * @internal
 */
export const redactAST = /*#__PURE__*/memoize(ast => {
  if (isRedactedAST(ast)) {
    const out = AST.replaceEncoding(ast, [redactedLink]);
    return ast.context === undefined ? out : AST.replaceContextLastLink(out, ast.context);
  }
  if (ast.encoding !== undefined) {
    const body = AST.replaceEncoding(ast, undefined);
    const redactedBody = redactAST(body);
    const encoding = SchemaAST.mapOrSame(ast.encoding, link => AST.mapLink(link, redactAST));
    return redactedBody === body && encoding === ast.encoding ? ast : AST.replaceEncoding(redactedBody, encoding);
  }
  return AST.recur(ast, redactAST);
});
/**
 * Whether `ast` declares a `Schema.Redacted` anywhere, as `redactAST` finds
 * one. The check is on the Schema, not on a value.
 *
 * @internal
 */
export const holdsRedacted = /*#__PURE__*/memoize(ast => {
  const seen = new Set();
  const visit = node => {
    if (seen.has(node)) return false;
    seen.add(node);
    if (isRedactedAST(node)) return true;
    if (node.encoding?.some(link => visit(link.to))) return true;
    switch (node._tag) {
      case "Objects":
        return node.propertySignatures.some(property => visit(property.type)) || node.indexSignatures.some(index => visit(index.parameter) || visit(index.type));
      case "Arrays":
        return node.elements.some(visit) || node.rest.some(visit);
      case "Union":
        return node.types.some(visit);
      case "Suspend":
        return visit(node.thunk());
      case "Declaration":
        return node.typeParameters.some(visit);
      default:
        return false;
    }
  };
  return visit(ast);
});
//# sourceMappingURL=schemaRedact.js.map