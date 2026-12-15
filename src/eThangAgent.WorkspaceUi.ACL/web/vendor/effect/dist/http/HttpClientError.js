/**
 * Typed failure model for Effect HTTP client operations.
 *
 * HTTP clients wrap request construction, transport, status-code validation, and
 * response decoding failures in `HttpClientError`. The wrapper keeps the failed
 * request and the specific failure reason together, so callers can handle client
 * failures uniformly while still matching on the reason `_tag` for retry
 * policy, logging, metrics, and user-facing messages.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Cause from "../Cause.js";
import * as Data from "../Data.js";
import { hasProperty } from "../Predicate.js";
import * as Schema from "../Schema.js";
import { currentClientPath, redactClientPath } from "./internal/clientPath.js";
import * as UrlParams from "./UrlParams.js";
const TypeId = "~effect/http/HttpClientError";
/**
 * Returns `true` when a value is an `HttpClientError`.
 *
 * @stability unstable
 * @category guards
 * @since 4.0.0
 */
export const isHttpClientError = u => hasProperty(u, TypeId);
/**
 * Error wrapper for HTTP client failures, exposing the failed request and the optional response through its `reason`.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class HttpClientError extends /*#__PURE__*/Data.TaggedError("HttpClientError") {
  constructor(props) {
    if ("cause" in props.reason) {
      super({
        ...props,
        cause: props.reason.cause
      });
    } else {
      super(props);
    }
  }
  /**
   * Marks this value as an HTTP client error for runtime guards.
   *
   * @stability unstable
   * @since 4.0.0
   */
  [TypeId] = TypeId;
  /**
   * HTTP request associated with the client failure.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get request() {
    return this.reason.request;
  }
  /**
   * HTTP response associated with the client failure, when one was received.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get response() {
    return "response" in this.reason ? this.reason.response : undefined;
  }
  get message() {
    return this.reason.message;
  }
  toJSON() {
    const json = super.toJSON();
    // A copy of the reason's cause, which `InvalidUrlError` keeps out of its JSON.
    if (this.reason._tag === "InvalidUrlError") delete json.cause;
    return json;
  }
}
const formatReason = tag => tag.endsWith("Error") ? tag.slice(0, -5) : tag;
const formatMessage = (reason, description, info) => description ? `${reason}: ${description} (${info})` : `${reason} error (${info})`;
// Both maps live outside the objects they describe, so structural `Equal` and
// `Hash` don't see them, and neither is keyed on a request, which callers
// reuse across executions under different names.
//
// `responseRedactedNames` holds the `UrlParams.CurrentRedactedNames` of the
// fiber that executed a request, keyed on the response the runner produced and
// on the wrapper `HttpClient.make` returns for it. A runner may return one
// response to several executions, so an entry only grows.
//
// `redactedUrls` holds the URL of each reason, redacted when the reason was
// created, because the fiber that renders an error later, such as a span
// exporter, may not have the names of the request. An entry only ever gets more
// redacted: the current fiber may be unrelated to the request when a transport
// callback creates the error, so its names add redaction and never decide it.
const responseRedactedNames = /*#__PURE__*/new WeakMap();
const responseRedactedPaths = /*#__PURE__*/new WeakMap();
const redactedUrls = /*#__PURE__*/new WeakMap();
const addRedactedNames = (reason, names, paths) => {
  let url = redactedUrls.get(reason);
  if (url === undefined) return;
  if (names !== undefined) url = UrlParams.redactUrl(url, names);
  for (const path of paths ?? []) url = redactClientPath(url, path);
  redactedUrls.set(reason, url);
};
/** @internal */
export const addResponseRedactedNames = (response, names, path) => {
  const existing = responseRedactedNames.get(response);
  responseRedactedNames.set(response, existing === undefined ? names : [...existing, ...names]);
  if (path?.redacted !== undefined) {
    responseRedactedPaths.set(response, [...(responseRedactedPaths.get(response) ?? []), path]);
  }
};
/**
 * Adds the names of the executing fiber to the errors a runner failed with,
 * once the failure is back on that fiber.
 *
 * @internal
 */
export const addFailureRedactedNames = (cause, names, path) => {
  for (const reason of cause.reasons) {
    if (Cause.isFailReason(reason) && isHttpClientError(reason.error)) {
      addRedactedNames(reason.error.reason, names, path && [path]);
    }
  }
};
const ReasonError = tag => {
  class Base extends Data.TaggedError(tag) {
    constructor(props) {
      super(props);
      const url = UrlParams.redactUrl(props.request.url);
      const path = currentClientPath();
      redactedUrls.set(this, path === undefined ? url : redactClientPath(url, path));
      if (props.response !== undefined) {
        addRedactedNames(this, responseRedactedNames.get(props.response), responseRedactedPaths.get(props.response));
      }
    }
  }
  return Base;
};
// Rendering adds the names of the rendering fiber to the stored URL, so it
// never redacts less than the names active at either point.
const redactedUrl = reason => UrlParams.redactUrl(redactedUrls.get(reason) ?? reason.request.url);
const formatMethodAndUrl = reason => `${reason.request.method} ${redactedUrl(reason)}`;
// Serialized reasons carry the same request and response information as the
// message, so headers, URL parameters and bodies stay out of logs. The full
// objects remain available through the `request` and `response` properties.
const reasonToJSON = (reason, json) => ({
  ...json,
  request: {
    _id: "HttpClientRequest",
    method: reason.request.method,
    url: redactedUrl(reason)
  },
  ...("response" in reason ? {
    response: {
      _id: "HttpClientResponse",
      status: reason.response.status
    }
  } : undefined)
});
/**
 * Error describing transport-level failures that occur while sending an HTTP request.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class TransportError extends /*#__PURE__*/ReasonError("TransportError") {
  /**
   * Formats the request method and URL for transport error messages.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get methodAndUrl() {
    return formatMethodAndUrl(this);
  }
  /**
   * Builds the transport error message from the optional description and request details.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get message() {
    return formatMessage(formatReason(this._tag), this.description, this.methodAndUrl);
  }
  toJSON() {
    return reasonToJSON(this, super.toJSON());
  }
}
/**
 * Error describing failures while encoding an HTTP request body.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class EncodeError extends /*#__PURE__*/ReasonError("EncodeError") {
  /**
   * Formats the request method and URL for request encoding error messages.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get methodAndUrl() {
    return formatMethodAndUrl(this);
  }
  /**
   * Builds the request encoding error message from the optional description and request details.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get message() {
    return formatMessage(formatReason(this._tag), this.description, this.methodAndUrl);
  }
  toJSON() {
    return reasonToJSON(this, super.toJSON());
  }
}
/**
 * Error describing failures while constructing a URL from an HTTP client request.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class InvalidUrlError extends /*#__PURE__*/ReasonError("InvalidUrlError") {
  /**
   * Formats the request method and URL for invalid URL error messages.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get methodAndUrl() {
    return formatMethodAndUrl(this);
  }
  /**
   * Builds the invalid URL error message from the optional description and request details.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get message() {
    return formatMessage(formatReason(this._tag), this.description, this.methodAndUrl);
  }
  toJSON() {
    // The cause holds the URL as sent, which may include a redacted path param.
    const {
      cause: _,
      ...rest
    } = reasonToJSON(this, super.toJSON());
    return rest;
  }
}
/**
 * Response error for HTTP responses rejected because of their status code.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class StatusCodeError extends /*#__PURE__*/ReasonError("StatusCodeError") {
  /**
   * Formats the request method and URL for status code error messages.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get methodAndUrl() {
    return formatMethodAndUrl(this);
  }
  /**
   * Builds the status code error message from the response status, optional description, and request details.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get message() {
    const info = `${this.response.status} ${this.methodAndUrl}`;
    return formatMessage(formatReason(this._tag), this.description, info);
  }
  toJSON() {
    return reasonToJSON(this, super.toJSON());
  }
}
/**
 * Response error for failures while decoding an HTTP response, including a
 * response with an undeclared status.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class DecodeError extends /*#__PURE__*/ReasonError("DecodeError") {
  /**
   * Formats the request method and URL for response decoding error messages.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get methodAndUrl() {
    return formatMethodAndUrl(this);
  }
  /**
   * Builds the response decoding error message from the response status, optional description, and request details.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get message() {
    const info = `${this.response.status} ${this.methodAndUrl}`;
    return formatMessage(formatReason(this._tag), this.description, info);
  }
  toJSON() {
    return reasonToJSON(this, super.toJSON());
  }
}
/**
 * Response error for operations that expected a response body but received an empty body.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class EmptyBodyError extends /*#__PURE__*/ReasonError("EmptyBodyError") {
  /**
   * Formats the request method and URL for empty response body error messages.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get methodAndUrl() {
    return formatMethodAndUrl(this);
  }
  /**
   * Builds the empty body error message from the response status, optional description, and request details.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get message() {
    const info = `${this.response.status} ${this.methodAndUrl}`;
    return formatMessage(formatReason(this._tag), this.description, info);
  }
  toJSON() {
    return reasonToJSON(this, super.toJSON());
  }
}
/**
 * Schema for serializable HTTP client errors, preserving the specific error kind
 * and cause.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export class HttpClientErrorSchema extends /*#__PURE__*/Schema.Error(TypeId)({
  _tag: /*#__PURE__*/Schema.tag("HttpError"),
  kind: /*#__PURE__*/Schema.Literals(["EncodeError", "DecodeError", "TransportError", "InvalidUrlError", "StatusCodeError", "EmptyBodyError"]),
  cause: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Defect())
}) {
  /**
   * Builds the serializable schema representation for an HTTP client error.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static fromHttpClientError(error) {
    return new HttpClientErrorSchema({
      _tag: "HttpError",
      kind: error.reason._tag,
      cause: error.reason
    });
  }
  get message() {
    const message = hasProperty(this.cause, "message") ? this.cause.message : undefined;
    return typeof message === "string" && message !== "" ? message : this.kind;
  }
}
//# sourceMappingURL=HttpClientError.js.map