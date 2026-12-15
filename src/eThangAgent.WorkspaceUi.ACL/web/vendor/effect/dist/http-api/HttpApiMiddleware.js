/**
 * Declares middleware for schema-driven HTTP APIs.
 *
 * HTTP API middleware wraps endpoint execution on the server and, when the API
 * requires it, can also wrap requests made by generated clients. It is used for
 * cross-cutting behavior that belongs to the API contract, such as
 * authentication, authorization, logging, tracing, rate limiting,
 * request-scoped services, schema-error handling, and client request
 * decoration. This module defines the middleware service keys and helpers used
 * by `HttpApi` declarations.
 *
 * @stability unstable
 * @since 4.0.0
 */
/** @effect-diagnostics floatingEffect:skip-file */
/** @effect-diagnostics classSelfMismatch:off */
import * as Cause from "../Cause.js";
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as ErrorReporter from "../ErrorReporter.js";
import * as HttpServerRespondable from "../http/HttpServerRespondable.js";
import { getStackTraceLimit, setStackTraceLimit } from "../internal/stackTraceLimit.js";
import * as Layer from "../Layer.js";
import { hasProperty } from "../Predicate.js";
import * as SchemaIssue from "../SchemaIssue.js";
import { Scope } from "../Scope.js";
import { BadRequestProblem, HttpApiSchemaError, InternalServerErrorProblem } from "./HttpApiError.js";
import { securityEncode } from "./internal/securityEncode.js";
const TypeId = "~effect/http-api/HttpApiMiddleware";
const SecurityTypeId = "~effect/http-api/HttpApiMiddleware/Security";
/**
 * Returns `true` when an HTTP API middleware service is security middleware.
 *
 * @stability unstable
 * @category guards
 * @since 4.0.0
 */
export const isSecurity = u => hasProperty(u, SecurityTypeId);
/**
 * Creates a `Context.Service` class for an HTTP API middleware implementation.
 *
 * **When to use**
 *
 * Use when you need an HTTP API middleware service whose configuration declares
 * required services, provided services, typed error schemas, security schemes,
 * client errors, or a matching client middleware requirement.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const Service = () => (id, options) => {
  const limit = getStackTraceLimit();
  let creationError;
  if (limit !== 0) {
    setStackTraceLimit(2);
    creationError = new globalThis.Error();
    setStackTraceLimit(limit);
  }
  class Service extends Context.Service()(id) {}
  const self = Service;
  Object.defineProperty(Service, "stack", {
    get() {
      return creationError?.stack;
    }
  });
  self[TypeId] = TypeId;
  self.error = getError(options?.error);
  self.requiredForClient = options?.requiredForClient ?? false;
  if (options?.security !== undefined) {
    if (Object.keys(options.security).length === 0) {
      throw new Error("HttpApiMiddleware.Service: security object must not be empty");
    }
    self[SecurityTypeId] = SecurityTypeId;
    self.security = options.security;
  }
  return self;
};
function getError(error) {
  if (error === undefined) return new Set();
  return new Set(Array.isArray(error) ? error : [error]);
}
/**
 * Creates a middleware layer that transforms `HttpApiSchemaError` failures.
 *
 * **Details**
 *
 * The middleware catches schema errors produced while running an endpoint and uses
 * the supplied `transform` function to convert them into the middleware's declared
 * error schema.
 *
 * **Example** (Mapping schema errors to custom errors)
 *
 * ```ts import.meta.vitest
 * import { Effect, Schema, type Types } from "effect"
 * import { HttpRouter, HttpServerResponse } from "effect/http"
 * import {
 *   HttpApiEndpoint,
 *   HttpApiError,
 *   HttpApiGroup,
 *   HttpApiMiddleware
 * } from "effect/http-api"
 *
 * class CustomError extends Schema.TaggedError<CustomError>()("CustomError", {}) {}
 *
 * class ErrorHandler extends HttpApiMiddleware.Service<ErrorHandler>()("api/ErrorHandler", {
 *   error: CustomError
 * }) {}
 *
 * const messages: Array<string> = []
 * const ErrorHandlerLayer = HttpApiMiddleware.layerSchemaErrorTransform(
 *   ErrorHandler,
 *   (schemaError) =>
 *     Effect.sync(() => messages.push(`Mapping ${schemaError.kind} schema error`)).pipe(
 *       Effect.andThen(Effect.fail(new CustomError()))
 *     )
 * )
 *
 * const endpoint = HttpApiEndpoint.get("example", "/")
 * const group = HttpApiGroup.make("examples").add(endpoint)
 * const middlewareContext = {
 *   endpoint: endpoint as unknown as HttpApiEndpoint.Top,
 *   group: group as unknown as HttpApiGroup.Top
 * }
 * const Routes = HttpRouter.add(
 *   "GET",
 *   "/",
 *   Effect.gen(function*() {
 *     const applySchemaErrorTransform = yield* ErrorHandler
 *     const schemaError = yield* HttpApiError.HttpApiSchemaError.wrap(
 *       "Body",
 *       Schema.decodeUnknownEffect(Schema.String)(42)
 *     ).pipe(Effect.flip)
 *     const failingResponse = Effect.fail(schemaError as unknown as Types.unhandled)
 *     const result = yield* applySchemaErrorTransform(failingResponse, middlewareContext).pipe(
 *       Effect.match({
 *         onFailure: (error) => error instanceof CustomError ? error._tag : "UnexpectedError",
 *         onSuccess: () => "Success"
 *       })
 *     )
 *     return HttpServerResponse.text(result)
 *   })
 * ).pipe(HttpRouter.provideRequest(ErrorHandlerLayer))
 *
 * const program = Effect.acquireUseRelease(
 *   Effect.sync(() => HttpRouter.toWebHandler(Routes, { disableLogger: true })),
 *   ({ handler }) =>
 *     Effect.gen(function*() {
 *       const response = yield* Effect.promise(() => handler(new Request("http://localhost/")))
 *       const body = yield* Effect.promise(() => response.text())
 *       return body
 *     }),
 *   ({ dispose }) => Effect.promise(dispose)
 * )
 *
 * const body = await Effect.runPromise(program)
 * const result = [messages, body] // => [["Mapping Body schema error"], "CustomError"]
 * ```
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerSchemaErrorTransform = (service, transform) => Layer.succeed(service, (httpEffect, options) => Effect.catch(httpEffect, e => HttpApiSchemaError.is(e) ? transform(e, options) : Effect.fail(e)));
/**
 * Middleware that renders request decoding and response encoding failures as
 * RFC 9457 problems.
 *
 * **Details**
 *
 * It declares `HttpApiError.BadRequestProblem` at 400 and
 * `HttpApiError.InternalServerErrorProblem` at 500, so the OpenAPI document and
 * generated clients of an API using it know both responses. Provide it with
 * {@link layerProblemDetails}.
 *
 * **Example** (Opting in to problem details)
 *
 * ```ts
 * import { Layer, Schema } from "effect"
 * import { HttpApi, HttpApiBuilder, HttpApiEndpoint, HttpApiGroup, HttpApiMiddleware } from "effect/http-api"
 *
 * const Users = HttpApiGroup.make("users").add(
 *   HttpApiEndpoint.get("list", "/users", { query: { page: Schema.Number } })
 * )
 * const Api = HttpApi.make("api").add(Users).middleware(HttpApiMiddleware.ProblemDetails)
 *
 * // A request whose query fails decoding now responds with 400 and
 * // { "type": "about:blank", "title": "Bad Request", "status": 400, "detail": "Request validation failed" }
 * const ServerLive = HttpApiBuilder.layer(Api).pipe(
 *   Layer.provide(HttpApiMiddleware.layerProblemDetails())
 * )
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.0.6
 */
export class ProblemDetails extends /*#__PURE__*/Service()("effect/http-api/HttpApiMiddleware/ProblemDetails", {
  error: [BadRequestProblem, InternalServerErrorProblem]
}) {}
const formatIssues = /*#__PURE__*/SchemaIssue.makeFormatterStandardSchemaV1();
const toPathSegment = segment => {
  const key = typeof segment === "object" ? segment.key : segment;
  return typeof key === "number" ? key : String(key);
};
const toProblemIssues = error => {
  const slot = error.kind.toLowerCase();
  return formatIssues(error.cause.issue).issues.map(issue => ({
    path: [slot, ...(issue.path ?? []).map(toPathSegment)],
    message: issue.message
  }));
};
/**
 * Provides the {@link ProblemDetails} middleware.
 *
 * **Details**
 *
 * A request decoding failure becomes a `400` problem with a generic `detail`
 * and no information about the request or the schema. With
 * `includeDetails: true` the problem also carries `errors`, one entry per
 * issue with the path of the offending value prefixed by its request slot and
 * the issue message. A response encoding failure is reported to the configured
 * error reporters, as it is without the middleware, and becomes a `500`
 * problem with no detail.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.6
 */
export const layerProblemDetails = options => {
  const includeDetails = options?.includeDetails === true;
  return layerSchemaErrorTransform(ProblemDetails, error => {
    if (error.kind === "Body" || error.kind === "ResponseHeaders") {
      return Effect.andThen(ErrorReporter.report(Cause.fail(error)), HttpServerRespondable.toResponse(new InternalServerErrorProblem()));
    }
    return Effect.fail(new BadRequestProblem(includeDetails ? {
      ...requestValidationFailed,
      errors: toProblemIssues(error)
    } : requestValidationFailed));
  });
};
const requestValidationFailed = {
  detail: "Request validation failed"
};
/**
 * Provides a client-side middleware implementation for a middleware that is required by generated clients.
 *
 * **Details**
 *
 * The layer captures the surrounding services and makes the middleware available
 * through the `ForClient` service marker used by HTTP API clients.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerClient = (tag, service) => Layer.effectContext(Effect.gen(function* () {
  const services = (yield* Effect.context()).pipe(Context.omit(Scope));
  const middleware = Effect.isEffect(service) ? yield* service : service;
  return Context.makeUnsafe(new Map([[`${tag.key}/Client`, options => Effect.updateContext(middleware(options), requestContext => Context.merge(services, requestContext))]]));
}));
/**
 * Creates a client middleware layer that runs a credential effect for each request
 * and encodes its result using the declared security scheme selected by `key`.
 *
 * **When to use**
 *
 * Use to authenticate requests without repeating the scheme's encoding or API-key
 * name and location in the client.
 *
 * **Details**
 *
 * The credential effect may fail only with the middleware's `clientError`;
 * its service requirements become requirements of the layer. When `key` is a
 * union, the credential must fit every candidate scheme.
 *
 * See `HttpApiClient.securityEncode` for cookie handling and custom-header
 * redaction guidance.
 *
 * **Example** (Sending an API key from the declaration)
 *
 * ```ts
 * import { Effect, Redacted } from "effect"
 * import { HttpApiMiddleware, HttpApiSecurity } from "effect/http-api"
 *
 * class Auth extends HttpApiMiddleware.Service<Auth>()("Auth", {
 *   security: { apiKey: HttpApiSecurity.apiKey({ key: "x-api-key" }) }
 * }) {}
 *
 * const AuthClient = HttpApiMiddleware.layerClientSecurity(
 *   Auth,
 *   "apiKey",
 *   Effect.succeed(Redacted.make("secret"))
 * )
 * ```
 *
 * @see {@link layerClient} to send no credential or customize the request further, together with `HttpApiClient.securityEncode`
 * @stability unstable
 * @category layers
 * @since 4.1.8
 */
export const layerClientSecurity = (tag, key, credential) => {
  const security = tag.security[key];
  return layerClient(tag, ({
    next,
    request
  }) => Effect.flatMap(credential, value => next(securityEncode(request, security, value))));
};
//# sourceMappingURL=HttpApiMiddleware.js.map