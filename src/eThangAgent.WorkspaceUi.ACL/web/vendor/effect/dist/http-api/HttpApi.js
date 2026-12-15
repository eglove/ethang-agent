import * as Context from "../Context.js";
import * as HttpMethod from "../http/HttpMethod.js";
import * as InternalRecord from "../internal/record.js";
import { pipeArguments } from "../Pipeable.js";
import * as Predicate from "../Predicate.js";
import * as Record from "../Record.js";
import * as RegExp_ from "../RegExp.js";
import * as HttpApiEndpoint from "./HttpApiEndpoint.js";
import * as HttpApiSchema from "./HttpApiSchema.js";
import { getRedactedKeys } from "./internal/redactedKeys.js";
const TypeId = "~effect/http-api/HttpApi";
/**
 * Returns `true` when a value is an `HttpApi`.
 *
 * @stability unstable
 * @category guards
 * @since 4.0.0
 */
export const isHttpApi = u => Predicate.hasProperty(u, TypeId);
const Proto = {
  [TypeId]: TypeId,
  pipe() {
    return pipeArguments(this, arguments);
  },
  add(...toAdd) {
    const groups = {
      ...this.groups
    };
    for (const group of toAdd) {
      InternalRecord.assignProperty(groups, group.identifier, group);
    }
    return makeProto({
      ...optionsFromApi(this),
      groups
    });
  },
  addHttpApi(api) {
    const newGroups = {
      ...this.groups
    };
    for (const key of Object.keys(api.groups)) {
      const group = api.groups[key];
      InternalRecord.assignProperty(newGroups, key, group.annotateMerge(Context.merge(api.annotations, group.annotations)));
    }
    return makeProto({
      ...optionsFromApi(this),
      groups: newGroups
    });
  },
  prefix(prefix) {
    return makeProto({
      ...optionsFromApi(this),
      groups: Record.map(this.groups, group => group.prefix(prefix))
    });
  },
  middleware(tag) {
    return makeProto({
      ...optionsFromApi(this),
      groups: Record.map(this.groups, group => group.middleware(tag))
    });
  },
  annotate(key, value) {
    return makeProto({
      ...optionsFromApi(this),
      annotations: Context.add(this.annotations, key, value)
    });
  },
  annotateMerge(annotations) {
    return makeProto({
      ...optionsFromApi(this),
      annotations: Context.merge(this.annotations, annotations)
    });
  }
};
const optionsFromApi = api => ({
  identifier: api.identifier,
  groups: api.groups,
  annotations: api.annotations
});
const makeProto = options => {
  function HttpApi() {}
  Object.setPrototypeOf(HttpApi, Proto);
  return Object.assign(HttpApi, options);
};
/**
 * Creates an empty `HttpApi` with the supplied identifier.
 *
 * **When to use**
 *
 * Use when you need to start defining an HTTP API, add groups with `add` or
 * `addHttpApi`, provide endpoint implementations with `HttpApiBuilder.group`,
 * and register the API with `HttpApiBuilder.layer`.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = identifier => makeProto({
  identifier,
  groups: {},
  annotations: Context.empty()
});
/**
 * Describes the groups and endpoints in an `HttpApi`.
 *
 * **Details**
 *
 * The callbacks receive each group or endpoint with merged annotations, endpoint
 * middleware, and response schemas grouped by HTTP status.
 *
 * @stability unstable
 * @category reflection
 * @since 4.0.0
 */
export const reflect = (self, options) => {
  const groups = Object.values(self.groups);
  for (const group of groups) {
    const groupAnnotations = Context.merge(self.annotations, group.annotations);
    options.onGroup({
      group,
      mergedAnnotations: groupAnnotations
    });
    const endpoints = Object.values(group.endpoints);
    for (const endpoint of endpoints) {
      if (options.predicate && !options.predicate({
        endpoint,
        group
      })) continue;
      options.onEndpoint({
        group,
        endpoint,
        middleware: endpoint.middlewares,
        mergedAnnotations: Context.merge(groupAnnotations, endpoint.annotations),
        successes: extractResponseContent(HttpApiEndpoint.getSuccessSchemas(endpoint), HttpApiSchema.getStatusSuccessSchema),
        errors: extractResponseContent(HttpApiEndpoint.getErrorSchemas(endpoint), HttpApiSchema.getStatusErrorSchema)
      });
    }
  }
};
// -------------------------------------------------------------------------------------
const extractResponseContent = (schemas, getStatus) => {
  const map = new Map();
  schemas.forEach(add);
  return map;
  function add(schema) {
    const body = HttpApiSchema.isWithHeaders(schema) ? schema.schema : schema;
    if (HttpApiSchema.isStreamSchema(body) || HttpApiSchema.isUpgrade(body)) return;
    const status = getStatus(schema);
    const schemas = map.get(status);
    if (schemas === undefined) {
      map.set(status, [schema]);
    } else {
      schemas.push(schema);
    }
  }
};
/**
 * Adds additional schemas to components/schemas.
 * The provided schemas must have a `identifier` annotation.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class AdditionalSchemas extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/AdditionalSchemas") {}
/**
 * Schema parse options for server and client codecs, set on an API, group, or
 * endpoint.
 *
 * **Details**
 *
 * Each codec slot has its own annotation:
 *
 * - `ParamsParseOptions` for path params
 * - `QueryParseOptions` for the query string
 * - `HeadersParseOptions` for request headers and `WithHeaders` response headers
 * - `PayloadParseOptions` for request bodies
 * - `SuccessParseOptions` for success bodies
 * - `ErrorParseOptions` for error bodies
 *
 * A slot annotation at any level takes precedence over `ParseOptions` at any
 * level. If neither is set, Schema defaults apply. Options are replaced, not
 * merged. For the same annotation, endpoint overrides group, which overrides
 * API. Annotate the API before passing it to `HttpApiBuilder.group` or
 * `HttpApiBuilder.endpoint`.
 *
 * **Gotchas**
 *
 * Header codecs receive all HTTP headers, including undeclared transport
 * headers such as `content-type`, `content-length`, `host`, `user-agent` and
 * proxy headers. Without `HeadersParseOptions`, headers use `ParseOptions`, so
 * `onExcessProperty: "error"` rejects real requests and `WithHeaders` responses
 * with transport headers.
 *
 * Set `HeadersParseOptions` to `{}` at the API level to use Schema defaults for
 * headers, even if an endpoint sets `ParseOptions`.
 *
 * **Example** (Strict bodies with default header parsing)
 *
 * ```ts import.meta.vitest
 * import { Schema } from "effect"
 * import { HttpApi, HttpApiEndpoint, HttpApiGroup } from "effect/http-api"
 *
 * const api = HttpApi.make("Api")
 *   .add(
 *     HttpApiGroup.make("users").add(
 *       HttpApiEndpoint.post("create", "/users", {
 *         headers: { "x-api-key": Schema.String },
 *         payload: { name: Schema.String }
 *       })
 *     )
 *   )
 *   .annotate(HttpApi.ParseOptions, { onExcessProperty: "error" })
 *   .annotate(HttpApi.HeadersParseOptions, {})
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class ParseOptions extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/ParseOptions") {}
/**
 * Schema parse options for path params: server decoding, client encoding, and
 * `HttpApiClient.urlBuilder`. Falls back to `ParseOptions` when unset.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class ParamsParseOptions extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/ParamsParseOptions") {}
/**
 * Schema parse options for the query string: server decoding, client encoding,
 * and `HttpApiClient.urlBuilder`. Falls back to `ParseOptions` when unset.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class QueryParseOptions extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/QueryParseOptions") {}
/**
 * Schema parse options for request headers and the headers of `WithHeaders`
 * responses: server decoding/encoding and client encoding/decoding, including
 * buffered and streamed responses. Falls back to `ParseOptions` when unset.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class HeadersParseOptions extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/HeadersParseOptions") {}
/**
 * Schema parse options for request bodies, including multipart payloads:
 * server decoding and client encoding. Falls back to `ParseOptions` when unset.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class PayloadParseOptions extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/PayloadParseOptions") {}
/**
 * Schema parse options for success bodies, including streams, SSE events, and
 * the body of `WithHeaders` responses: server encoding and client decoding. Falls back to `ParseOptions` when unset.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class SuccessParseOptions extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/SuccessParseOptions") {}
/**
 * Schema parse options for error bodies: server encoding and client decoding. Falls back to `ParseOptions` when unset.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class ErrorParseOptions extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/ErrorParseOptions") {}
/**
 * Declares query parameters, headers and path params whose values are only
 * sometimes secret, so they are redacted in spans without being modelled as
 * `Redacted`.
 *
 * **Details**
 *
 * Names are wire names after encoding, matched like `Headers.isRedactedName`:
 * strings case-insensitively, regular expressions by test. A string query name
 * also matches the bracketed keys of a nested parameter, such as
 * `buildargs[NPM_TOKEN]` for `buildargs`. For the endpoint's client request and
 * server span, they extend `UrlParams.CurrentRedactedNames` and
 * `Headers.CurrentRedactedNames`. Names from the API, its groups and its
 * endpoints are combined. Values sent and decoded are unchanged.
 *
 * `params` are path param names, matched exactly. On the server they become
 * the route's `redactedParams`, so the server span and the
 * `HttpMiddleware.logger` entry record the path with those values replaced by
 * `REDACTED`. See `HttpRouter.route` for the requests this does not cover.
 *
 * **Gotchas**
 *
 * - `addHttpApi` copies the added API's annotations onto its groups like any
 *   other annotation, so a group's own `RedactedNames` replaces them. Repeat
 *   the names on the group to keep both.
 * - Only URL and header attributes use these names. `user_agent.original` and
 *   the messages of span errors are recorded as is.
 * - `params` apply to client spans and error messages as well as server spans
 *   and `HttpMiddleware.logger` entries.
 * - `HttpApiBuilder.endpoint` returns a handler without a route, so set
 *   `redactedParams` on the route it is mounted with.
 *
 * **Example** (Redacting Docker build arguments)
 *
 * ```ts
 * import { Schema } from "effect"
 * import { HttpApi, HttpApiEndpoint } from "effect/http-api"
 *
 * const Build = HttpApiEndpoint.post("build", "/build", {
 *   query: { buildargs: Schema.optional(Schema.Record(Schema.String, Schema.String)) },
 *   headers: { "x-registry-config": Schema.optional(Schema.String) }
 * }).annotate(HttpApi.RedactedNames, {
 *   query: ["buildargs"],
 *   headers: ["x-registry-config"]
 * })
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class RedactedNames extends /*#__PURE__*/Context.Service()("effect/http-api/HttpApi/RedactedNames") {}
/**
 * @internal
 */
export const getSlotParseOptions = annotations => {
  const fallback = Context.getOrUndefined(annotations, ParseOptions);
  return {
    params: Context.getOrUndefined(annotations, ParamsParseOptions) ?? fallback,
    query: Context.getOrUndefined(annotations, QueryParseOptions) ?? fallback,
    headers: Context.getOrUndefined(annotations, HeadersParseOptions) ?? fallback,
    payload: Context.getOrUndefined(annotations, PayloadParseOptions) ?? fallback,
    success: Context.getOrUndefined(annotations, SuccessParseOptions) ?? fallback,
    error: Context.getOrUndefined(annotations, ErrorParseOptions) ?? fallback
  };
};
/**
 * Combines the `RedactedNames` of an API, group and endpoint. A string query
 * name also matches the bracketed keys of a nested parameter.
 *
 * @internal
 */
export const getEndpointRedactedNames = (api, group, endpoint) => {
  const query = [];
  const headers = [];
  const addQuery = name => {
    query.push(name);
    if (typeof name === "string") query.push(new RegExp(`^${RegExp_.escape(name)}\\[`, "i"));
  };
  for (const annotations of [api.annotations, group.annotations, endpoint.annotations]) {
    const options = Context.getOrUndefined(annotations, RedactedNames);
    if (options === undefined) continue;
    options.query?.forEach(addQuery);
    if (options.headers !== undefined) headers.push(...options.headers);
  }
  // Fields whose schema holds a `Redacted` are redacted without being listed.
  // Payloads of methods without a body are sent as query parameters.
  const querySchemas = HttpMethod.hasBody(endpoint.method) ? [endpoint.query] : [endpoint.query, ...HttpApiEndpoint.getPayloadSchemas(endpoint)];
  for (const schema of querySchemas) (getRedactedKeys(schema) ?? redactAll).forEach(addQuery);
  headers.push(...(getRedactedKeys(endpoint.headers) ?? redactAll));
  return query.length === 0 && headers.length === 0 ? undefined : {
    query,
    headers
  };
};
/**
 * Returns the path param names to redact and whether to redact every param in
 * the endpoint path (when the schema holds a `Redacted` under unknown wire names).
 *
 * @internal
 */
export const getEndpointRedactedParams = (api, group, endpoint) => {
  const explicit = [api.annotations, group.annotations, endpoint.annotations].flatMap(annotations => Context.getOrUndefined(annotations, RedactedNames)?.params ?? []);
  const keys = getRedactedKeys(endpoint.params);
  return keys === undefined ? {
    names: explicit,
    all: true
  } : {
    names: [...explicit, ...keys],
    all: false
  };
};
// Matches every name, for a schema whose wire names are unknown.
const redactAll = [/^/];
//# sourceMappingURL=HttpApi.js.map