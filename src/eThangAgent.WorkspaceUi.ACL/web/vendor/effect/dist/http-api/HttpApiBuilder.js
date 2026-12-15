import * as ByteSize from "../ByteSize.js";
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as Base64 from "../encoding/Base64.js";
import * as Ndjson from "../encoding/Ndjson.js";
import * as Sse from "../encoding/Sse.js";
import * as Fiber from "../Fiber.js";
import * as Function from "../Function.js";
import * as HttpEffect from "../http/HttpEffect.js";
import * as HttpMethod from "../http/HttpMethod.js";
import * as HttpRouter from "../http/HttpRouter.js";
import * as Request from "../http/HttpServerRequest.js";
import { HttpServerRequest } from "../http/HttpServerRequest.js";
import * as Respondable from "../http/HttpServerRespondable.js";
import * as Response from "../http/HttpServerResponse.js";
import * as MediaType from "../http/internal/mediaType.js";
import * as RedactedPath from "../http/internal/redactedPath.js";
import { addRedactedNamesUnsafe } from "../http/internal/requestState.js";
import * as Multipart from "../http/Multipart.js";
import * as UrlParams from "../http/UrlParams.js";
import { stringOrRedacted } from "../internal/redacted.js";
import * as Layer from "../Layer.js";
import { pipeArguments } from "../Pipeable.js";
import { hasProperty } from "../Predicate.js";
import * as Redacted from "../Redacted.js";
import * as Result from "../Result.js";
import * as Schema from "../Schema.js";
import * as SchemaAST from "../SchemaAST.js";
import * as SchemaIssue from "../SchemaIssue.js";
import * as SchemaTransformation from "../SchemaTransformation.js";
import * as Scope from "../Scope.js";
import * as Stream from "../Stream.js";
import * as UndefinedOr from "../UndefinedOr.js";
import * as HttpApi from "./HttpApi.js";
import * as HttpApiEndpoint from "./HttpApiEndpoint.js";
import { HttpApiPayloadTooLarge, HttpApiSchemaError } from "./HttpApiError.js";
import * as HttpApiMiddleware from "./HttpApiMiddleware.js";
import * as HttpApiSchema from "./HttpApiSchema.js";
import * as HttpApiPath from "./internal/path.js";
import * as OpenApi from "./OpenApi.js";
/**
 * Registers an `HttpApi` with a `HttpRouter`.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layer = (api, options) => HttpRouter.use(Effect.fnUntraced(function* (router) {
  const services = yield* Effect.context();
  const routes = [];
  const routeOwners = new Map();
  const availableGroups = Array.from(services.mapUnsafe.keys()).filter(key => key.startsWith("effect/http-api/HttpApiGroup/"));
  const groups = Object.values(api.groups);
  for (const group of groups) {
    const service = services.mapUnsafe.get(group.key);
    if (service === undefined) {
      const available = availableGroups.length === 0 ? "none" : availableGroups.join(", ");
      return yield* Effect.die(`HttpApiGroup "${group.identifier}" not found (key: "${group.key}"). Did you forget to provide HttpApiBuilder.group(api, "${group.identifier}", ...)? Available groups: ${available}`);
    }
    for (const {
      endpoint
    } of service.handlers.values()) {
      const owner = `${group.identifier}.${endpoint.identifier}`;
      const key = `${endpoint.method} ${HttpApiPath.toRouterPath(endpoint.path, endpoint.params)}`;
      const existing = routeOwners.get(key);
      if (existing !== undefined) {
        return yield* Effect.die(new Error(`HttpApiEndpoint "${owner}" (${endpoint.method} ${endpoint.path}) has the same method and path as "${existing}". Declare one endpoint whose query, headers, payload or success schemas cover each variant instead.`));
      }
      routeOwners.set(key, owner);
    }
    routes.push(...service.routes);
  }
  yield* router.addAll(routes);
  if (options?.openapiPath) {
    const makeResponse = Function.memoize(api => Response.jsonUnsafe(OpenApi.fromApi(api)));
    yield* router.add("GET", options.openapiPath, Effect.sync(() => makeResponse(api)));
  }
}));
/**
 * Create a `Layer` that implements all endpoints in an `HttpApi` group.
 *
 * **Details**
 *
 * The `build` function receives an unimplemented `Handlers` instance that can
 * be used to add handlers to the group. Implement endpoints with
 * `handlers.handle`.
 *
 * @stability unstable
 * @category handlers
 * @since 4.0.0
 */
export const group = (api, groupIdentifier, build) => Layer.effectContext(Effect.gen(function* () {
  const services = (yield* Effect.context()).pipe(Context.omit(Scope.Scope));
  const group = api.groups[groupIdentifier];
  const result = build(makeHandlers(group));
  const handlers = Effect.isEffect(result) ? yield* result : result;
  const routes = [];
  for (const item of handlers.handlers.values()) {
    routes.push(handlerToRoute(api, group, item, services));
  }
  const service = {
    routes,
    handlers: handlers.handlers
  };
  return Context.makeUnsafe(new Map([[group.key, service]]));
}));
/**
 * Creates a reusable handler for a single endpoint in an API group.
 *
 * **Details**
 *
 * Returns the supplied callback unchanged, with its request, success, and error
 * types inferred from the endpoint, preserving the callback's service
 * requirements. Pass the result to `handlers.handle` when implementing the group.
 *
 * @stability unstable
 * @category handlers
 * @since 4.0.0
 */
export const handler = (_api, _groupIdentifier, _endpointIdentifier, f) => f;
const HandlersTypeId = "~effect/http-api/HttpApiBuilder/Handlers";
/**
 * Builds the server-side HTTP effect for a single endpoint in an API group using
 * the endpoint metadata, middleware, codecs, and supplied handler.
 *
 * @stability unstable
 * @category handlers
 * @since 4.0.0
 */
export const endpoint = (api, groupIdentifier, endpointIdentifier, handler) => Effect.contextWith(context => {
  const group = api.groups[groupIdentifier];
  const endpoint = group.endpoints[endpointIdentifier];
  return Effect.succeed(handlerToHttpEffect(api, group, endpoint, Context.omit(Scope.Scope)(context), handler, false));
});
/**
 * Decodes credentials for an HTTP API security scheme from the current request,
 * supporting bearer, API key, and basic authentication inputs.
 *
 * @stability unstable
 * @category security
 * @since 4.0.0
 */
export const securityDecode = self => {
  switch (self._tag) {
    case "Http":
      {
        return Effect.map(HttpServerRequest, request => Redacted.make(getAuthorizationCredential(request.headers.authorization, self.scheme) ?? ""));
      }
    case "ApiKey":
      {
        const key = self.in === "header" ? self.key.toLowerCase() : self.key;
        const schema = Schema.Struct({
          [key]: Schema.String
        });
        const decode = self.in === "query" ? Request.schemaSearchParams(schema) : self.in === "cookie" ? Request.schemaCookies(schema) : Request.schemaHeaders(schema);
        return Effect.match(decode, {
          onFailure: () => Redacted.make(""),
          onSuccess: match => Redacted.make(match[key])
        });
      }
    case "Basic":
      {
        const empty = {
          username: "",
          password: Redacted.make("")
        };
        return Effect.map(HttpServerRequest, request => {
          const encoded = getAuthorizationCredential(request.headers.authorization, basicScheme);
          if (encoded === undefined) return empty;
          const decoded = Result.getOrUndefined(Base64.decodeString(encoded));
          if (decoded === undefined) return empty;
          // RFC 7617, Section 2: only the first colon separates the user-id from the password.
          // https://www.rfc-editor.org/rfc/rfc7617.html#section-2
          const separator = decoded.indexOf(":");
          if (separator === -1) return empty;
          return {
            username: decoded.slice(0, separator),
            password: Redacted.make(decoded.slice(separator + 1))
          };
        });
      }
  }
};
/**
 * Registers a pre-response handler that sets an API-key cookie on the outgoing
 * response, defaulting the cookie to `secure` and `httpOnly` unless overridden.
 *
 * @stability unstable
 * @category security
 * @since 4.0.0
 */
export const securitySetCookie = (self, value, options) => HttpEffect.appendPreResponseHandler((_req, response) => Effect.orDie(Response.setCookie(response, self.key, stringOrRedacted(value), {
  secure: true,
  httpOnly: true,
  ...options
})));
// -----------------------------------------------------------------------------
// Internal
// -----------------------------------------------------------------------------
const basicScheme = "Basic";
function getAuthorizationCredential(authorization, scheme) {
  const schemeLength = scheme.length;
  // RFC 9110, Section 11.1: schemes are case-insensitive and credentials follow 1*SP.
  // https://www.rfc-editor.org/rfc/rfc9110.html#section-11.1
  if (authorization === undefined || authorization.length <= schemeLength || authorization.charCodeAt(schemeLength) !== 32 || authorization.slice(0, schemeLength).toLowerCase() !== scheme.toLowerCase()) {
    return undefined;
  }
  let credentialStart = schemeLength + 1;
  while (authorization.charCodeAt(credentialStart) === 32) {
    credentialStart++;
  }
  return credentialStart === authorization.length ? undefined : authorization.slice(credentialStart);
}
const registerHandler = (self, identifier, handler, isRaw, options) => {
  if (!Object.hasOwn(self.group.endpoints, identifier)) {
    throw new Error(`HttpApiEndpoint "${identifier}" not found in HttpApiGroup "${self.group.identifier}"`);
  }
  if (self.handlers.has(identifier)) {
    throw new Error(`Handler for HttpApiEndpoint "${identifier}" is already registered in HttpApiGroup "${self.group.identifier}"`);
  }
  const endpoint = self.group.endpoints[identifier];
  self.handlers.set(identifier, {
    endpoint,
    handler,
    isRaw,
    uninterruptible: options?.uninterruptible ?? false
  });
  return self;
};
const HandlersProto = {
  [HandlersTypeId]: HandlersTypeId,
  pipe() {
    return pipeArguments(this, arguments);
  },
  handle(identifier, handler, options) {
    return registerHandler(this, identifier, handler, false, options);
  },
  handleAll(handlers) {
    for (const [identifier, entry] of Object.entries(handlers)) {
      const handler = typeof entry === "function" ? entry : entry.handler;
      const options = typeof entry === "function" ? undefined : entry.options;
      registerHandler(this, identifier, handler, false, options);
    }
    return this;
  },
  handleRaw(identifier, handler, options) {
    return registerHandler(this, identifier, handler, true, options);
  }
};
const makeHandlers = group => {
  const self = Object.create(HandlersProto);
  self.group = group;
  self.handlers = new Map();
  return self;
};
function buildPayloadDecoders(payloadMap, options) {
  const result = new Map();
  payloadMap.forEach(({
    encoding,
    schemas
  }, contentType) => {
    if (encoding._tag === "Stream") {
      const schema = schemas[0];
      result.set(contentType, {
        _tag: "Stream",
        maxBytes: schema.maxBytes === undefined ? undefined : ByteSize.toNumberUnsafe(schema.maxBytes),
        decode: makePayloadStreamDecoder(schema, options)
      });
      return;
    }
    const schema = Schema.Union(schemas);
    const decode = Schema.decodeUnknownEffect(encoding._tag === "FormUrlEncoded" ? Schema.toCodecArrayFromSingle(schema) : schema, options);
    if (encoding._tag === "Multipart") {
      result.set(contentType, {
        _tag: "Multipart",
        mode: encoding.mode,
        limits: encoding.limits,
        decode
      });
    } else {
      result.set(contentType, {
        _tag: encoding._tag,
        decode,
        nullOnEmpty: schemas.some(s => SchemaAST.isNull(SchemaAST.toEncoded(s.ast)))
      });
    }
  });
  return result;
}
function decodePayload(payloadBy, httpRequest, query) {
  const hasBody = HttpMethod.hasBody(httpRequest.method);
  const contentType = hasBody ? MediaType.normalize(httpRequest.headers["content-type"] ?? "application/json") : "application/x-www-form-urlencoded";
  const existing = payloadBy.get(contentType);
  if (!existing) {
    return Response.text(`Unsupported content-type: ${contentType}`, {
      status: 415
    });
  }
  if (existing._tag === "Stream") {
    if (existing.maxBytes !== undefined && Number(httpRequest.headers["content-length"]) > existing.maxBytes) {
      return payloadTooLargeResponse;
    }
    // The stream can be pulled after the handler returns, inside a streaming
    // response, so it carries the element schema's services with it.
    return Effect.map(Effect.context(), context => Stream.provideContext(existing.decode(httpRequest), context));
  }
  const {
    _tag,
    decode
  } = existing;
  switch (_tag) {
    case "Multipart":
      {
        if (existing.mode === "buffered") {
          let eff = Effect.orDie(httpRequest.multipart);
          if (existing.limits) {
            eff = Effect.provideContext(eff, Multipart.limitsServices(existing.limits));
          }
          return Effect.flatMap(eff, decode);
        }
        return Effect.succeed(existing.limits ? Stream.provideContext(httpRequest.multipartStream, Multipart.limitsServices(existing.limits)) : httpRequest.multipartStream);
      }
    case "Json":
      return Effect.flatMap(Effect.orDie(httpRequest.text), text => {
        if (text === "") {
          return decode(existing.nullOnEmpty ? null : undefined);
        }
        try {
          return decode(JSON.parse(text));
        } catch {
          return Effect.fail(new Schema.SchemaError(new SchemaIssue.InvalidValue({
            message: "Expected a valid JSON body"
          })));
        }
      });
    case "Text":
      return Effect.flatMap(Effect.orDie(httpRequest.text), decode);
    case "FormUrlEncoded":
      {
        const source = hasBody ? Effect.map(Effect.orDie(httpRequest.urlParamsBody), UrlParams.toRecord) : Effect.succeed(query);
        return Effect.flatMap(source, decode);
      }
    case "Uint8Array":
      return Effect.flatMap(Effect.map(Effect.orDie(httpRequest.arrayBuffer), buffer => new Uint8Array(buffer)), decode);
  }
}
const payloadTooLargeResponse = /*#__PURE__*/Response.empty({
  status: 413,
  headers: {
    connection: "close"
  }
});
// The handler pulls the body itself, so nothing is read ahead of it. Body read
// failures stay defects, as they are for buffered payloads.
function makePayloadStreamDecoder(schema, options) {
  const maxBytes = schema.maxBytes;
  const readBody = request => {
    const body = Stream.orDie(request.stream);
    return maxBytes === undefined ? body : limitBytes(body, maxBytes);
  };
  if (HttpApiSchema.isStreamUint8Array(schema)) {
    return readBody;
  }
  const decodeElement = Schema.decodeUnknownEffect(Schema.toCodecJson(schema.schema), options);
  const maxElementBytes = schema.maxElementBytes;
  const elementTooLarge = new HttpApiPayloadTooLarge({
    limit: "maxElementBytes",
    size: maxElementBytes
  });
  const maxLineBytes = ByteSize.toNumberUnsafe(maxElementBytes);
  return request => readBody(request).pipe(Stream.pipeThroughChannel(Ndjson.decode({
    ignoreEmptyLines: true,
    maxLineBytes
  })), Stream.mapEffect(json => decodeElement(json)), Stream.mapError(error => {
    if (HttpApiPayloadTooLarge.is(error)) return error;
    if (!Ndjson.isNdjsonError(error)) return new HttpApiSchemaError({
      kind: "Payload",
      cause: error
    });
    if (error.reason === "LineTooLarge") return elementTooLarge;
    return new HttpApiSchemaError({
      kind: "Payload",
      cause: ndjsonSchemaError(error)
    });
  }));
}
// `JSON.stringify` found no JSON representation for an encoded element
const isNdjsonPackError = error => Ndjson.isNdjsonError(error) && error.kind === "Pack";
const ndjsonSchemaError = error => new Schema.SchemaError(new SchemaIssue.InvalidValue({
  message: error.reason === "InvalidUtf8" ? "Expected valid UTF-8" : error.unterminated ? "Expected a valid JSON line, got an unterminated final line" : "Expected a valid JSON line"
}));
function limitBytes(self, maxBytes) {
  const limit = ByteSize.toNumberUnsafe(maxBytes);
  const error = new HttpApiPayloadTooLarge({
    limit: "maxBytes",
    size: maxBytes
  });
  return Stream.suspend(() => {
    let total = 0;
    return Stream.mapArrayEffect(self, chunks => {
      for (const chunk of chunks) total += chunk.length;
      return total > limit ? Effect.fail(error) : Effect.succeed(chunks);
    });
  });
}
function handlerToHttpEffect(api, group, endpoint, context, handler, isRaw) {
  const annotations = Context.merge(Context.merge(api.annotations, group.annotations), endpoint.annotations);
  const options = HttpApi.getSlotParseOptions(annotations);
  const encodeSuccess = Schema.encodeUnknownEffect(makeSuccessSchema(endpoint, options.headers), options.success);
  const encodeError = Schema.encodeUnknownEffect(makeErrorSchema(endpoint, options.headers), options.error);
  const decodeParams = UndefinedOr.map(endpoint.params, schema => Schema.decodeUnknownEffect(schema, options.params));
  const decodeHeaders = UndefinedOr.map(endpoint.headers, schema => Schema.decodeUnknownEffect(schema, options.headers));
  const decodeQuery = UndefinedOr.map(endpoint.query, schema => Schema.decodeUnknownEffect(Schema.toCodecArrayFromSingle(schema), options.query));
  const encodeStream = makeStreamEncoder(endpoint, options.success);
  const encodeWithHeaders = makeWithHeadersEncoder(endpoint, options.success, options.headers);
  const upgrade = getUpgradeSuccessSchema(endpoint);
  // The handler of a mixed endpoint may decline the upgrade and return one of the other successes.
  const upgradeOnly = upgrade !== undefined && endpoint.success.size === 1;
  const encodeUpgradeHeaders = UndefinedOr.map(upgrade?.headers, schema => Schema.encodeUnknownEffect(schema, options.headers));
  const shouldParsePayload = endpoint.payload.size > 0 && !isRaw;
  const payloadBy = shouldParsePayload ? buildPayloadDecoders(endpoint.payload, options.payload) : undefined;
  const redactedNames = HttpApi.getEndpointRedactedNames(api, group, endpoint);
  const effect = applyMiddleware(group, endpoint, context, Effect.gen(function* () {
    const fiber = Fiber.getCurrent();
    const context = fiber.context;
    const httpRequest = Context.getUnsafe(context, HttpServerRequest);
    const routeContext = Context.getUnsafe(context, HttpRouter.RouteContext);
    const query = Context.getUnsafe(context, Request.ParsedSearchParams);
    const request = {
      request: httpRequest,
      endpoint,
      group
    };
    if (decodeParams) {
      request.params = yield* HttpApiSchemaError.wrap("Params", decodeParams(routeContext.params));
    }
    if (decodeHeaders) {
      request.headers = yield* HttpApiSchemaError.wrap("Headers", decodeHeaders(httpRequest.headers));
    }
    if (decodeQuery) {
      request.query = yield* HttpApiSchemaError.wrap("Query", decodeQuery(query));
    }
    let upgraded = false;
    if (upgrade !== undefined) {
      if (!isUpgradeRequest(httpRequest, upgrade.protocol)) {
        return upgradeRequired(upgrade.protocol);
      }
      request.upgrade = options => Effect.suspend(() => {
        upgraded = true;
        return Effect.orDie(encodeUpgradeHeaders === undefined ? httpRequest.upgrade : Effect.flatMap(HttpApiSchemaError.wrap("ResponseHeaders", encodeUpgradeHeaders(options?.headers)), headers => httpRequest.upgradeWith({
          headers: headers
        })));
      });
    }
    if (payloadBy) {
      const result = decodePayload(payloadBy, httpRequest, query);
      if (Response.isHttpServerResponse(result)) {
        return result;
      }
      if (result !== undefined) {
        request.payload = yield* HttpApiSchemaError.wrap("Payload", result);
      }
    }
    let response = yield* handler(request);
    if (Response.isHttpServerResponse(response)) {
      return response;
    }
    if (upgradeOnly || upgraded) {
      if (response !== undefined && !upgradeOnly) {
        return yield* Effect.die(new Error("Cannot return a success value after calling upgrade()"));
      }
      // The server replaces this with the 101 once the connection is upgraded.
      return Response.empty();
    }
    let responseHeaders;
    if (encodeWithHeaders !== undefined && HttpApiSchema.isWithHeadersValue(response)) {
      responseHeaders = response.headers;
      response = response.body;
    }
    const encoded = yield* HttpApiSchemaError.wrap("Body", encodeStream?.(response, context) ?? (responseHeaders !== undefined ? encodeWithHeaders.encodeBody(response) : encodeSuccess(response)));
    if (encodeWithHeaders === undefined || responseHeaders === undefined) return encoded;
    const encodedHeaders = yield* HttpApiSchemaError.wrap("ResponseHeaders", encodeWithHeaders.encodeHeaders.get(encoded.status)(responseHeaders));
    return Response.setHeaders(encoded, encodedHeaders);
  })).pipe(Effect.withErrorReporting, Effect.catch(error => {
    if (HttpApiSchemaError.is(error) || HttpApiPayloadTooLarge.is(error)) return Effect.die(error);
    return Effect.catch(encodeError(error), schemaError => Respondable.isRespondable(error) ? Respondable.toResponse(error) : Effect.die(schemaError));
  }), Effect.provideContext(context));
  if (redactedNames === undefined) return effect;
  // Added before middleware and decoding run, so their failures are redacted too.
  return Effect.withFiber(fiber => {
    addRedactedNamesUnsafe(fiber.context, redactedNames.query, redactedNames.headers);
    return effect;
  });
}
/**
 * @internal
 */
export function handlerToRoute(api, group, handler, context) {
  const endpoint = handler.endpoint;
  const path = HttpApiPath.toRouterPath(endpoint.path, endpoint.params);
  const redactedParams = HttpApi.getEndpointRedactedParams(api, group, endpoint);
  return HttpRouter.route(endpoint.method, path, handlerToHttpEffect(api, group, endpoint, context, handler.handler, handler.isRaw), {
    uninterruptible: handler.uninterruptible,
    redactedParams: redactedParams.all ? [...redactedParams.names, ...RedactedPath.allParamNames(path)] : redactedParams.names
  });
}
const applyMiddleware = (group, endpoint, context, handler) => {
  const options = {
    group,
    endpoint
  };
  for (const key_ of endpoint.middlewares) {
    const key = key_;
    const service = Context.getUnsafe(context, key);
    const apply = HttpApiMiddleware.isSecurity(key) ? makeSecurityMiddleware(key, service) : service;
    handler = apply(handler, options);
  }
  return handler;
};
const securityMiddlewareCache = /*#__PURE__*/new WeakMap();
const makeSecurityMiddleware = (key, service) => {
  const cached = securityMiddlewareCache.get(service);
  if (cached !== undefined) {
    return cached;
  }
  const entries = Object.entries(key.security).map(([securityKey, security]) => ({
    decode: securityDecode(security),
    middleware: service[securityKey]
  }));
  if (entries.length === 0) {
    return Function.identity;
  }
  const middleware = Effect.fnUntraced(function* (handler, options) {
    handler = Effect.mapError(handler, error => new HandlerError(error));
    let lastResult;
    for (let i = 0; i < entries.length; i++) {
      const {
        decode,
        middleware
      } = entries[i];
      const result = yield* Effect.result(Effect.flatMap(decode, credential => middleware(handler, {
        credential,
        endpoint: options.endpoint,
        group: options.group
      })));
      if (Result.isFailure(result)) {
        if (isHandlerError(result.failure)) {
          return yield* Effect.fail(result.failure.error);
        }
        lastResult = result;
        continue;
      }
      return result.success;
    }
    return yield* Effect.fromResult(lastResult);
  });
  securityMiddlewareCache.set(service, middleware);
  return middleware;
};
const HandlerErrorTypeId = "~effect/http-api/HttpApiBuilder/HandlerError";
class HandlerError {
  [HandlerErrorTypeId] = HandlerErrorTypeId;
  error;
  constructor(error) {
    this.error = error;
  }
}
const isHandlerError = value => hasProperty(value, HandlerErrorTypeId);
const $HttpServerResponse = /*#__PURE__*/Schema.declare(Response.isHttpServerResponse);
function makeWithHeadersEncoder(endpoint, options, headersOptions) {
  const encodeHeaders = new Map();
  const bodySchemas = [];
  for (const schema of endpoint.success) {
    if (!HttpApiSchema.isWithHeaders(schema)) continue;
    encodeHeaders.set(HttpApiSchema.getStatusSuccessSchema(schema), Schema.encodeUnknownEffect(schema.headers, headersOptions));
    if (!HttpApiSchema.isStreamSchema(schema.schema)) {
      bodySchemas.push(toResponseSuccessSchema(schema, headersOptions));
    }
  }
  if (encodeHeaders.size === 0) return undefined;
  // Branded response bodies encode against the header-carrying members only, so
  // the encoded status always has a matching header schema.
  const bodySchema = bodySchemas.length === 0 ? Schema.Never : bodySchemas.length === 1 ? bodySchemas[0] : Schema.Union(bodySchemas);
  return {
    encodeBody: Schema.encodeUnknownEffect(bodySchema, options),
    encodeHeaders
  };
}
function makeStreamEncoder(endpoint, options) {
  const successSchema = getStreamSuccessSchema(endpoint);
  if (successSchema === undefined) {
    return undefined;
  }
  const streamSchema = successSchema.body;
  const hasBuffered = hasBufferedSuccess(endpoint);
  const status = HttpApiSchema.getStatusSuccessSchema(successSchema.schema);
  const contentType = streamSchema.contentType;
  const encodeBody = makeStreamBodyEncoder(streamSchema, options);
  return (response, context) => {
    if (!Stream.isStream(response)) {
      return hasBuffered ? undefined : new Schema.SchemaError(new SchemaIssue.InvalidValue({
        message: "Expected a streaming response"
      }));
    }
    return Effect.succeed(Response.stream(Stream.provideContext(encodeBody(response), context), {
      status,
      contentType
    }));
  };
}
function makeStreamBodyEncoder(streamSchema, options) {
  if (HttpApiSchema.isStreamUint8Array(streamSchema)) {
    return stream => stream;
  }
  if (HttpApiSchema.isStreamNdjson(streamSchema)) {
    const encodeElements = Schema.encodeUnknownEffect(Schema.NonEmptyArray(Schema.toCodecJson(streamSchema.schema)), options);
    // There is no error schema, so a bad element aborts the response
    return stream => stream.pipe(Stream.mapArrayEffect(elements => Effect.orDie(encodeElements(elements))), Stream.pipeThroughChannel(Ndjson.encode()), Stream.catchIf(isNdjsonPackError, Stream.die));
  }
  const sseEncoder = makeSseEncoder(streamSchema, options);
  const keepAlive = streamSchema.keepAlive;
  if (keepAlive === undefined) {
    return stream => encodeSseStream(stream, sseEncoder);
  }
  const keepAliveComments = Stream.tick(keepAlive).pipe(Stream.drop(1), Stream.map(() => keepAliveComment));
  return stream => Stream.merge(encodeSseStream(stream, sseEncoder), keepAliveComments, {
    haltStrategy: "left"
  });
}
const keepAliveComment = /*#__PURE__*/new TextEncoder().encode(": keepalive\n\n");
function getUpgradeSuccessSchema(endpoint) {
  for (const schema of endpoint.success) {
    if (HttpApiSchema.isUpgrade(schema)) return schema;
  }
}
// RFC 9110 §7.8: `Upgrade` only applies with an `upgrade` connection option.
const isUpgradeRequest = (request, protocol) => request.headers.upgrade?.toLowerCase() === protocol.toLowerCase() && /(?:^|,)\s*upgrade\s*(?:,|$)/i.test(request.headers.connection ?? "");
const upgradeRequired = protocol => Response.empty({
  status: 426,
  headers: {
    connection: "Upgrade",
    upgrade: protocol
  }
});
function getStreamSuccessSchema(endpoint) {
  for (const schema of endpoint.success) {
    const body = HttpApiSchema.isWithHeaders(schema) ? schema.schema : schema;
    if (HttpApiSchema.isStreamSchema(body)) {
      return {
        schema,
        body
      };
    }
  }
}
function hasBufferedSuccess(endpoint) {
  for (const schema of endpoint.success) {
    const body = HttpApiSchema.isWithHeaders(schema) ? schema.schema : schema;
    if (Schema.isSchema(body) && !HttpApiSchema.isStreamSchema(body)) return true;
  }
  return endpoint.success.size === 0;
}
function makeSseEncoder(streamSchema, options) {
  const CauseSchema = Schema.toCodecJson(Schema.Cause(streamSchema.error, Schema.Defect()));
  return {
    sseMode: streamSchema.sseMode,
    encodeEvents: Schema.encodeUnknownEffect(Schema.Array(streamSchema.events), options),
    encodeCause: Schema.encodeUnknownEffect(Schema.fromJsonString(CauseSchema), options)
  };
}
function encodeSseStream(stream, encoder) {
  return stream.pipe(encoder.sseMode === "data" ? Stream.map(value => ({
    id: undefined,
    event: "message",
    data: value
  })) : Function.identity, Stream.mapArrayEffect(chunk => Effect.orDie(encoder.encodeEvents(chunk))), Stream.catchCause(cause => Stream.fromEffect(encodeFailureEvent(cause, encoder))), Stream.map(renderSseEvent), Stream.encodeText);
}
function encodeFailureEvent(cause, encoder) {
  return encoder.encodeCause(cause).pipe(Effect.orDie, Effect.map(encodedCause => ({
    id: undefined,
    event: reservedStreamFailureEvent,
    data: encodedCause
  })));
}
const reservedStreamFailureEvent = "effect/http-api/stream/failure";
function renderSseEvent(event) {
  return Sse.encoder.write({
    _tag: "Event",
    event: event.event,
    id: event.id,
    data: event.data
  });
}
const toResponseSuccessSchema = /*#__PURE__*/toResponseSchema(HttpApiSchema.getStatusSuccessSchema);
const toResponseErrorSchemaPlain = /*#__PURE__*/toResponseSchema(HttpApiSchema.getStatusErrorSchema);
function toResponseErrorSchema(schema, headersOptions) {
  if (!HttpApiSchema.isWithHeaders(schema)) return toResponseErrorSchemaPlain(schema, headersOptions);
  return toWithHeadersResponseSchema({
    schema,
    status: HttpApiSchema.getStatusErrorSchema(schema),
    encoding: HttpApiSchema.getResponseEncodingSchema(schema),
    body: schema.schema,
    headers: schema.headers,
    headersOptions,
    toPair: value => value
  });
}
function makeSuccessSchema(endpoint, headersOptions) {
  const schemas = [];
  for (const schema of HttpApiEndpoint.getSuccessSchemas(endpoint)) {
    // The 101 is written by the transport, so the upgrade has no response encoder.
    if (HttpApiSchema.isUpgrade(schema)) continue;
    schemas.push(toResponseSuccessSchema(schema, headersOptions));
  }
  return schemas.length === 1 ? schemas[0] : Schema.Union(schemas);
}
function makeErrorSchema(endpoint, headersOptions) {
  const schemas = HttpApiEndpoint.getErrorSchemas(endpoint).map(schema => toResponseErrorSchema(schema, headersOptions));
  if (schemas.length === 0) return Schema.Never;
  return schemas.length === 1 ? schemas[0] : Schema.Union(schemas);
}
function toResponseSchema(getStatus) {
  // WithHeaders wrappers share a single declaration AST, so they are cached by instance
  const cache = new WeakMap();
  return (schema, headersOptions) => {
    const withHeaders = HttpApiSchema.getWithHeadersAnnotation(schema.ast);
    if (withHeaders !== undefined) {
      // Depends on the endpoint's header options, so it is not cached
      return toWithHeadersResponseSchema({
        schema: Schema.toType(schema),
        status: getStatus(withHeaders.body),
        encoding: HttpApiSchema.getResponseEncoding(withHeaders.body.ast),
        body: withHeaders.bodyCodec,
        headers: withHeaders.headersCodec,
        headersOptions,
        toPair: withHeaders.transformation.encode
      });
    }
    const key = HttpApiSchema.isWithHeaders(schema) ? schema : schema.ast;
    const cached = cache.get(key);
    if (cached !== undefined) {
      return cached;
    }
    const bodySchema = HttpApiSchema.isWithHeaders(schema) ? schema.schema : schema;
    const responseSchema = $HttpServerResponse.pipe(Schema.decodeTo(bodySchema, getResponseTransformation(getStatus, schema)));
    cache.set(key, responseSchema);
    return responseSchema;
  };
}
function getResponseTransformation(getStatus, schema) {
  const bodySchema = HttpApiSchema.isWithHeaders(schema) ? schema.schema : schema;
  const encode = getResponseEncode(getStatus(schema), HttpApiSchema.getResponseEncodingSchema(schema), HttpApiSchema.isNoContent(bodySchema.ast));
  return SchemaTransformation.transformEffect({
    decode: (input, options) => Effect.fail(new SchemaIssue.Forbidden({
      message: "Encode only schema"
    }, input, options)),
    encode
  });
}
// Encodes the body with the options passed to the schema and the headers with
// the headers slot options.
function toWithHeadersResponseSchema(options) {
  const encodeBody = Schema.encodeUnknownEffect(options.body);
  const encodeHeaders = Schema.encodeUnknownEffect(options.headers, options.headersOptions);
  const encodeResponse = getResponseEncode(options.status, options.encoding, HttpApiSchema.isNoContent(options.body.ast));
  const toIssue = error => error.issue;
  const transformation = SchemaTransformation.transformEffect({
    decode: (input, options) => Effect.fail(new SchemaIssue.Forbidden({
      message: "Encode only schema"
    }, input, options)),
    encode: (value, parseOptions) => {
      const pair = options.toPair(value);
      return encodeBody(pair.body, parseOptions).pipe(Effect.mapError(toIssue), Effect.flatMap(body => encodeResponse(body, parseOptions)), Effect.flatMap(response => Effect.map(Effect.mapError(encodeHeaders(pair.headers), toIssue), headers => Response.setHeaders(response, headers))));
    }
  });
  return $HttpServerResponse.pipe(Schema.decodeTo(options.schema, transformation));
}
function getResponseEncode(status, encoding, isNoContent) {
  switch (encoding._tag) {
    case "Json":
      {
        return (e, options) => {
          if (e === undefined || isNoContent) {
            return Effect.succeed(Response.empty({
              status
            }));
          }
          try {
            const s = JSON.stringify(e);
            return Effect.succeed(Response.text(s, {
              status,
              contentType: encoding.contentType
            }));
          } catch {
            return Effect.fail(new SchemaIssue.InvalidValue({
              expected: "a JSON-serializable response body"
            }, e, options));
          }
        };
      }
    case "Text":
      return e => Effect.succeed(Response.text(e, {
        status,
        contentType: encoding.contentType
      }));
    case "Uint8Array":
      return e => Effect.succeed(Response.uint8Array(e, {
        status,
        contentType: encoding.contentType
      }));
    case "FormUrlEncoded":
      return e => Effect.succeed(Response.urlParams(e, {
        status
      }).pipe(Response.setHeader("content-type", encoding.contentType)));
  }
}
//# sourceMappingURL=HttpApiBuilder.js.map