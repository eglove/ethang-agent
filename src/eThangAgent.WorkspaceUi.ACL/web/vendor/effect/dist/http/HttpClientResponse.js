/**
 * Represents responses returned by the Effect HTTP client.
 *
 * An `HttpClientResponse` keeps the original request together with the response
 * status, headers, cookies, and body accessors from the shared incoming-message
 * model. This module includes constructors, schema-based decoders, helpers for
 * streaming response bodies, and utilities for matching or filtering by HTTP
 * status.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Effect from "../Effect.js";
import { dual } from "../Function.js";
import * as Inspectable from "../Inspectable.js";
import * as Option from "../Option.js";
import { pipeArguments } from "../Pipeable.js";
import * as Schema from "../Schema.js";
import * as Stream from "../Stream.js";
import * as Cookies from "./Cookies.js";
import * as Headers from "./Headers.js";
import * as Error from "./HttpClientError.js";
import * as HttpClientRequest from "./HttpClientRequest.js";
import * as HttpIncomingMessage from "./HttpIncomingMessage.js";
import * as internalUrlParams from "./internal/urlParams.js";
import { getWebSource, WebSourceSymbol } from "./internal/webResponse.js";
import * as UrlParams from "./UrlParams.js";
/**
 * @stability unstable
 */
export {
/**
 * Creates a decoder that reads a response JSON body and decodes it with the supplied schema.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
schemaBodyJson,
/**
 * Creates a decoder that reads response URL-encoded body parameters and decodes them with the supplied schema.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
schemaBodyUrlParams,
/**
 * Creates a decoder that validates and decodes response headers with the supplied schema.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
schemaHeaders } from "./HttpIncomingMessage.js";
/**
 * Type identifier for `HttpClientResponse` values.
 *
 * @stability unstable
 * @category type IDs
 * @since 4.0.0
 */
export const TypeId = "~effect/http/HttpClientResponse";
/**
 * Wraps a Web `Response` and its original `HttpClientRequest` as an `HttpClientResponse`.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const fromWeb = (request, source) => new WebHttpClientResponse(request, source);
/**
 * Returns the original Web `Response` of a fetch-backed `HttpClientResponse`.
 *
 * **When to use**
 *
 * Use to hand a response body to a Web API without copying it, such as
 * writing a fetched file to Cloudflare R2. The original body keeps runtime
 * capabilities, such as workerd's known length, that a stream converted from
 * `stream` does not.
 *
 * **Details**
 *
 * Returns `Some` for responses created with `fromWeb`, which includes every
 * response from `FetchHttpClient`, and `None` for other backends.
 *
 * Calling `toWeb` hands the body over: the response is no longer aborted when
 * the `HttpClientResponse` is garbage collected, so read or cancel the body
 * through the returned `Response`.
 *
 * **Gotchas**
 *
 * The body can be read once. After converting, read it from the returned
 * `Response`, not from the `HttpClientResponse`.
 *
 * After the hand-off, Effect aborts the request only when the scope of
 * `HttpClient.withScope` closes. When the request streams its body, finishing
 * or cancelling the returned body does not stop the upload; execute the
 * request with `HttpClient.withScope` and close the scope to stop it.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const toWeb = self => Option.fromUndefinedOr(getWebSource(self));
/**
 * Creates a decoder for a response's status, headers, and JSON body using the supplied schema.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const schemaJson = (schema, options) => {
  const decode = Schema.decodeEffect(Schema.toCodecJson(schema), options);
  const decodeBody = HttpIncomingMessage.schemaBodyJson(Schema.Unknown, options);
  return self => Effect.flatMap(decodeBody(self), body => decode({
    status: self.status,
    headers: self.headers,
    body: body
  }));
};
/**
 * Creates a decoder for a response's status and headers without reading a response body.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const schemaNoBody = (schema, options) => {
  const decode = Schema.decodeEffect(schema, options);
  return self => decode({
    status: self.status,
    headers: self.headers
  });
};
/**
 * Converts an effect producing an `HttpClientResponse` into a stream of response body bytes.
 *
 * @stability unstable
 * @category accessors
 * @since 4.0.0
 */
export const stream = effect => Stream.unwrap(Effect.map(effect, self => self.stream));
/**
 * Pattern matches on a response status, checking exact status handlers before status-class handlers and `orElse`.
 *
 * @stability unstable
 * @category pattern matching
 * @since 4.0.0
 */
export const matchStatus = /*#__PURE__*/dual(2, (self, cases) => {
  const status = self.status;
  if (cases[status]) {
    return cases[status](self);
  } else if (status >= 200 && status < 300 && cases["2xx"]) {
    return cases["2xx"](self);
  } else if (status >= 300 && status < 400 && cases["3xx"]) {
    return cases["3xx"](self);
  } else if (status >= 400 && status < 500 && cases["4xx"]) {
    return cases["4xx"](self);
  } else if (status >= 500 && status < 600 && cases["5xx"]) {
    return cases["5xx"](self);
  }
  return cases.orElse(self);
});
/**
 * Succeeds with the response when its status satisfies the predicate, otherwise fails with `HttpClientError`.
 *
 * @stability unstable
 * @category filtering
 * @since 4.0.0
 */
export const filterStatus = /*#__PURE__*/dual(2, (self, f) => Effect.suspend(() => f(self.status) ? Effect.succeed(self) : Effect.fail(new Error.HttpClientError({
  reason: new Error.StatusCodeError({
    response: self,
    request: self.request,
    description: "invalid status code"
  })
}))));
/**
 * Succeeds with the response only when its status is in the 2xx range, otherwise fails with `HttpClientError`.
 *
 * @stability unstable
 * @category filtering
 * @since 4.0.0
 */
export const filterStatusOk = self => self.status >= 200 && self.status < 300 ? Effect.succeed(self) : Effect.fail(new Error.HttpClientError({
  reason: new Error.StatusCodeError({
    response: self,
    request: self.request,
    description: "non 2xx status code"
  })
}));
/**
 * Returns the links of the response's `Link` header with absolute targets.
 *
 * **Details**
 *
 * Each target is resolved against the response URL, which is the final URL
 * after redirects, so `target` holds an absolute href. Links whose target does
 * not resolve are dropped. A response without a `Link` header gives `[]`.
 *
 * **Gotchas**
 *
 * Links with an `anchor` parameter are dropped, because they describe a
 * resource other than this response (RFC 8288 section 3.2). Parse the raw header
 * with `Headers.parseLink` to read them.
 *
 * @see {@link link} to look up a single link by relation type
 *
 * @stability unstable
 * @category accessors
 * @since 4.1.6
 */
export const links = self => {
  const header = self.headers.link;
  if (header === undefined) return [];
  const base = self.url || undefined;
  const out = [];
  for (const link of Headers.parseLink(header)) {
    if (Object.hasOwn(link.params, "anchor")) continue;
    const url = resolveUrl(link.target, base);
    if (url !== undefined) out.push({
      ...link,
      target: url.href
    });
  }
  return out;
};
const resolveUrl = (target, base) => {
  try {
    return new URL(target, base);
  } catch {
    return undefined;
  }
};
/**
 * Returns the URL of the first link in the response's `Link` header with the
 * given relation type.
 *
 * **When to use**
 *
 * Use to follow pagination links such as `next` with `Stream.paginate`.
 *
 * **Details**
 *
 * The relation type is compared case-insensitively, and the URL is resolved
 * against the response URL. Returns `Option.none()` when no link matches.
 * Links are read as by {@link links}, so links with an `anchor` parameter
 * never match.
 *
 * **Example** (Reading the next page link)
 *
 * ```ts import.meta.vitest
 * import { Option } from "effect"
 * import { HttpClientRequest, HttpClientResponse } from "effect/http"
 *
 * const response = HttpClientResponse.fromWeb(
 *   HttpClientRequest.get("https://example.com/items"),
 *   new Response(null, { headers: { link: '</items?page=2>; rel="next"' } })
 * )
 *
 * Option.map(HttpClientResponse.link(response, "next"), (url) => url.href) // => Option.some("https://example.com/items?page=2")
 * ```
 *
 * @see {@link links} to read every link
 *
 * @stability unstable
 * @category accessors
 * @since 4.1.6
 */
export const link = /*#__PURE__*/dual(2, (self, rel) => {
  const type = rel.toLowerCase();
  const found = links(self).find(link => link.rel.includes(type));
  return found === undefined ? Option.none() : Option.some(new URL(found.target));
});
// -----------------------------------------------------------------------------
// internal
// -----------------------------------------------------------------------------
class WebHttpClientResponse extends Inspectable.Class {
  [HttpIncomingMessage.TypeId];
  [TypeId];
  request;
  source;
  constructor(request, source) {
    super();
    this.request = request;
    this.source = source;
    this[HttpIncomingMessage.TypeId] = HttpIncomingMessage.TypeId;
    this[TypeId] = TypeId;
  }
  toJSON() {
    return HttpIncomingMessage.inspect(this, {
      _id: "HttpClientResponse",
      request: this.request.toJSON(),
      status: this.status
    });
  }
  get status() {
    return this.source.status;
  }
  get url() {
    if (this.source.url) return this.source.url.split("#")[0];
    const url = HttpClientRequest.toUrl(this.request);
    if (Option.isNone(url)) return "";
    url.value.hash = "";
    return url.value.href;
  }
  cachedHeaders;
  get headers() {
    return this.cachedHeaders ??= Headers.fromInput(this.source.headers);
  }
  cachedCookies;
  get cookies() {
    if (this.cachedCookies) {
      return this.cachedCookies;
    }
    // React Native's Headers does not implement getSetCookie, and it never
    // exposes Set-Cookie to JavaScript anyway.
    return this.cachedCookies = Cookies.fromSetCookie(this.source.headers.getSetCookie?.() ?? []);
  }
  get remoteAddress() {
    return Option.none();
  }
  [WebSourceSymbol]() {
    return this.source;
  }
  get stream() {
    return this.source.body ? Stream.fromReadableStream({
      evaluate: () => this.source.body,
      onError: cause => new Error.HttpClientError({
        reason: new Error.DecodeError({
          request: this.request,
          response: this,
          cause
        })
      })
    }) : Stream.fail(new Error.HttpClientError({
      reason: new Error.EmptyBodyError({
        request: this.request,
        response: this,
        description: "can not create stream from empty body"
      })
    }));
  }
  get json() {
    return Effect.flatMap(this.text, text => Effect.try({
      try: () => text === "" ? null : JSON.parse(text),
      catch: cause => new Error.HttpClientError({
        reason: new Error.DecodeError({
          request: this.request,
          response: this,
          cause
        })
      })
    }));
  }
  textBody;
  get text() {
    return this.textBody ??= Effect.map(this.arrayBuffer, _ => new TextDecoder().decode(_));
  }
  get urlParamsBody() {
    return Effect.flatMap(this.arrayBuffer, bytes => Effect.try({
      try: () => UrlParams.fromInput(internalUrlParams.fromBody(bytes)),
      catch: cause => new Error.HttpClientError({
        reason: new Error.DecodeError({
          request: this.request,
          response: this,
          cause
        })
      })
    }));
  }
  formDataBody;
  get formData() {
    return this.formDataBody ??= Effect.tryPromise({
      try: () => this.source.formData(),
      catch: cause => new Error.HttpClientError({
        reason: new Error.DecodeError({
          request: this.request,
          response: this,
          cause
        })
      })
    }).pipe(Effect.cached, Effect.runSync);
  }
  arrayBufferBody;
  get arrayBuffer() {
    if (this.arrayBufferBody) {
      return this.arrayBufferBody;
    }
    this.arrayBufferBody = Effect.tryPromise({
      try: () => this.source.arrayBuffer(),
      catch: cause => new Error.HttpClientError({
        reason: new Error.DecodeError({
          request: this.request,
          response: this,
          cause
        })
      })
    }).pipe(Effect.cached, Effect.runSync);
    return this.arrayBufferBody;
  }
  get upgrade() {
    return Effect.fail(new Error.HttpClientError({
      reason: new Error.StatusCodeError({
        request: this.request,
        response: this,
        description: "fetch cannot hand over the connection of an HTTP upgrade"
      })
    }));
  }
  pipe() {
    return pipeArguments(this, arguments);
  }
}
//# sourceMappingURL=HttpClientResponse.js.map