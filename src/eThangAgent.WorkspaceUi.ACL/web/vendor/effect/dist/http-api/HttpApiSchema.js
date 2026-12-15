/**
 * Attaches HTTP API metadata to Effect Schema values.
 *
 * This module is the schema-side bridge for HttpApi endpoint builders,
 * generated clients, and OpenAPI support. It does not define routes or perform
 * IO. Instead, the helpers annotate schemas so the surrounding HTTP API tooling
 * can choose response status codes, content types, body codecs, multipart
 * handling, and no-body response behavior.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Arr from "../Array.js";
import * as ByteSize from "../ByteSize.js";
import * as Duration from "../Duration.js";
import * as Sse from "../encoding/Sse.js";
import { constVoid } from "../Function.js";
import { hasBody } from "../http/HttpMethod.js";
import * as HttpStatus from "../http/HttpStatus.js";
import * as MediaType from "../http/internal/mediaType.js";
import * as ProblemDetails from "../http/ProblemDetails.js";
import * as Predicate from "../Predicate.js";
import * as Schema from "../Schema.js";
import * as SchemaAST from "../SchemaAST.js";
import * as SchemaTransformation from "../SchemaTransformation.js";
import * as Socket from "../socket/Socket.js";
import * as Stream from "../Stream.js";
const StreamSchemaTypeId = "~effect/http-api/HttpApiSchema/Stream";
/**
 * @stability unstable
 */
export function status(code) {
  const statusCode = typeof code === "string" ? HttpStatus.fromLiteral(code) : code;
  return self => findHttpApiStatusAnnotation(self.ast) === undefined ? self.annotateKey({
    httpApiStatus: statusCode
  }) : self.annotate({
    httpApiStatus: statusCode
  });
}
/**
 * Creates a void schema with the given HTTP status code.
 * This is used to represent empty responses with a specific status code.
 *
 * @see {@link NoContent} for the predefined 204 no content schema.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const Empty = code => Schema.Void.pipe(status(code));
/**
 * Schema for empty HTTP responses with status code 204.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const NoContent = /*#__PURE__*/Empty(204);
/**
 * Schema for empty HTTP responses with status code 201.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const Created = /*#__PURE__*/Empty(201);
/**
 * Schema for empty HTTP responses with status code 202.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const Accepted = /*#__PURE__*/Empty(202);
/**
 * Marks a schema as a no-content response while preserving a decoded client value.
 *
 * **Details**
 *
 * The server encodes the response as `void`; generated clients call `decode` to
 * produce the schema's decoded value when the response has no body.
 *
 * @see {@link NoContent} for a void schema with the status code 204.
 * @see {@link Empty} for creating a void schema with a specific status code.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export function asNoContent(options) {
  return self => {
    return Schema.Void.pipe(Schema.decodeTo(Schema.toType(self), SchemaTransformation.transform({
      decode: options.decode,
      encode: constVoid
    })));
  };
}
/**
 * Renders an error class as an RFC 9457 problem.
 *
 * **Details**
 *
 * The server encodes the error as an `application/problem+json` body carrying
 * `type`, `title` and the status of the class. Generated clients decode a body
 * with the same `type` back into an instance by calling `decode`, which
 * defaults to constructing the class without arguments; a body with a
 * different `type` is rejected.
 *
 * **Example** (A built-in error as a problem)
 *
 * ```ts
 * import { HttpApiEndpoint, HttpApiError, HttpApiSchema } from "effect/http-api"
 *
 * const user = HttpApiEndpoint.get("user", "/user", {
 *   error: HttpApiError.NotFound.pipe(HttpApiSchema.asProblem({ title: "Not Found" }))
 * })
 * // A NotFound failure responds with 404 and
 * // { "type": "about:blank", "title": "Not Found", "status": 404 }
 * ```
 *
 * @see {@link asNoContent} for the empty-body equivalent.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.6
 */
export function asProblem(options) {
  return self => {
    const status = getStatusError(self.ast);
    const type = options.type ?? ProblemDetails.blankType;
    const body = {
      type,
      status,
      title: options.title
    };
    const decode = options.decode ?? (() => new self());
    const problem = Schema.Struct({
      type: Schema.tag(type),
      status: ProblemDetails.fixedMember(status),
      title: ProblemDetails.fixedMember(options.title)
    });
    return problem.pipe(Schema.decodeTo(Schema.toType(self), SchemaTransformation.transform({
      decode,
      encode: () => body
    })), asJson({
      contentType: ProblemDetails.contentType
    }));
  };
}
const streamSchema = /*#__PURE__*/Schema.declare(Stream.isStream);
const defaultMaxElementBytes = /*#__PURE__*/ByteSize.mebibytes(1);
/**
 * Creates a Server-Sent Events streaming success response schema.
 *
 * **Details**
 *
 * `StreamSse` is response-only. Endpoint construction rejects it in `payload`.
 *
 * When `keepAlive` is set, the server writes a `: keepalive` comment each
 * time the interval elapses while the response is open, and stops when the
 * event stream ends. SSE clients ignore comment lines, so idle connections stay
 * open through proxies and runtimes that close silent responses.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const StreamSse = options => {
  const events = options.events ?? (options.data === undefined ? undefined : Schema.Struct({
    ...Sse.EventEncoded.fields,
    data: Schema.fromJsonString(Schema.toCodecJson(options.data))
  }));
  if (events === undefined) {
    throw new Error("StreamSse requires either an events schema or a data schema");
  }
  return Schema.make(streamSchema.ast, {
    [StreamSchemaTypeId]: StreamSchemaTypeId,
    _tag: "StreamSse",
    mode: "sse",
    sseMode: options.events === undefined ? "data" : "events",
    ...streamContentTypes(options.contentType, "sse"),
    events,
    error: options.error ?? Schema.Never,
    keepAlive: options.keepAlive === undefined ? undefined : Duration.fromInputUnsafe(options.keepAlive)
  });
};
/**
 * Creates a streaming `Uint8Array` body schema.
 *
 * **Details**
 *
 * `contentType` defaults to `application/octet-stream`. Pass a list when the
 * same stream is sent under several media types. The first entry is the
 * default response type, and payloads are accepted under every entry.
 * `maxBytes` only applies to request payloads and has no default.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const StreamUint8Array = options => Schema.make(streamSchema.ast, {
  [StreamSchemaTypeId]: StreamSchemaTypeId,
  _tag: "StreamUint8Array",
  mode: "uint8array",
  ...streamContentTypes(options?.contentType, "uint8array"),
  maxBytes: options?.maxBytes === undefined ? undefined : ByteSize.fromInputUnsafe(options.maxBytes)
});
/**
 * Creates a schema for a stream of newline-delimited JSON elements.
 *
 * **Details**
 *
 * `contentType` defaults to `application/x-ndjson` and `maxElementBytes` to 1
 * MiB. `maxBytes` has no default. Pass a list of content types to accept
 * aliases such as `application/jsonl`. The first entry is the default.
 *
 * **Example** (Declaring an NDJSON request payload)
 *
 * ```ts import.meta.vitest
 * import { Schema } from "effect"
 * import { HttpApiEndpoint, HttpApiSchema } from "effect/http-api"
 *
 * const Event = Schema.Struct({ id: Schema.Number })
 * const payload = HttpApiSchema.StreamNdjson({ schema: Event, maxBytes: "100 MiB" })
 *
 * // The handler receives a Stream of Events
 * const importEvents = HttpApiEndpoint.post("importEvents", "/events", {
 *   payload,
 *   success: Schema.Number
 * })
 *
 * importEvents.path // => "/events"
 * payload.contentType // => "application/x-ndjson"
 * payload.maxElementBytes // => 1048576n
 * ```
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.6
 */
export const StreamNdjson = options => Schema.make(streamSchema.ast, {
  [StreamSchemaTypeId]: StreamSchemaTypeId,
  _tag: "StreamNdjson",
  mode: "ndjson",
  ...streamContentTypes(options.contentType, "ndjson"),
  schema: options.schema,
  maxBytes: options.maxBytes === undefined ? undefined : ByteSize.fromInputUnsafe(options.maxBytes),
  maxElementBytes: options.maxElementBytes === undefined ? defaultMaxElementBytes : ByteSize.fromInputUnsafe(options.maxElementBytes)
});
/**
 * @internal
 */
export const isStreamSchema = u => Schema.isSchema(u) && Predicate.hasProperty(u, StreamSchemaTypeId);
/**
 * @internal
 */
export const isStreamSse = u => isStreamSchema(u) && u._tag === "StreamSse";
/**
 * @internal
 */
export const isStreamUint8Array = u => isStreamSchema(u) && u._tag === "StreamUint8Array";
/**
 * @internal
 */
export const isStreamNdjson = u => isStreamSchema(u) && u._tag === "StreamNdjson";
const UpgradeTypeId = "~effect/http-api/HttpApiSchema/Upgrade";
const upgradeSchema = /*#__PURE__*/Schema.declare(Socket.isSocket).pipe(/*#__PURE__*/status(101));
/**
 * @stability unstable
 */
export function Upgrade(options) {
  if (options.protocol.toLowerCase() === "websocket") {
    throw new Error("Upgrade does not support WebSocket");
  }
  const headers = options.headers === undefined || Schema.isSchema(options.headers) ? options.headers : Schema.Struct(options.headers);
  return rebuildUpgrade(options.protocol, headers);
}
/**
 * @internal
 */
export const rebuildUpgrade = (protocol, headers) => Schema.make(upgradeSchema.ast, {
  [UpgradeTypeId]: UpgradeTypeId,
  protocol,
  headers
});
/**
 * @internal
 */
export const isUpgrade = u => Schema.isSchema(u) && Predicate.hasProperty(u, UpgradeTypeId);
function streamContentTypes(contentType, mode) {
  if (contentType === undefined) contentType = defaultStreamContentType(mode);
  if (typeof contentType === "string") return {
    contentType,
    contentTypes: [contentType]
  };
  if (!Arr.isReadonlyArrayNonEmpty(contentType)) {
    throw new Error("Stream schemas require at least one content type");
  }
  const seen = new Set();
  for (const entry of contentType) {
    const normalized = MediaType.normalize(entry);
    if (seen.has(normalized)) {
      throw new Error(`Duplicate stream content type: ${entry}`);
    }
    seen.add(normalized);
  }
  return {
    contentType: contentType[0],
    contentTypes: contentType
  };
}
function defaultStreamContentType(mode) {
  switch (mode) {
    case "sse":
      return "text/event-stream";
    case "uint8array":
      return "application/octet-stream";
    case "ndjson":
      return "application/x-ndjson";
  }
}
/**
 * Runtime brand key used to mark `WithHeaders` response schemas.
 *
 * @stability unstable
 * @category type IDs
 * @since 4.0.0
 */
export const WithHeadersTypeId = "~effect/http-api/HttpApiSchema/WithHeaders";
/**
 * Runtime brand key used to mark `WithHeaders` response values.
 *
 * @stability unstable
 * @category type IDs
 * @since 4.0.0
 */
export const WithHeadersValueTypeId = "~effect/http-api/HttpApiSchema/WithHeadersValue";
/**
 * @internal
 */
export const isWithHeadersValue = u => Predicate.hasProperty(u, WithHeadersValueTypeId);
const withHeadersValueSchema = /*#__PURE__*/Schema.declare(isWithHeadersValue);
/**
 * @stability unstable
 */
export function WithHeaders(schema, headers) {
  if (isWithHeaders(schema)) {
    throw new Error("WithHeaders schemas cannot be nested");
  }
  if (isUpgrade(schema)) {
    throw new Error("WithHeaders cannot wrap an upgrade");
  }
  return Schema.make(withHeadersValueSchema.ast, {
    [WithHeadersTypeId]: WithHeadersTypeId,
    schema,
    headers: Schema.isSchema(headers) ? headers : Schema.Struct(headers)
  });
}
/**
 * Constructs a `WithHeaders` response value from a body and headers.
 *
 * **Details**
 *
 * The returned value is branded so servers and clients can detect it exactly,
 * including in mixed success unions. The same shape is used on both sides: a
 * value received from a client can be returned from another handler unchanged.
 *
 * See {@link WithHeaders} for an example that constructs a schema and its
 * corresponding response value.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const withHeaders = options => ({
  [WithHeadersValueTypeId]: WithHeadersValueTypeId,
  body: options.body,
  headers: options.headers
});
/**
 * Returns `true` when a schema is a `WithHeaders` response schema.
 *
 * **Example** (Detecting a response headers schema)
 *
 * ```ts import.meta.vitest
 * import { Schema } from "effect"
 * import { HttpApiSchema } from "effect/http-api"
 *
 * const schema = HttpApiSchema.WithHeaders(Schema.String, {
 *   "x-request-id": Schema.String
 * })
 *
 * HttpApiSchema.isWithHeaders(schema) // => true
 * HttpApiSchema.isWithHeaders(Schema.String) // => false
 * ```
 *
 * @stability unstable
 * @category predicates
 * @since 4.0.0
 */
export const isWithHeaders = u => Schema.isSchema(u) && Predicate.hasProperty(u, WithHeadersTypeId);
/**
 * @internal
 */
export function rebuildWithHeaders(self, schema, headers) {
  return Schema.make(self.ast, {
    [WithHeadersTypeId]: WithHeadersTypeId,
    schema,
    headers
  });
}
/**
 * Encodes a schema as a `{ body, headers }` pair, folding response headers into
 * an opaque domain type such as an error class.
 *
 * **Details**
 *
 * The encoded side is the pair of the body schema and the headers fields; the
 * Type stays the source schema's Type. The body schema is authoritative for
 * everything wire-level: status, content type, and response encoding resolve
 * from the body schema's annotations.
 *
 * The mappings are pure total functions: validation lives in the body and
 * header schemas, the mappings only reshape valid data.
 *
 * Streams used as the body schema turn mid-stream transport errors into
 * defects on the client. Stream responses should use {@link WithHeaders},
 * which preserves the body stream's error channel in the generated client.
 *
 * **Example** (Encoding an error with headers)
 *
 * ```ts import.meta.vitest
 * import { Schema } from "effect"
 * import { HttpApiSchema } from "effect/http-api"
 *
 * class UserNotFound extends Schema.TaggedError<UserNotFound>()("UserNotFound", {
 *   userId: Schema.Int
 * }) {}
 *
 * const UserNotFoundWithHeaders = UserNotFound.pipe(
 *   HttpApiSchema.encodeToWithHeaders({
 *     body: HttpApiSchema.Empty(404),
 *     headers: {
 *       "x-user-id": Schema.Int
 *     }
 *   }, {
 *     decode: ({ headers }) => new UserNotFound({ userId: headers["x-user-id"] }),
 *     encode: (error) => ({
 *       headers: { "x-user-id": error.userId },
 *       body: undefined
 *     })
 *   })
 * )
 *
 * const encoded = Schema.encodeSync(UserNotFoundWithHeaders)(new UserNotFound({ userId: 123 }))
 * encoded // => { body: undefined, headers: { "x-user-id": 123 } }
 * ```
 *
 * @see {@link WithHeaders} for the structural wrapper recommended for success
 * responses, including streams.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export function encodeToWithHeaders(options, transformation) {
  return self => {
    const body = options.body;
    if (isUpgrade(body)) {
      throw new Error("encodeToWithHeaders cannot wrap an upgrade");
    }
    const headers = Schema.Struct(options.headers);
    const status = resolveHttpApiStatus(body.ast);
    const encoding = resolveHttpApiEncoding(body.ast);
    return Schema.Struct({
      body,
      headers
    }).pipe(Schema.decodeTo(Schema.toType(self), SchemaTransformation.transform(transformation))).annotate({
      "~httpApiWithHeaders": {
        body,
        headers,
        bodyCodec: body,
        headersCodec: headers,
        transformation
      },
      httpApiStatus: status,
      "~httpApiEncoding": encoding
    });
  };
}
/**
 * Runtime brand key used to mark schemas as buffered multipart payloads.
 *
 * @stability unstable
 * @category type IDs
 * @since 4.0.0
 */
export const MultipartTypeId = "~effect/http-api/HttpApiSchema/Multipart";
/**
 * Marks a schema as a multipart payload.
 *
 * @see {@link asMultipartStream} for a multipart stream payload.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export function asMultipart(options) {
  return self => self.pipe(Schema.brand(MultipartTypeId)).annotate({
    "~httpApiEncoding": {
      _tag: "Multipart",
      mode: "buffered",
      contentType: defaultContentType("Multipart"),
      limits: options
    }
  });
}
/**
 * Runtime brand key used to mark schemas as streaming multipart payloads.
 *
 * @stability unstable
 * @category type IDs
 * @since 4.0.0
 */
export const MultipartStreamTypeId = "~effect/http-api/HttpApiSchema/MultipartStream";
/**
 * Marks a schema as a multipart stream payload.
 *
 * @see {@link asMultipart} for a buffered multipart payload.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export function asMultipartStream(options) {
  return self => self.pipe(Schema.brand(MultipartStreamTypeId)).annotate({
    "~httpApiEncoding": {
      _tag: "Multipart",
      mode: "stream",
      contentType: defaultContentType("Multipart"),
      limits: options
    }
  });
}
function asNonMultipartEncoding(self, options) {
  return self.annotate({
    "~httpApiEncoding": {
      _tag: options._tag,
      contentType: options.contentType ?? defaultContentType(options._tag)
    }
  });
}
function defaultContentType(_tag) {
  switch (_tag) {
    case "Multipart":
      return "multipart/form-data";
    case "Json":
      return "application/json";
    case "FormUrlEncoded":
      return "application/x-www-form-urlencoded";
    case "Uint8Array":
      return "application/octet-stream";
    case "Text":
      return "text/plain";
  }
}
/**
 * Marks a schema as a JSON payload / response.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export function asJson(options) {
  return self => asNonMultipartEncoding(self, {
    _tag: "Json",
    ...options
  });
}
/**
 * Marks a schema as an `application/x-www-form-urlencoded` payload or response.
 *
 * **Details**
 *
 * The schema's encoded side must be a record of strings.
 *
 * **Gotchas**
 *
 * Fields are flat on the server. A field that encodes to a nested object is
 * sent as bracket keys that the server does not read back; use an explicit
 * codec such as `Schema.fromJsonString(...)` for structured values.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export function asFormUrlEncoded(options) {
  return self => asNonMultipartEncoding(self, {
    _tag: "FormUrlEncoded",
    ...options
  });
}
/**
 * Marks a schema as a text payload / response.
 *
 * **Details**
 *
 * The schema encoded side must be a string.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export function asText(options) {
  return self => asNonMultipartEncoding(self, {
    _tag: "Text",
    ...options
  });
}
/**
 * Marks a schema as a binary payload / response.
 *
 * **Details**
 *
 * The schema encoded side must be a `Uint8Array`.
 *
 * @stability unstable
 * @category encoding
 * @since 4.0.0
 */
export function asUint8Array(options) {
  return self => asNonMultipartEncoding(self, {
    _tag: "Uint8Array",
    ...options
  });
}
/**
 * Returns `true` when a schema AST represents a no-content response.
 *
 * **Details**
 *
 * The check succeeds for direct `void` schemas and schemas whose encoded or
 * transformation target is `void`.
 *
 * @stability unstable
 * @category predicates
 * @since 4.0.0
 */
export const isNoContent = ast => {
  if (SchemaAST.isVoid(ast)) return true;
  const encoded = SchemaAST.toEncoded(ast);
  if (SchemaAST.isVoid(encoded)) return true;
  const target = ast.encoding?.[0].to;
  if (target === undefined) return false;
  return SchemaAST.isVoid(target);
};
const resolveHttpApiEncoding = /*#__PURE__*/SchemaAST.resolveAt("~httpApiEncoding");
const resolveHttpApiNoContent = /*#__PURE__*/SchemaAST.resolveAt("~httpApiNoContent");
/**
 * @internal
 */
export const isNoContentPayload = ast => resolveHttpApiNoContent(ast) === true;
/**
 * @internal
 */
export const getWithHeadersAnnotation = /*#__PURE__*/SchemaAST.resolveAt("~httpApiWithHeaders");
/**
 * Returns the declared body and headers schemas of an `encodeToWithHeaders`
 * response, or `undefined` for any other schema.
 *
 * **When to use**
 *
 * Use to inspect response schemas for code generation before a response exists,
 * including schemas obtained through `HttpApi.reflect`.
 *
 * **Details**
 *
 * Both schemas keep their declared identity through endpoint construction and
 * reflection, with or without `disableCodecs`. The headers schema is a
 * `Schema.Struct`, so its fields can be inspected directly.
 *
 * **Gotchas**
 *
 * These are declared schemas, not the response codecs installed by an endpoint.
 * Plain schemas, `WithHeaders` wrappers, and ordinary transformations from an
 * identical `{ body, headers }` struct return `undefined`. So do schemas derived
 * from the result with operations such as `.check`, `Schema.Union`, or
 * `Schema.decodeTo` with a target that lacks this metadata, while `.annotate`,
 * `Schema.brand`, and `Schema.decode` keep the parts.
 *
 * @see encodeToWithHeaders
 * @see getResponseEncodingSchema
 * @stability unstable
 * @category getters
 * @since 4.1.4
 */
export function getEncodeToWithHeadersParts(schema) {
  const annotation = getWithHeadersAnnotation(schema.ast);
  return annotation === undefined ? undefined : {
    body: annotation.body,
    headers: annotation.headers
  };
}
function findHttpApiStatusAnnotation(ast) {
  if (ast.checks) {
    for (let i = ast.checks.length - 1; i >= 0; i--) {
      const check = ast.checks[i];
      if (check.annotations && "httpApiStatus" in check.annotations) return check.annotations;
      if (check._tag === "FilterGroup") {
        const annotations = findHttpApiStatusAnnotation(check);
        if (annotations !== undefined) return annotations;
      }
    }
  }
  const annotations = ast.annotations;
  return annotations && "httpApiStatus" in annotations ? annotations : undefined;
}
function resolveHttpApiStatus(ast) {
  const annotations = findHttpApiStatusAnnotation(ast);
  // An explicit undefined clears the status instead of falling back to key context.
  if (annotations !== undefined) return annotations.httpApiStatus;
  return ast.context?.annotations?.httpApiStatus;
}
const defaultJsonEncoding = {
  _tag: "Json",
  contentType: "application/json"
};
const defaultUrlEncodedEncoding = {
  _tag: "FormUrlEncoded",
  contentType: "application/x-www-form-urlencoded"
};
function getEncoding(ast) {
  return resolveHttpApiEncoding(ast) ?? defaultJsonEncoding;
}
/**
 * @internal
 */
export function getPayloadEncoding(ast, method) {
  const encoding = resolveHttpApiEncoding(ast);
  if (encoding) return encoding;
  return hasBody(method) ? defaultJsonEncoding : defaultUrlEncodedEncoding;
}
/**
 * @internal
 */
export function getResponseEncoding(ast) {
  const out = getEncoding(ast);
  if (out._tag === "Multipart") {
    throw new Error("Multipart is not supported in response");
  }
  return out;
}
/**
 * @internal
 */
export function getStatusSuccess(self) {
  return resolveHttpApiStatus(self) ?? 200;
}
/**
 * @internal
 */
export function getStatusSuccessSchema(schema) {
  if (isWithHeaders(schema)) {
    return resolveHttpApiStatus(schema.ast) ?? getStatusSuccess(schema.schema.ast);
  }
  return getStatusSuccess(schema.ast);
}
/**
 * Returns the buffered response encoding resolved from a schema's annotations,
 * defaulting to `{ _tag: "Json", contentType: "application/json" }`.
 *
 * **When to use**
 *
 * Use to read response media types from declared schemas or schemas obtained
 * through `HttpApi.reflect` without encoding a response value.
 *
 * **Details**
 *
 * For `WithHeaders`, the wrapper's encoding takes precedence over the inner
 * schema's encoding. For `encodeToWithHeaders`, the body schema's encoding is
 * used. Re-annotating the result changes what this function returns, not what
 * the server sends.
 *
 * **Gotchas**
 *
 * - No-content schemas also receive the JSON default. Check `isNoContent` on
 *   the body AST first: `schema.schema.ast` for `WithHeaders`, `parts.body.ast`
 *   from `getEncodeToWithHeadersParts`, or `schema.ast` otherwise.
 * - Streaming and upgrade schemas are outside this buffered-response contract;
 *   their JSON fallback does not describe their wire representation.
 * - Multipart encoding throws because multipart responses are not supported.
 *
 * @see getEncodeToWithHeadersParts
 * @see isNoContent
 * @stability unstable
 * @category getters
 * @since 4.1.4
 */
export function getResponseEncodingSchema(schema) {
  if (isWithHeaders(schema) && resolveHttpApiEncoding(schema.ast) === undefined) {
    return getResponseEncoding(schema.schema.ast);
  }
  return getResponseEncoding(schema.ast);
}
/**
 * @internal
 */
export function getStatusError(self) {
  return resolveHttpApiStatus(self) ?? 500;
}
/**
 * @internal
 */
export function getStatusErrorSchema(schema) {
  if (isWithHeaders(schema)) {
    return resolveHttpApiStatus(schema.ast) ?? getStatusError(schema.schema.ast);
  }
  return getStatusError(schema.ast);
}
//# sourceMappingURL=HttpApiSchema.js.map