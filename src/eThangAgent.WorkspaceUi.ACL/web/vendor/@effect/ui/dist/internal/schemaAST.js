/**
 * `effect/SchemaAST` functions that `effect` exports at runtime but marks
 * `@internal`, so its published declarations leave them out. This module
 * gives them their types back.
 *
 * @internal
 */
import * as SchemaAST from "effect/SchemaAST";
const internals = SchemaAST;
/** @internal */
export const replaceEncoding = internals.replaceEncoding;
/** @internal */
export const replaceContextLastLink = internals.replaceContextLastLink;
/** @internal */
export const mapLink = internals.mapLink;
/** @internal */
export const getIndexSignatureKeys = internals.getIndexSignatureKeys;
/**
 * Rebuilds a node's children with `f`, for the nodes that have children.
 *
 * @internal
 */
export const recur = (ast, f) => "recur" in ast ? ast.recur(f) : ast;
//# sourceMappingURL=schemaAST.js.map