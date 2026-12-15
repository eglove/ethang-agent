/**
 * Runs Effect HTTP server handlers at platform boundaries.
 *
 * This module turns effects that produce `HttpServerResponse` values into Web
 * `Request` handlers and other server adapters. It also applies middleware,
 * converts failures into responses, runs hooks before a response is sent, and
 * manages request scopes for streamed responses.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Cause from "../Cause.js";
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import * as Fiber from "../Fiber.js";
import { constVoid, dual } from "../Function.js";
import { contA, contE } from "../internal/core.js";
import { effectIsExit, fiberEnterUninterruptibleUnsafe, reportCauseUnsafe } from "../internal/effect.js";
import { isSchemaError } from "../internal/schemaError.js";
import * as Layer from "../Layer.js";
import * as Scope from "../Scope.js";
import * as Stream from "../Stream.js";
import { nativeTracer } from "../Tracer.js";
import * as HttpBody from "./HttpBody.js";
import { isTracerDisabledUnsafe, tracer } from "./HttpMiddleware.js";
import { causeResponse, ClientAbort, HttpServerError, InternalError } from "./HttpServerError.js";
import { HttpServerRequest } from "./HttpServerRequest.js";
import * as Request from "./HttpServerRequest.js";
import { isRespondable } from "./HttpServerRespondable.js";
import * as Response from "./HttpServerResponse.js";
import * as requestState from "./internal/requestState.js";
/**
 * Runs an HTTP server effect, sends the produced response with the supplied handler, and converts failures into HTTP responses.
 * On handler failure, the request scope closes with the original cause. If the
 * response body was transferred with `scopeTransferToStream`, the scope closes
 * with the body's exit once both the request and the body have finished.
 * If the send handler returns an `HttpServerResponse`, such as the `101`
 * response of an upgraded request, middleware observes it in place of the
 * handler's response. Pre-response handlers also run on a response that
 * middleware returns without running `self`.
 *
 * **Gotchas**
 *
 * `self`, the middleware and `handleResponse` run uninterruptibly, so an
 * interrupt, which server adapters send on client disconnect and shutdown,
 * takes effect once the response is handled. Wrap `self` in
 * `Effect.interruptible` to let it be interrupted while producing the response.
 *
 * @stability unstable
 * @category combinators
 * @since 4.0.0
 */
export const toHandled = (self, handleResponse, middleware) => {
  const handleCause = (frame, cause) => {
    frame.cause = cause;
    const request = frame.request;
    return Effect.flatMapEager(causeResponse(cause), ([response, cause]) => {
      const fiber = Fiber.getCurrent();
      reportServerCauseUnsafe(fiber, cause);
      const handler = frame.preResponseHandler;
      const cont = cause.reasons.length === 0 ? Effect.succeed(response) : Effect.failCause(cause);
      if (handler === undefined) {
        ;
        request[handledSymbol] = true;
        return Effect.flatMapEager(handleResponse(request, response), () => cont);
      }
      frame.preResponseHandler = undefined;
      return Effect.flatMapEager(Effect.flatMapEager(handler(request, response), response => {
        ;
        request[handledSymbol] = true;
        return handleResponse(request, response);
      }), () => cont);
    });
  };
  const sendResponse = (frame, response) => {
    const request = frame.request;
    const handler = frame.preResponseHandler;
    if (handler === undefined) {
      ;
      request[handledSymbol] = true;
      return Effect.mapEager(handleResponse(request, response), sent => Response.isHttpServerResponse(sent) ? sent : response);
    }
    // Clear before calling the hook so recovery cannot run it again, even if it throws.
    frame.preResponseHandler = undefined;
    return Effect.flatMapEager(handler(request, response), sentResponse => {
      ;
      request[handledSymbol] = true;
      return Effect.mapEager(handleResponse(request, sentResponse), sent => Response.isHttpServerResponse(sent) ? sent : response);
    });
  };
  const withMiddleware = frame => {
    const request = frame.request;
    const responded = Effect.matchCauseEffect(self, {
      onSuccess: response => sendResponse(frame, response),
      onFailure: cause => handleCause(frame, cause)
    });
    return middleware === undefined ? responded : Effect.matchCauseEffect(tracer(middleware(responded)), {
      onFailure(cause) {
        reportServerCauseUnsafe(Fiber.getCurrent(), cause);
        return handledSymbol in request ? Effect.void : sendCause(frame, cause);
      },
      onSuccess(response) {
        return handledSymbol in request ? Effect.void : sendUnhandled(frame, response);
      }
    });
  };
  // Recover hook failures with an error response, but never retry a response write.
  const sendUnhandled = (frame, response) => Effect.catchCause(Effect.suspend(() => sendResponse(frame, response)), cause => {
    if (handledSymbol in frame.request) return Effect.failCause(cause);
    reportServerCauseUnsafe(Fiber.getCurrent(), cause);
    return sendCause(frame, cause);
  });
  const sendCause = (frame, cause) => Effect.matchCauseEffectEager(causeResponse(cause), {
    onFailure: () => handleResponse(frame.request, Response.empty({
      status: 500
    })),
    onSuccess: ([response]) => sendUnhandled(frame, response)
  });
  // Apply tracing lazily so disabled requests can use the single-frame path.
  const traced = frame => tracer(withMiddleware(frame));
  // Handle untraced requests without middleware in one continuation frame.
  // Effectful writes use `finishAfter` to restore state and close the scope.
  const finishAfter = (frame, fiber, effect) => Effect.onExitPrimitive(effect, exit => {
    fiber.setContext(frame.prev);
    return frame.finish(exit);
  }, true);
  class RequestFrame extends requestState.RequestState {
    scope;
    prev;
    request;
    cause;
    finished = false;
    transferred = false;
    bodyExit = undefined;
    constructor(scope, prev, request) {
      super();
      this.scope = scope;
      this.prev = prev;
      this.request = request;
      scope[requestScopeJoin] = this;
    }
    // Marks the request as finished and closes its scope. A transferred body
    // owns the exit, so the scope closes with the body's exit once both have finished.
    finish(exit) {
      this.finished = true;
      if (this.transferred) {
        return this.bodyExit === undefined ? undefined : Scope.closeUnsafe(this.scope, this.bodyExit);
      }
      if (scopeEjected in this.scope) return undefined;
      return Scope.closeUnsafe(this.scope, this.cause === undefined ? exit : Exit.failCause(this.cause));
    }
    finishBody(exit) {
      // A body can be transferred more than once. The first exit wins, so a
      // later transfer cannot replace it before the request finishes.
      this.bodyExit ??= exit;
      return this.finished ? Scope.close(this.scope, this.bodyExit) : Effect.void;
    }
    [contA](response, fiber) {
      const sent = sendResponse(this, response);
      // Most response writes complete synchronously.
      if (effectIsExit(sent) && sent._tag === "Success") {
        fiber.setContext(this.prev);
        const closed = this.finish(sent);
        return closed === undefined ? sent : Effect.flatMap(closed, () => sent);
      }
      return finishAfter(this, fiber, sent);
    }
    [contE](cause, fiber) {
      return finishAfter(this, fiber, handleCause(this, cause));
    }
  }
  return Effect.withFiber(fiber => {
    fiberEnterUninterruptibleUnsafe(fiber);
    const scope = Scope.makeUnsafe();
    const frame = new RequestFrame(scope, fiber.context, Context.getUnsafe(fiber.context, HttpServerRequest));
    fiber.setContext(Context.add(Context.add(frame.prev, Scope.Scope, scope), requestState.CurrentRequestState, frame));
    // The native tracer has no backend, so its spans are unobservable.
    const currentTracer = fiber.cache.tracer;
    if (middleware === undefined && (currentTracer === undefined || currentTracer === nativeTracer || isTracerDisabledUnsafe(fiber, frame.request))) {
      ;
      fiber._stack.push(frame);
      return self;
    }
    return finishAfter(frame, fiber, middleware === undefined ? traced(frame) : withMiddleware(frame));
  });
};
const handledSymbol = /*#__PURE__*/Symbol.for("effect/http/HttpEffect/handled");
// Client errors that `HttpServerRespondable.toResponseOrElse` answers with 400
// or 404. They are not reported.
const isClientError = u => !isRespondable(u) && (isSchemaError(u) || Cause.isNoSuchElementError(u));
// Both reporting paths can see the same cause. Reusing its filtered cause lets
// reporters skip the second report.
const reportableCauses = /*#__PURE__*/new WeakMap();
const reportServerCauseUnsafe = (fiber, cause) => {
  let reportable = reportableCauses.get(cause);
  if (reportable === undefined) {
    const reasons = cause.reasons.filter(reason => reason._tag !== "Fail" || !isClientError(reason.error));
    reportable = reasons.length === cause.reasons.length ? cause : Cause.fromReasons(reasons);
    reportableCauses.set(cause, reportable);
  }
  reportCauseUnsafe(fiber, reportable);
};
/**
 * Disables automatic closing for an HTTP request scope.
 *
 * **When to use**
 *
 * Use when the host must keep the scope created by `toHandled` open past the
 * response and its body, for example while background work still uses request
 * resources.
 *
 * **Details**
 *
 * Only the close that runs when the request finishes is disabled. A body
 * transferred with `scopeTransferToStream` still closes the scope when it
 * exits. If the body is not transferred anywhere, whether in the handler,
 * middleware or `handleResponse`, the scope stays open until the host closes
 * it with `Scope.close` and its chosen exit.
 *
 * **Gotchas**
 *
 * Without `scopeTransferToStream`, finishing or aborting the body does not
 * release request resources. The host must close the scope on every path,
 * including failures and interruption, or those resources can leak.
 *
 * @stability unstable
 * @category resource management
 * @since 4.0.0
 */
export const scopeDisableClose = scope => {
  ;
  scope[scopeEjected] = true;
};
/**
 * Returns a streaming server response that closes the request scope with the body stream's exit.
 *
 * **Details**
 *
 * For a request scope created by `toHandled`, the scope closes once both the
 * body stream has exited and the request has finished, including middleware
 * and tracing. If the body exits first, for example because the request
 * signal was already aborted, the close waits for the request. Any other scope
 * closes as soon as the body stream exits.
 *
 * Responses without a stream body are returned unchanged and the request scope
 * keeps its usual close.
 *
 * @stability unstable
 * @category resource management
 * @since 4.0.0
 */
export const scopeTransferToStream = response => {
  if (response.body._tag !== "Stream") {
    return response;
  }
  const fiber = Fiber.getCurrent();
  const scope = Context.getUnsafe(fiber.context, Scope.Scope);
  scopeDisableClose(scope);
  const join = scope[requestScopeJoin];
  if (join !== undefined) join.transferred = true;
  return Response.setBodyKeepHeaders(response, HttpBody.stream(Stream.onExit(response.body.stream, join === undefined ? exit => Scope.close(scope, exit) : exit => join.finishBody(exit)), response.body.contentType, response.body.contentLength));
};
const scopeEjected = /*#__PURE__*/Symbol.for("effect/http/HttpEffect/scopeEjected");
const requestScopeJoin = /*#__PURE__*/Symbol.for("effect/http/HttpEffect/requestScopeJoin");
/**
 * Registers an additional pre-response handler for the current HTTP server request.
 *
 * @stability unstable
 * @category handlers
 * @since 4.0.0
 */
export const appendPreResponseHandler = handler => withPreResponseHandler(Effect.void, handler);
/**
 * Registers a pre-response handler for the HTTP server request that owns the
 * supplied fiber context. Does nothing outside a server request.
 *
 * @stability unstable
 * @category unsafe
 * @since 4.0.0
 */
export const appendPreResponseHandlerUnsafe = requestState.appendPreResponseHandlerUnsafe;
/**
 * Runs an effect after registering a pre-response handler for the current HTTP server request.
 *
 * @stability unstable
 * @category handlers
 * @since 4.0.0
 */
export const withPreResponseHandler = /*#__PURE__*/dual(2, (self, handler) => Effect.withFiber(fiber => {
  appendPreResponseHandlerUnsafe(fiber.context, handler);
  return self;
}));
/**
 * Converts an HTTP server effect into a Web `Request` handler using the supplied base context and optional middleware.
 *
 * **Gotchas**
 *
 * The effect runs uninterruptibly by default, so aborting the request's
 * `signal` does not stop it before it produces a response. Wrap the effect in
 * `Effect.interruptible` to let an abort interrupt it.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const toWebHandlerWith = context => (self, middleware) => {
  const resolveSymbol = Symbol.for("@effect/platform/HttpApp/resolve");
  const httpApp = toHandled(self, (request, response) => {
    const withoutBody = request.method === "HEAD";
    if (!Response.omitsBody(response, withoutBody)) {
      // The transferred request scope closes when an abort interrupts the body, even if it is no longer read.
      response = scopeTransferToStream(response);
    }
    ;
    request[resolveSymbol](Response.toWeb(response, {
      withoutBody,
      context,
      signal: request.source.signal
    }));
    return Effect.void;
  }, middleware);
  return (request, _context) => new Promise(resolve => {
    let reqContext = context;
    if (Context.isContext(_context)) {
      for (const [key, value] of _context.mapUnsafe) {
        reqContext = Context.addUnsafe(reqContext, key, value);
      }
    }
    const httpServerRequest = Request.fromWeb(request);
    reqContext = Context.add(reqContext, HttpServerRequest, httpServerRequest);
    httpServerRequest[resolveSymbol] = resolve;
    const fiber = Effect.runForkWith(reqContext)(httpApp);
    const signal = request.signal;
    if (fiber.pollUnsafe() === undefined && signal) {
      const onAbort = () => fiber.interruptUnsafe(undefined, ClientAbort.annotation);
      if (signal.aborted) {
        onAbort();
      } else {
        signal.addEventListener("abort", onAbort, {
          once: true
        });
        fiber.addObserver(() => signal.removeEventListener("abort", onAbort));
      }
    }
  });
};
/**
 * Converts an HTTP server effect into a Web `Request` handler using an empty base context.
 *
 * **Gotchas**
 *
 * The effect runs uninterruptibly by default, so aborting the request's
 * `signal` does not stop it before it produces a response. Wrap the effect in
 * `Effect.interruptible` to let an abort interrupt it.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const toWebHandler = /*#__PURE__*/toWebHandlerWith(/*#__PURE__*/Context.empty());
/**
 * Builds a Web `Request` handler from a layer and handler factory, returning `handler`, `ready`, and `dispose` functions.
 *
 * **Details**
 *
 * Every call to `dispose` returns the same promise, which resolves once the
 * layer resources have been released.
 *
 * `ready()` returns a promise that resolves once the handler is installed or
 * rejects with the build error.
 *
 * Layer construction starts immediately. Requests wait for the build to finish
 * and reject with the build error if it fails.
 *
 * **Gotchas**
 *
 * The effect runs uninterruptibly by default, so aborting the request's
 * `signal` does not stop it before it produces a response. Wrap the effect in
 * `Effect.interruptible` to let an abort interrupt it.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const toWebHandlerLayerWith = (layer, options) => {
  const scope = Scope.makeUnsafe();
  let disposing;
  const dispose = () => disposing ??= Effect.runPromise(Scope.close(scope, Exit.void));
  let handlerCache;
  const readyPromise = Effect.runPromise(Effect.gen(function* () {
    const context = yield* options.memoMap ? Layer.buildWithMemoMap(layer, options.memoMap, scope) : Layer.buildWithScope(layer, scope);
    handlerCache = toWebHandlerWith(context)(yield* options.toHandler(context), options.middleware);
  }));
  // Prevent unhandled rejections at startup; ready() and requests still reject.
  readyPromise.catch(constVoid);
  const ready = () => readyPromise;
  function handler(request, context) {
    if (handlerCache) {
      return handlerCache(request, context);
    }
    return readyPromise.then(() => handlerCache(request, context));
  }
  return {
    dispose,
    ready,
    handler: handler
  };
};
/**
 * Builds a Web `Request` handler for an HTTP server effect using a layer to provide its services, returning `handler`, `ready`, and `dispose` functions.
 *
 * **Details**
 *
 * Every call to `dispose` returns the same promise, which resolves once the
 * layer resources have been released.
 *
 * `ready()` returns a promise that resolves once the handler is installed or
 * rejects with the build error.
 *
 * Layer construction starts immediately. Requests wait for the build to finish
 * and reject with the build error if it fails.
 *
 * **Gotchas**
 *
 * The effect runs uninterruptibly by default, so aborting the request's
 * `signal` does not stop it before it produces a response. Wrap the effect in
 * `Effect.interruptible` to let an abort interrupt it.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const toWebHandlerLayer = (self, layer, options) => toWebHandlerLayerWith(layer, {
  ...options,
  toHandler: () => Effect.succeed(self)
});
/**
 * Adapts a Web `Request` handler into an HTTP server effect for the current `HttpServerRequest`.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const fromWebHandler = handler => Effect.callback((resume, signal) => {
  const fiber = Fiber.getCurrent();
  const request = Context.getUnsafe(fiber.context, HttpServerRequest);
  const requestResult = Request.toWebResult(request, {
    signal,
    context: fiber.context
  });
  if (requestResult._tag === "Failure") {
    return resume(Effect.fail(new HttpServerError({
      reason: requestResult.failure
    })));
  }
  handler(requestResult.success).then(response => resume(Effect.succeed(Response.fromWeb(response))), cause => resume(Effect.fail(new HttpServerError({
    reason: new InternalError({
      cause,
      request,
      description: "HttpApp.fromWebHandler: Error in handler"
    })
  }))));
});
//# sourceMappingURL=HttpEffect.js.map