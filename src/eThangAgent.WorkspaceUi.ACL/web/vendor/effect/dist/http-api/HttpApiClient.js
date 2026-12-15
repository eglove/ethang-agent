/**
 * Builds HTTP clients from `HttpApi` declarations.
 *
 * The client methods are derived from the groups and endpoints in an `HttpApi`
 * and run through an `HttpClient`. They use the same schema-driven contract as
 * the server: request parts are encoded from endpoint schemas, client
 * middleware is applied, the HTTP request is executed, and declared success or
 * error responses are decoded. This module also includes helpers for building a
 * client for only one group, a standalone group, one endpoint, or only the
 * encoded URL.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Arr from "../Array.js";
import * as ByteSize from "../ByteSize.js";
import * as Cause from "../Cause.js";
import * as Effect from "../Effect.js";
import * as Ndjson from "../encoding/Ndjson.js";
import * as Sse from "../encoding/Sse.js";
import { dual, identity } from "../Function.js";
import * as Headers from "../http/Headers.js";
import * as HttpBody from "../http/HttpBody.js";
import * as HttpClient from "../http/HttpClient.js";
import * as HttpClientError from "../http/HttpClientError.js";
import * as HttpClientRequest from "../http/HttpClientRequest.js";
import * as HttpMethod from "../http/HttpMethod.js";
import { CurrentClientPath, withoutTemplate } from "../http/internal/clientPath.js";
import * as MediaType from "../http/internal/mediaType.js";
import * as internalUrlParams from "../http/internal/urlParams.js";
import * as UrlParams from "../http/UrlParams.js";
import * as InternalRecord from "../internal/record.js";
import * as Predicate from "../Predicate.js";
import * as Schema from "../Schema.js";
import * as SchemaAST from "../SchemaAST.js";
import * as SchemaIssue from "../SchemaIssue.js";
import * as SchemaTransformation from "../SchemaTransformation.js";
import * as Stream from "../Stream.js";
import * as UndefinedOr from "../UndefinedOr.js";
import * as HttpApi from "./HttpApi.js";
import * as HttpApiEndpoint from "./HttpApiEndpoint.js";
import * as HttpApiSchema from "./HttpApiSchema.js";
import * as HttpApiPath from "./internal/path.js";
import * as internalSecurity from "./internal/securityEncode.js";
/**
 * Runtime brand key used to mark `Upgraded` values.
 *
 * @stability unstable
 * @category type IDs
 * @since 4.1.0
 */
export const UpgradedTypeId = "~effect/http-api/HttpApiClient/Upgraded";
/**
 * Returns `true` when a client method result is an upgraded connection.
 *
 * **Details**
 *
 * An endpoint may declare `HttpApiSchema.Upgrade` alongside ordinary success
 * responses, because a server can decline an upgrade (RFC 9110 §7.8). The
 * client method then returns either an `Upgraded` value or the decoded
 * ordinary success, depending on the response status. This predicate narrows
 * that union.
 *
 * **Example** (Handling a declined upgrade)
 *
 * ```ts
 * import { Effect, Schema } from "effect"
 * import { HttpApi, HttpApiClient, HttpApiEndpoint, HttpApiGroup, HttpApiSchema } from "effect/http-api"
 *
 * const Api = HttpApi.make("docker").add(
 *   HttpApiGroup.make("exec").add(
 *     HttpApiEndpoint.post("start", "/exec/:id/start", {
 *       params: { id: Schema.String },
 *       payload: Schema.Struct({ Detach: Schema.Boolean }),
 *       success: [HttpApiSchema.Upgrade({ protocol: "tcp" }), HttpApiSchema.Empty(200)]
 *     })
 *   )
 * )
 *
 * const program = Effect.gen(function*() {
 *   const client = yield* HttpApiClient.make(Api)
 *   const result = yield* client.exec.start({ params: { id: "abc" }, payload: { Detach: false } })
 *   if (HttpApiClient.isUpgraded(result)) {
 *     const writer = yield* result.socket.writer
 *     yield* writer.write("ls\n")
 *   }
 * })
 * ```
 *
 * @stability unstable
 * @category guards
 * @since 4.1.0
 */
export const isUpgraded = u => Predicate.hasProperty(u, UpgradedTypeId);
/**
 * @internal
 */
export const makeClient = (api, options) => Effect.gen(function* () {
  const services = yield* Effect.context();
  const baseUrl = options?.baseUrl?.toString();
  const fullPath = path => baseUrl === undefined ? path : internalUrlParams.toPath(HttpClientRequest.prependUrl(HttpClientRequest.get(path), baseUrl).url);
  const httpClient = options.httpClient.pipe(baseUrl === undefined ? identity : HttpClient.mapRequest(HttpClientRequest.prependUrl(baseUrl)));
  function executeMiddleware(group, endpoint, request, clientPath, middlewareKeys, index) {
    if (index === -1) {
      // Only the endpoint request gets the template, not requests sent by middleware.
      // Without its own redaction, it keeps the redaction of an enclosing endpoint.
      return Effect.updateService(httpClient.execute(request), CurrentClientPath, inherited => clientPath.redacted === undefined ? {
        ...inherited,
        ...clientPath
      } : clientPath);
    }
    const middleware = services.mapUnsafe.get(middlewareKeys[index]);
    if (middleware === undefined) {
      return executeMiddleware(group, endpoint, request, clientPath, middlewareKeys, index - 1);
    }
    return middleware({
      endpoint,
      group,
      request,
      next(request) {
        return executeMiddleware(group, endpoint, request, clientPath, middlewareKeys, index - 1);
      }
    });
  }
  HttpApi.reflect(api, {
    predicate: options?.predicate,
    onGroup(onGroupOptions) {
      options.onGroup?.(onGroupOptions);
    },
    onEndpoint(onEndpointOptions) {
      const {
        group,
        endpoint,
        mergedAnnotations
      } = onEndpointOptions;
      const parseOptions = HttpApi.getSlotParseOptions(mergedAnnotations);
      const makeUrl = compilePath(endpoint.path, endpoint.params);
      const upgrade = getUpgradeSuccessSchema(endpoint);
      const decodeEndpointResponse = makeEndpointDecoder(onEndpointOptions);
      const encodeParams = UndefinedOr.map(endpoint.params, schema => Schema.encodeUnknownEffect(schema, parseOptions.params));
      const payloadSchemas = [];
      let streamPayload;
      for (const schema of HttpApiEndpoint.getPayloadSchemas(endpoint)) {
        if (HttpApiSchema.isStreamUint8Array(schema) || HttpApiSchema.isStreamNdjson(schema)) {
          streamPayload = schema;
        } else {
          payloadSchemas.push(schema);
        }
      }
      const streamPayloadEncoder = UndefinedOr.map(streamPayload, schema => ({
        contentType: schema.contentType,
        encode: makeStreamPayloadEncoder(schema, parseOptions.payload)
      }));
      const encodePayload = Arr.isArrayNonEmpty(payloadSchemas) ? Schema.encodeUnknownEffect(HttpMethod.hasBody(endpoint.method) ? getEncodePayloadSchema(payloadSchemas, endpoint.method) : Schema.Union(payloadSchemas), parseOptions.payload) : undefined;
      const encodeHeaders = UndefinedOr.map(endpoint.headers, schema => Schema.encodeUnknownEffect(schema, parseOptions.headers));
      const encodeQuery = UndefinedOr.map(endpoint.query, schema => Schema.encodeUnknownEffect(schema, parseOptions.query));
      const middlewareKeys = Array.from(onEndpointOptions.middleware, tag => `${tag.key}/Client`);
      const redactedNames = HttpApi.getEndpointRedactedNames(api, group, endpoint);
      const redactedParams = HttpApi.getEndpointRedactedParams(api, group, endpoint);
      // Names declared on the API or group may belong to other endpoints.
      const redactsPath = redactedParams.all || redactedParams.names.some(name => endpoint.path.includes(`:${name}`));
      const declaredPath = {
        template: endpoint.path,
        path: endpoint.path
      };
      const endpointFn = Effect.fnUntraced(function* (request) {
        let httpRequest = HttpClientRequest.make(endpoint.method)(endpoint.path);
        let clientPath = declaredPath;
        if (request !== undefined) {
          // params
          if (encodeParams !== undefined) {
            const params = yield* encodeParams(request.params);
            const path = makeUrl(params);
            httpRequest = HttpClientRequest.setUrl(httpRequest, path);
            clientPath = redactsPath ? {
              template: endpoint.path,
              path,
              sent: fullPath(path),
              redacted: fullPath(makeUrl(params, redactedParams.all ? "*" : redactedParams.names))
            } : {
              template: endpoint.path,
              path
            };
          }
          // payload
          if (streamPayloadEncoder !== undefined && Stream.isStream(request.payload)) {
            const context = yield* Effect.context();
            httpRequest = HttpClientRequest.setBody(httpRequest, HttpBody.stream(Stream.provideContext(streamPayloadEncoder.encode(request.payload), context), streamPayloadEncoder.contentType));
          } else if (encodePayload !== undefined) {
            if (HttpMethod.hasBody(endpoint.method)) {
              if (request.payload instanceof FormData) {
                httpRequest = HttpClientRequest.bodyFormData(httpRequest, request.payload);
              } else {
                const body = yield* encodePayload(request.payload);
                httpRequest = HttpClientRequest.setBody(httpRequest, body);
              }
            } else {
              const urlParams = yield* encodePayload(request.payload);
              httpRequest = HttpClientRequest.appendUrlParams(httpRequest, urlParams);
            }
          } else if (streamPayloadEncoder !== undefined) {
            return yield* new Schema.SchemaError(new SchemaIssue.InvalidValue({
              message: "Expected a Stream payload"
            }, request.payload));
          }
          // headers
          if (encodeHeaders !== undefined) {
            const headers = yield* encodeHeaders(request.headers);
            httpRequest = HttpClientRequest.setHeaders(httpRequest, headers);
          }
          // query
          if (encodeQuery !== undefined) {
            const query = yield* encodeQuery(request.query);
            httpRequest = HttpClientRequest.appendUrlParams(httpRequest, query);
          }
        }
        if (upgrade !== undefined) {
          httpRequest = HttpClientRequest.upgrade(httpRequest, upgrade.protocol);
        }
        const execute = executeMiddleware(group, endpoint, httpRequest, clientPath, middlewareKeys, middlewareKeys.length - 1);
        const named = redactedNames === undefined ? execute : withRedactedNames(execute, redactedNames);
        const response = yield* clientPath.redacted === undefined ? named : Effect.provideService(named, CurrentClientPath, withoutTemplate(clientPath));
        if (request?.responseMode === "response-only") {
          return response;
        }
        const decoded = decodeEndpointResponse(response, request?.sseOptions);
        const value = yield* options.transformResponse === undefined ? decoded : options.transformResponse(decoded);
        return request?.responseMode === "decoded-and-response" ? [value, response] : value;
      });
      options.onEndpoint({
        ...onEndpointOptions,
        endpointFn
      });
    }
  });
});
const withRedactedNames = (effect, redactedNames) => effect.pipe(Effect.updateService(UrlParams.CurrentRedactedNames, names => [...names, ...redactedNames.query]), Effect.updateService(Headers.CurrentRedactedNames, names => [...names, ...redactedNames.headers]));
/**
 * Constructs a type-safe client for an HTTP API using the `HttpClient` service,
 * endpoint schemas, middleware, and optional client or response transformations.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = (api, options) => Effect.flatMap(HttpClient.HttpClient, httpClient => makeWith(api, {
  ...options,
  httpClient: options?.transformClient ? options.transformClient(httpClient) : httpClient
}));
/**
 * Constructs a type-safe client for an HTTP API from the supplied `HttpClient`,
 * using the API metadata to encode requests, execute middleware, and decode
 * responses.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const makeWith = (api, options) => {
  const client = {};
  return makeClient(api, {
    ...options,
    onGroup({
      group
    }) {
      if (group.topLevel) return;
      InternalRecord.assignProperty(client, group.identifier, {});
    },
    onEndpoint({
      endpoint,
      endpointFn,
      group
    }) {
      InternalRecord.assignProperty(group.topLevel ? client : client[group.identifier], endpoint.identifier, endpointFn);
    }
  }).pipe(Effect.as(client));
};
/**
 * Builds a typed client object for a single API group from the supplied
 * `HttpClient`, filtering the API to that group.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const group = (api, options) => {
  const client = {};
  return makeClient(api, {
    ...options,
    predicate: ({
      group
    }) => group.identifier === options.group,
    onEndpoint({
      endpoint,
      endpointFn
    }) {
      InternalRecord.assignProperty(client, endpoint.identifier, endpointFn);
    }
  }).pipe(Effect.map(() => client));
};
/**
 * Builds a typed client for an `HttpApiGroup` without an `HttpApi`.
 *
 * **Details**
 *
 * Building the client requires `HttpClient` and any required client
 * middleware. Its methods only require the services of the endpoint schemas and
 * of streaming request bodies. Middleware receives the group as passed in, and
 * `topLevel` is ignored. `transformResponse` must preserve the response's
 * success, error and service types.
 *
 * **Example** (Defining a client service)
 *
 * ```ts
 * import { Context, Effect, Layer, Schema } from "effect"
 * import { HttpApiClient, HttpApiEndpoint, HttpApiGroup } from "effect/http-api"
 *
 * const Todo = Schema.Struct({ id: Schema.Int, title: Schema.String })
 *
 * const Todos = HttpApiGroup.make("todos").add(
 *   HttpApiEndpoint.get("findById", "/todos/:id", {
 *     params: { id: Schema.Int },
 *     success: Todo
 *   }),
 *   HttpApiEndpoint.get("list", "/todos", {
 *     success: Schema.Array(Todo)
 *   })
 * )
 *
 * class TodoClient extends Context.Service<TodoClient>()("app/TodoClient", {
 *   make: HttpApiClient.fromGroup(Todos, { baseUrl: "https://api.example.com" })
 * }) {
 *   // Requires HttpClient to build
 *   static readonly layer = Layer.effect(TodoClient, TodoClient.make)
 * }
 *
 * // Calling a method requires only TodoClient
 * const program = Effect.gen(function*() {
 *   const todos = yield* TodoClient
 *   return yield* todos.findById({ params: { id: 123 } })
 * })
 * ```
 *
 * @see {@link group} for a client from a group declared in an `HttpApi`
 *
 * @stability unstable
 * @category constructors
 * @since 4.1.8
 */
export const fromGroup = (self, options) => Effect.flatMap(HttpClient.HttpClient, httpClient => group(HttpApi.make(self.identifier).add(self), {
  ...options,
  group: self.identifier,
  httpClient: options?.transformClient ? options.transformClient(httpClient) : httpClient
}));
/**
 * Builds the typed client method for one endpoint in one API group, using the
 * supplied `HttpClient` and endpoint metadata.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const endpoint = (api, options) => {
  let client = undefined;
  return makeClient(api, {
    ...options,
    httpClient: options.transformClient ? options.transformClient(options.httpClient) : options.httpClient,
    predicate: ({
      endpoint,
      group
    }) => group.identifier === options.group && endpoint.identifier === options.endpoint,
    onEndpoint({
      endpointFn
    }) {
      client = endpointFn;
    }
  }).pipe(Effect.map(() => client));
};
/**
 * Builds a decoder for raw responses of one endpoint in one API group, using
 * the same success and error decoding as a generated client method in
 * `"decoded-only"` mode.
 *
 * **When to use**
 *
 * Use with `responseMode: "response-only"` when the response head and body
 * arrive at different times, such as long polling, and the body should be
 * decoded later.
 *
 * **Details**
 *
 * The response does not need to come from a generated client. Declared error
 * responses fail with the decoded error, and undeclared statuses fail with an
 * `HttpClientError` whose reason is a `DecodeError`. Parse options are resolved
 * from the API, group and endpoint annotations. The body is only read when the
 * returned effect runs, so it must run inside the scope that owns the response.
 * Middleware and `transformResponse` are not applied.
 *
 * Building the decoder walks the API declaration, so build it once per
 * endpoint and reuse it.
 *
 * **Example** (Decoding a response body after the head arrives)
 *
 * ```ts import.meta.vitest
 * import { Effect, Schema } from "effect"
 * import { HttpApi, HttpApiClient, HttpApiEndpoint, HttpApiGroup } from "effect/http-api"
 *
 * const Api = HttpApi.make("Api").add(
 *   HttpApiGroup.make("containers").add(
 *     HttpApiEndpoint.post("wait", "/containers/:id/wait", {
 *       params: { id: Schema.String },
 *       success: Schema.Struct({ StatusCode: Schema.Number })
 *     })
 *   )
 * )
 *
 * const decodeWait = HttpApiClient.decodeResponse(Api, {
 *   group: "containers",
 *   endpoint: "wait"
 * })
 *
 * const program = Effect.gen(function*() {
 *   const client = yield* HttpApiClient.make(Api)
 *   // Succeeds as soon as the response head arrives
 *   const response = yield* client.containers.wait({
 *     params: { id: "my-container" },
 *     responseMode: "response-only"
 *   })
 *   // Waits for the body, then decodes it with the endpoint schemas
 *   return yield* decodeWait(response)
 * })
 * ```
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.7
 */
export const decodeResponse = (api, options) => {
  let decode;
  HttpApi.reflect(api, {
    predicate: ({
      endpoint,
      group
    }) => group.identifier === options.group && endpoint.identifier === options.endpoint,
    onGroup() {},
    onEndpoint(endpointOptions) {
      decode = makeEndpointDecoder(endpointOptions);
    }
  });
  return (response, decodeOptions) => decode(response, decodeOptions?.sseOptions);
};
/**
 * Creates a type-safe URL builder that mirrors `HttpApiClient.make`.
 *
 * **Example** (Building typed URLs)
 *
 * ```ts import.meta.vitest
 * import { Schema } from "effect"
 * import { HttpApi, HttpApiClient, HttpApiEndpoint, HttpApiGroup } from "effect/http-api"
 *
 * const Api = HttpApi.make("Api").add(
 *   HttpApiGroup.make("users").add(
 *     HttpApiEndpoint.get("getUser", "/users/:id", {
 *       params: { id: Schema.String }
 *     })
 *   )
 * )
 *
 * const buildUrl = HttpApiClient.urlBuilder(Api, {
 *   baseUrl: "https://api.example.com"
 * })
 *
 * buildUrl.users.getUser({
 *   params: { id: "123" }
 * }) // => "https://api.example.com/users/123"
 * ```
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const urlBuilder = (api, options) => {
  const builder = {};
  HttpApi.reflect(api, {
    onGroup({
      group
    }) {
      if (group.topLevel) return;
      InternalRecord.assignProperty(builder, group.identifier, {});
    },
    onEndpoint({
      group,
      endpoint,
      mergedAnnotations
    }) {
      const parseOptions = HttpApi.getSlotParseOptions(mergedAnnotations);
      const makeUrl = compilePath(endpoint.path, endpoint.params);
      const encodeParams = endpoint.params === undefined ? undefined : Schema.encodeSync(endpoint.params, parseOptions.params);
      const encodeQuery = endpoint.query === undefined ? undefined : Schema.encodeSync(endpoint.query, parseOptions.query);
      const endpointBuilder = request => {
        const params = request?.params;
        const path = params === undefined ? endpoint.path : makeUrl(encodeParams === undefined ? params : encodeParams(params));
        const queryInput = request?.query === undefined ? undefined : encodeQuery === undefined ? request.query : encodeQuery(request.query);
        const urlParams = queryInput === undefined ? UrlParams.empty : UrlParams.fromInput(queryInput);
        if (options?.baseUrl === undefined) {
          const query = UrlParams.toString(urlParams);
          return query === "" ? path : `${path}?${query}`;
        }
        const url = new URL(HttpClientRequest.prependUrl(HttpClientRequest.get(path), options.baseUrl.toString()).url);
        for (const [key, value] of urlParams.params) {
          if (value !== undefined) {
            url.searchParams.append(key, internalUrlParams.unwrap(value));
          }
        }
        return url.toString();
      };
      InternalRecord.assignProperty(group.topLevel ? builder : builder[group.identifier], endpoint.identifier, endpointBuilder);
    }
  });
  return builder;
};
/**
 * Returns a request with the credential encoded according to the security scheme.
 *
 * **When to use**
 *
 * Use with `HttpApiMiddleware.layerClient` or `HttpClient.mapRequest` when
 * you need to skip authentication or refresh a token before encoding it.
 *
 * **Details**
 *
 * - `HttpApiSecurity.basic` sets `Authorization: Basic ...`.
 * - `HttpApiSecurity.http` and `HttpApiSecurity.bearer` set
 *   `Authorization: <scheme> <token>`.
 * - `HttpApiSecurity.apiKey` sets the declared header, query parameter, or
 *   cookie. Cookie values are URI-encoded; cookies with the same name are
 *   replaced, preserving the other cookies' order and encoded values.
 * - When `security` is a union of schemes, `credential` must fit all of them.
 *
 * **Gotchas**
 *
 * - Browser `fetch` does not allow setting the `Cookie` header. Use browser-managed
 *   cookies there; this encoder can set cookie credentials in non-browser clients.
 * - `HttpClient.withCookiesRef` replaces the `cookie` header when its jar has
 *   matching cookies, overwriting any credential already in that header.
 * - Add custom API-key header names to `Headers.CurrentRedactedNames` to redact
 *   them in inspection and tracing. The default names include `x-api-key`.
 *
 * **Example** (Skipping the credential when signed out)
 *
 * ```ts
 * import { Effect, Option, Redacted } from "effect"
 * import { HttpApiClient, HttpApiMiddleware, HttpApiSecurity } from "effect/http-api"
 *
 * class Auth extends HttpApiMiddleware.Service<Auth>()("Auth", {
 *   security: { bearer: HttpApiSecurity.bearer }
 * }) {}
 *
 * declare const currentToken: Effect.Effect<Option.Option<Redacted.Redacted>>
 *
 * const AuthClient = HttpApiMiddleware.layerClient(Auth, ({ next, request }) =>
 *   Effect.flatMap(currentToken, (token) =>
 *     next(
 *       Option.isSome(token)
 *         ? HttpApiClient.securityEncode(request, Auth.security.bearer, token.value)
 *         : request
 *     )
 *   ))
 * ```
 *
 * @see {@link HttpApiMiddleware.layerClientSecurity} for a layer that reads a credential and sets it on every request
 * @stability unstable
 * @category security
 * @since 4.1.8
 */
export const securityEncode = /*#__PURE__*/dual(3, internalSecurity.securityEncode);
// ----------------------------------------------------------------------------
const compilePath = (path, schema) => {
  if (schema === undefined || !path.includes(":")) {
    return (_, _redacted) => path;
  }
  const paramNames = HttpApiPath.getParamNames(schema);
  return (params, redacted) => HttpApiPath.replaceParams(path, paramNames, (key, optional) => {
    const value = params[key];
    if (value === "." || value === "..") {
      // dot segments survive encoding and would be resolved by URL normalization
      throw new Error(`Invalid path parameter: ${key}`);
    }
    if (value !== undefined) {
      return redacted === "*" || redacted?.includes(key) ? "REDACTED" : encodeURIComponent(value);
    }
    if (optional) return undefined;
    throw new Error(`Missing path parameter: ${key}`);
  });
};
function schemasToResponse(schemas, options, headersOptions) {
  const hasWithHeaders = schemas.some(schema => HttpApiSchema.isWithHeaders(schema) || HttpApiSchema.getWithHeadersAnnotation(schema.ast) !== undefined);
  const codec = hasWithHeaders ? Schema.Union(schemas.map(schema => toCodecArrayBufferWithHeaders(schema, options, headersOptions))) : toCodecArrayBuffer(schemas);
  const decode = Schema.decodeUnknownEffect(codec, options);
  return response => Effect.flatMap(response.arrayBuffer, hasWithHeaders ? body => decode({
    body,
    headers: response.headers
  }) : decode);
}
const ResponsePair = /*#__PURE__*/Schema.Struct({
  body: Schema.Unknown,
  headers: Schema.Unknown
});
// Decodes the body with `options` and the headers with `headersOptions`, so
// they are not applied from the outer decode.
function toCodecArrayBufferWithHeaders(schema, options, headersOptions) {
  const annotation = HttpApiSchema.getWithHeadersAnnotation(schema.ast);
  const parts = annotation !== undefined ? {
    body: annotation.bodyCodec,
    headers: annotation.headersCodec,
    toValue: annotation.transformation.decode
  } : HttpApiSchema.isWithHeaders(schema) ? {
    body: schema.schema,
    headers: schema.headers,
    toValue: HttpApiSchema.withHeaders
  } : {
    body: schema,
    headers: Schema.Unknown,
    toValue: pair => pair.body
  };
  const decodeBody = Schema.decodeUnknownEffect(toBodyCodec(parts.body), options);
  const decodeHeaders = Schema.decodeUnknownEffect(parts.headers, headersOptions);
  return ResponsePair.pipe(Schema.decodeTo(HttpApiSchema.isWithHeaders(schema) ? schema : Schema.toType(schema), SchemaTransformation.transformEffect({
    decode: pair => Effect.all({
      body: decodeBody(pair.body),
      headers: decodeHeaders(pair.headers)
    }).pipe(Effect.map(parts.toValue), Effect.mapError(error => error.issue)),
    encode: (input, options) => Effect.fail(new SchemaIssue.Forbidden({
      message: "Decode only schema"
    }, input, options))
  })));
}
const makeEndpointDecoder = options => {
  const {
    endpoint,
    errors,
    successes,
    mergedAnnotations
  } = options;
  const parseOptions = HttpApi.getSlotParseOptions(mergedAnnotations);
  const decodeMap = {
    orElse: statusOrElse
  };
  const errorAlternatives = new Map();
  for (const [status, schemas] of errors.entries()) {
    const grouped = groupSchemasByContentType(schemas);
    for (const [contentType, schemas] of grouped.entries()) {
      addResponseAlternative(errorAlternatives, status, contentType, schemasToResponse(schemas, parseOptions.error, parseOptions.headers));
    }
  }
  for (const [status, alternatives] of errorAlternatives.entries()) {
    const decode = makeResponseDecoder(alternatives);
    decodeMap[status] = response => Effect.flatMap(Effect.catchCause(decode(response), cause => Effect.failCause(Cause.combine(Cause.fail(new HttpClientError.HttpClientError({
      reason: new HttpClientError.StatusCodeError({
        request: response.request,
        response
      })
    })), cause))), Effect.fail);
  }
  const successAlternatives = new Map();
  for (const [status, schemas] of successes.entries()) {
    const grouped = groupSchemasByContentType(schemas);
    for (const [contentType, schemas] of grouped.entries()) {
      addResponseAlternative(successAlternatives, status, contentType, schemasToResponse(schemas, parseOptions.success, parseOptions.headers));
    }
  }
  for (const streamSuccess of getStreamSuccessSchemas(endpoint)) {
    const streamSchema = isWithHeadersStreamSuccess(streamSuccess) ? streamSuccess.schema : streamSuccess;
    const status = HttpApiSchema.getStatusSuccessSchema(streamSuccess);
    const decode = streamToResponse(streamSuccess, parseOptions.success, parseOptions.headers);
    for (const contentType of streamSchema.contentTypes) {
      addResponseAlternative(successAlternatives, status, contentType, decode);
    }
  }
  for (const [status, alternatives] of successAlternatives.entries()) {
    decodeMap[status] = makeResponseDecoder(alternatives);
  }
  const upgrade = getUpgradeSuccessSchema(endpoint);
  if (upgrade !== undefined) {
    const decodeHeaders = upgrade.headers === undefined ? Effect.succeed : Schema.decodeUnknownEffect(upgrade.headers, parseOptions.headers);
    decodeMap[101] = response =>
    // the cleanup must be in place before an interruption can be observed
    Effect.uninterruptibleMask(restore => Effect.flatMap(response.upgrade, socket => restore(decodeHeaders(response.headers)).pipe(Effect.map(headers => ({
      [UpgradedTypeId]: UpgradedTypeId,
      headers,
      socket
    })),
    // nothing takes the connection on failure, so close it: releasing
    // the reader's scope closes the connection
    Effect.onError(() => Effect.ignore(Effect.scoped(socket.reader))))));
  }
  return (response, sseOptions) => (decodeMap[response.status] ?? decodeMap.orElse)(response, sseOptions);
};
function addResponseAlternative(map, status, contentType, decode) {
  const normalizedContentType = MediaType.normalize(contentType);
  const alternatives = map.get(status);
  if (alternatives === undefined) {
    map.set(status, [{
      contentType: normalizedContentType,
      decode
    }]);
  } else {
    alternatives.push({
      contentType: normalizedContentType,
      decode
    });
  }
}
function makeResponseDecoder(alternatives) {
  const first = alternatives[0];
  if (first !== undefined && alternatives.every(alternative => alternative.decode === first.decode)) {
    return first.decode;
  }
  return (response, sseOptions) => {
    const contentType = MediaType.normalize(response.headers["content-type"] ?? "");
    const alternative = alternatives.find(alternative => alternative.contentType === contentType);
    return alternative === undefined ? failUnsupportedContentType(response, contentType, alternatives) : alternative.decode(response, sseOptions);
  };
}
function groupSchemasByContentType(schemas) {
  const grouped = new Map();
  for (const schema of schemas) {
    const body = HttpApiSchema.isWithHeaders(schema) ? schema.schema : schema;
    const contentType = HttpApiSchema.isNoContent(body.ast) ? "" : MediaType.normalize(HttpApiSchema.getResponseEncodingSchema(schema).contentType);
    const existing = grouped.get(contentType);
    if (existing === undefined) {
      grouped.set(contentType, [schema]);
    } else {
      existing.push(schema);
    }
  }
  return grouped;
}
function failUnsupportedContentType(response, contentType, alternatives) {
  const expected = Array.from(new Set(alternatives.map(alternative => alternative.contentType))).join(", ");
  return Effect.fail(new HttpClientError.HttpClientError({
    reason: new HttpClientError.DecodeError({
      request: response.request,
      response,
      description: `Unsupported response content-type for status ${response.status}: ${contentType || "<missing>"}. Expected one of: ${expected}`
    })
  }));
}
const reservedStreamFailureEvent = "effect/http-api/stream/failure";
const isWithHeadersStreamSuccess = schema => HttpApiSchema.isWithHeaders(schema);
function getUpgradeSuccessSchema(endpoint) {
  for (const schema of endpoint.success) {
    if (HttpApiSchema.isUpgrade(schema)) return schema;
  }
}
function getStreamSuccessSchemas(endpoint) {
  const schemas = [];
  for (const schema of endpoint.success) {
    const body = HttpApiSchema.isWithHeaders(schema) ? schema.schema : schema;
    if (HttpApiSchema.isStreamSchema(body)) {
      schemas.push(schema);
    }
  }
  return schemas;
}
function streamToResponse(successSchema, options, headersOptions) {
  const isWithHeaders = isWithHeadersStreamSuccess(successSchema);
  const streamSchema = isWithHeaders ? successSchema.schema : successSchema;
  const decodeBody = makeStreamBodyDecoder(streamSchema, options);
  const toStream = (response, sseOptions) => Effect.map(Effect.context(), context => Stream.provideContext(decodeBody(response, sseOptions), context));
  if (!isWithHeaders) return toStream;
  const decodeHeaders = Schema.decodeUnknownEffect(successSchema.headers, headersOptions);
  return (response, sseOptions) => Effect.flatMap(decodeHeaders(response.headers), headers => Effect.map(toStream(response, sseOptions), body => HttpApiSchema.withHeaders({
    body,
    headers
  })));
}
function makeStreamBodyDecoder(streamSchema, options) {
  if (HttpApiSchema.isStreamUint8Array(streamSchema)) {
    return response => response.stream;
  }
  if (HttpApiSchema.isStreamNdjson(streamSchema)) {
    const decodeElement = Schema.decodeUnknownEffect(Schema.toCodecJson(streamSchema.schema), options);
    const maxElementBytes = ByteSize.toNumberUnsafe(streamSchema.maxElementBytes);
    return response => response.stream.pipe(Stream.pipeThroughChannel(Ndjson.decode({
      ignoreEmptyLines: true,
      maxLineBytes: maxElementBytes
    })), Stream.mapError(error => {
      if (!Ndjson.isNdjsonError(error)) return error;
      if (error.reason !== "LineTooLarge") return ndjsonSchemaError(error);
      return new HttpClientError.HttpClientError({
        reason: new HttpClientError.DecodeError({
          request: response.request,
          response,
          description: `NDJSON line exceeds maxElementBytes of ${maxElementBytes} bytes`
        })
      });
    }), Stream.mapEffect(json => decodeElement(json)));
  }
  const decoder = makeSseDecoder(streamSchema, options);
  return (response, sseOptions) => decodeSseStream(response.stream, streamSchema, decoder(sseOptions));
}
// `JSON.stringify` found no JSON representation for an encoded element
const isNdjsonPackError = error => Ndjson.isNdjsonError(error) && error.kind === "Pack";
const ndjsonSchemaError = error => new Schema.SchemaError(new SchemaIssue.InvalidValue({
  message: error.reason === "InvalidUtf8" ? "Expected valid UTF-8" : error.unterminated ? "Expected a valid JSON line, got an unterminated final line" : "Expected a valid JSON line"
}));
function makeSseDecoder(declaration, parseOptions) {
  const Event = Schema.Union([Schema.Struct({
    id: Schema.optional(Schema.String),
    event: Schema.Literal(reservedStreamFailureEvent),
    data: Schema.fromJsonString(Schema.toCodecJson(Schema.Cause(declaration.error, Schema.Defect())))
  }), declaration.events]);
  const defaultDecoder = Sse.decodeSchema(Event, undefined, parseOptions);
  return options => options === undefined ? defaultDecoder : Sse.decodeSchema(Event, options, parseOptions);
}
function decodeSseStream(stream, declaration, decoder) {
  const events = Stream.transformPull(stream.pipe(Stream.decodeText, Stream.pipeThroughChannel(decoder)), pull => Effect.sync(() => {
    let pendingFailureCause = undefined;
    return Effect.suspend(() => {
      if (pendingFailureCause !== undefined) {
        return Effect.failCause(pendingFailureCause);
      }
      return Effect.flatMap(pull, events => {
        for (let i = 0; i < events.length; i++) {
          const event = events[i];
          if (event.event === reservedStreamFailureEvent && Cause.isCause(event.data)) {
            if (i === 0) {
              return Effect.failCause(event.data);
            }
            pendingFailureCause = event.data;
            events = events.slice(0, i);
            break;
          }
        }
        return Effect.succeed(events);
      });
    });
  }));
  if (declaration.sseMode === "data") {
    return Stream.map(events, event => event.data);
  }
  return events;
}
const ArrayBuffer = /*#__PURE__*/Schema.instanceOf(globalThis.ArrayBuffer, {
  expected: "ArrayBuffer"
});
// _tag: Uint8Array
const Uint8ArrayFromArrayBuffer = /*#__PURE__*/ArrayBuffer.pipe(/*#__PURE__*/Schema.decodeTo(Schema.Uint8Array, /*#__PURE__*/SchemaTransformation.transform({
  decode(fromA) {
    return new Uint8Array(fromA);
  },
  encode(arr) {
    return arr.byteLength === arr.buffer.byteLength ? arr.buffer : arr.buffer.slice(arr.byteOffset, arr.byteOffset + arr.byteLength);
  }
})));
// _tag: Text
const StringFromArrayBuffer = /*#__PURE__*/ArrayBuffer.pipe(/*#__PURE__*/Schema.decodeTo(Schema.String, /*#__PURE__*/SchemaTransformation.transform({
  decode(fromA) {
    return new TextDecoder().decode(fromA);
  },
  encode(toI) {
    const arr = new TextEncoder().encode(toI);
    return arr.byteLength === arr.buffer.byteLength ? arr.buffer : arr.buffer.slice(arr.byteOffset, arr.byteOffset + arr.byteLength);
  }
})));
// _tag: Json
const UnknownFromArrayBuffer = /*#__PURE__*/StringFromArrayBuffer.pipe(/*#__PURE__*/Schema.decodeTo(/*#__PURE__*/Schema.Union([
/*#__PURE__*/
// Handle No Content
Schema.Literal("").pipe(/*#__PURE__*/Schema.decodeTo(Schema.Undefined, /*#__PURE__*/SchemaTransformation.transform({
  decode: () => undefined,
  encode: () => ""
}))), Schema.UnknownFromJsonString])));
function toCodecArrayBuffer(schemas) {
  return Schema.Union(schemas.map(toBodyCodec));
}
function toBodyCodec(schema) {
  return fromArrayBuffer(schema).pipe(Schema.decodeTo(HttpApiSchema.getResponseEncoding(schema.ast)._tag === "FormUrlEncoded" ? Schema.toCodecArrayFromSingle(schema) : schema));
}
function fromArrayBuffer(schema) {
  const encoding = HttpApiSchema.getResponseEncoding(schema.ast);
  switch (encoding._tag) {
    case "Json":
      {
        // handle json codecs that transform void schemas to null
        const encodedIsNull = SchemaAST.isNull(SchemaAST.toEncoded(schema.ast));
        return encodedIsNull ? UnknownFromArrayBuffer.pipe(Schema.decodeTo(Schema.Unknown, SchemaTransformation.transform({
          decode: a => a === undefined ? null : a,
          encode: a => a === null ? undefined : a
        }))) : UnknownFromArrayBuffer;
      }
    case "FormUrlEncoded":
      return StringFromArrayBuffer.pipe(Schema.decodeTo(Schema.RecordFromUrlParams, SchemaTransformation.transform({
        decode: text => UrlParams.fromInput(new URLSearchParams(text)),
        encode: UrlParams.toString
      })));
    case "Uint8Array":
      return Uint8ArrayFromArrayBuffer;
    case "Text":
      return StringFromArrayBuffer;
  }
}
const statusOrElse = response => Effect.fail(new HttpClientError.HttpClientError({
  reason: new HttpClientError.DecodeError({
    request: response.request,
    response,
    description: "undeclared status code"
  })
}));
const $HttpBody = /*#__PURE__*/Schema.declare(HttpBody.isHttpBody);
function makeStreamPayloadEncoder(schema, options) {
  if (HttpApiSchema.isStreamUint8Array(schema)) {
    return stream => stream;
  }
  const encodeElements = Schema.encodeUnknownEffect(Schema.NonEmptyArray(Schema.toCodecJson(schema.schema)), options);
  return stream => stream.pipe(Stream.mapArrayEffect(elements => encodeElements(elements)), Stream.pipeThroughChannel(Ndjson.encode()), Stream.catchIf(isNdjsonPackError, Stream.die));
}
function getEncodePayloadSchema(schemas, method) {
  return Schema.Union(schemas.map(s => getEncodePayloadSchemaFromBody(s, method)));
}
const bodyFromPayloadCache = /*#__PURE__*/new WeakMap();
function getEncodePayloadSchemaFromBody(schema, method) {
  const ast = schema.ast;
  const cached = bodyFromPayloadCache.get(ast);
  if (cached !== undefined) {
    return cached;
  }
  const isNoContent = HttpApiSchema.isNoContentPayload(ast);
  const encoding = isNoContent ? undefined : HttpApiSchema.getPayloadEncoding(ast, method);
  const out = $HttpBody.pipe(Schema.decodeTo(isNoContent && SchemaAST.isVoid(ast) ? Schema.make(new SchemaAST.Undefined(ast.annotations, ast.checks, ast.encoding, ast.context)) : schema, SchemaTransformation.transformEffect({
    decode(input, options) {
      return Effect.fail(new SchemaIssue.Forbidden({
        message: "Encode only schema"
      }, input, options));
    },
    encode(t, options) {
      if (encoding === undefined) {
        return Effect.succeed(HttpBody.empty);
      }
      switch (encoding._tag) {
        case "Multipart":
          return Effect.fail(new SchemaIssue.Forbidden({
            message: "Payload must be a FormData"
          }, t, options));
        case "Json":
          {
            try {
              const body = JSON.stringify(t);
              return Effect.succeed(HttpBody.text(body, encoding.contentType));
            } catch {
              return Effect.fail(new SchemaIssue.InvalidValue({
                expected: "a JSON-serializable request body"
              }, t, options));
            }
          }
        case "Text":
          {
            if (typeof t !== "string") {
              return Effect.fail(new SchemaIssue.InvalidValue({
                message: "Expected a string"
              }, t, options));
            }
            return Effect.succeed(HttpBody.text(t, encoding.contentType));
          }
        case "FormUrlEncoded":
          {
            if (!Predicate.isObject(t)) {
              return Effect.fail(new SchemaIssue.InvalidValue({
                message: "Expected a record"
              }, t, options));
            }
            return Effect.succeed(HttpBody.urlParams(UrlParams.fromInput(t), encoding.contentType));
          }
        case "Uint8Array":
          {
            if (!(t instanceof Uint8Array)) {
              return Effect.fail(new SchemaIssue.InvalidValue({
                message: "Expected a Uint8Array"
              }, t, options));
            }
            return Effect.succeed(HttpBody.uint8Array(t, encoding.contentType));
          }
      }
    }
  })));
  bodyFromPayloadCache.set(ast, out);
  return out;
}
//# sourceMappingURL=HttpApiClient.js.map