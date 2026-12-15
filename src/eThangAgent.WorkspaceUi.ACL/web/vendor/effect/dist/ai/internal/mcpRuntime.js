import * as Cause from "../../Cause.js";
import * as Context from "../../Context.js";
import * as SecureRandom from "../../crypto/SecureRandom.js";
import * as Effect from "../../Effect.js";
import { appendPreResponseHandlerUnsafe } from "../../http/HttpEffect.js";
import * as HttpServerRequest from "../../http/HttpServerRequest.js";
import * as HttpServerResponse from "../../http/HttpServerResponse.js";
import * as Layer from "../../Layer.js";
import * as Predicate from "../../Predicate.js";
import * as Result from "../../Result.js";
import * as RpcGroup from "../../rpc/RpcGroup.js";
import * as Scope from "../../Scope.js";
import * as PublicMcpSchema from "../McpSchema.js";
import * as McpProtocol from "./mcpProtocol.js";
import * as McpProtocolRegistry from "./mcpProtocolRegistry.js";
import * as McpSkills from "./mcpSkills.js";
import * as McpStatefulRuntime from "./mcpStatefulRuntime.js";
const MCP_SESSION_ID_HEADER = "mcp-session-id";
const DEFAULT_MAX_SESSIONS = 10_000;
const MCP_PROTOCOL_VERSION_HEADER = "mcp-protocol-version";
const MCP_METHOD_HEADER = "mcp-method";
const MCP_NAME_HEADER = "mcp-name";
const PROTOCOL_VERSION_METADATA_KEY = "io.modelcontextprotocol/protocolVersion";
const CLIENT_CAPABILITIES_METADATA_KEY = "io.modelcontextprotocol/clientCapabilities";
const asRecord = input => typeof input === "object" && input !== null ? input : undefined;
const protocolVersionClaim = input => {
  const metadata = asRecord(input);
  return metadata !== undefined && PROTOCOL_VERSION_METADATA_KEY in metadata ? {
    present: true,
    value: metadata[PROTOCOL_VERSION_METADATA_KEY]
  } : {
    present: false,
    value: undefined
  };
};
/**
 * @internal
 */
export const hasRequestProtocolVersion = input => protocolVersionClaim(asRecord(asRecord(input)?.params)?._meta).present;
const routingNameKey = method => {
  switch (method) {
    case "tools/call":
    case "prompts/get":
      return "name";
    case "resources/read":
      return "uri";
    default:
      return undefined;
  }
};
/**
 * @internal
 */
export const jsonRpcError = (status, error, id = null) => HttpServerResponse.jsonUnsafe({
  jsonrpc: "2.0",
  id,
  error
}, {
  status
});
const headerMismatch = message => ({
  _tag: "Rejected",
  status: 400,
  error: {
    code: PublicMcpSchema.HEADER_MISMATCH_ERROR_CODE,
    message
  }
});
const PingRpcs = /*#__PURE__*/RpcGroup.make(PublicMcpSchema.Ping);
/**
 * @internal
 */
export const stateful = transport => ({
  _tag: "Stateful",
  transport
});
/**
 * @internal
 */
export class ServerRuntime extends /*#__PURE__*/Context.Service()("effect/ai/McpRuntime/ServerRuntime") {}
/**
 * @internal
 */
export const selectStatefulProtocol = (protocols, offeredVersion) => protocols.find(protocol => protocol.runtime._tag === "Stateful" && protocol.protocolVersion === offeredVersion) ?? protocols.find(protocol => protocol.runtime._tag === "Stateful");
/**
 * @internal
 */
export const make = /*#__PURE__*/Effect.fnUntraced(function* (protocols, maxSessionsOption = DEFAULT_MAX_SESSIONS) {
  const maxSessions = maxSessionsOption === "unbounded" ? Number.POSITIVE_INFINITY : Number.isSafeInteger(maxSessionsOption) && maxSessionsOption >= 1 ? maxSessionsOption : yield* new Cause.IllegalArgumentError(`McpServer maxSessions must be a positive safe integer or "unbounded"`);
  const statefulProtocol = protocols.find(protocol => protocol.runtime._tag === "Stateful");
  const stateful = statefulProtocol === undefined ? undefined : McpStatefulRuntime.make(maxSessions);
  const protocolVersions = protocols.map(protocol => protocol.protocolVersion);
  let statelessDescriptor;
  let statelessProtocol;
  for (const protocol of protocols) {
    if (protocol.runtime._tag !== "Stateless") {
      continue;
    }
    if (statelessDescriptor !== undefined) {
      return yield* new Cause.IllegalArgumentError("MCP runtime supports at most one stateless protocol");
    }
    statelessDescriptor = protocol.runtime;
    statelessProtocol = protocol;
  }
  const registry = yield* McpProtocolRegistry.make(protocols);
  const sessionTerminationListeners = new Set();
  const initializeHolds = new WeakMap();
  const unsupportedProtocolVersion = requested => ({
    code: PublicMcpSchema.UNSUPPORTED_PROTOCOL_VERSION_ERROR_CODE,
    message: `Unsupported protocol version '${requested}'; supported versions: ${protocolVersions.join(", ")}`,
    data: {
      supported: protocolVersions,
      requested
    }
  });
  const selectHttpSession = (headers, isInitialize) => {
    const protocolVersion = headers[MCP_PROTOCOL_VERSION_HEADER];
    const sessionId = headers[MCP_SESSION_ID_HEADER];
    const binding = sessionId === undefined ? undefined : stateful?.resolveSessionId(sessionId);
    if (sessionId !== undefined && binding === undefined) {
      return {
        _tag: "Rejected",
        status: 404,
        error: {
          code: PublicMcpSchema.INVALID_REQUEST_ERROR_CODE,
          message: "Unknown or expired MCP-Session-Id; send initialize without an MCP-Session-Id header to start a new session"
        }
      };
    }
    if (!isInitialize && protocolVersion !== undefined) {
      if (!protocolVersions.includes(protocolVersion)) {
        return {
          _tag: "Rejected",
          status: 400,
          error: unsupportedProtocolVersion(protocolVersion)
        };
      }
      if (binding?.protocol.runtime.transport.http.requiresVersionHeader === true && protocolVersion !== binding.protocol.protocolVersion) {
        return headerMismatch(`MCP-Protocol-Version header '${protocolVersion}' does not match negotiated protocol version '${binding.protocol.protocolVersion}'`);
      }
    }
    return {
      _tag: "Accepted",
      binding,
      protocol: binding?.protocol
    };
  };
  const isStatelessVersion = headers => statelessProtocol !== undefined && headers[MCP_PROTOCOL_VERSION_HEADER] === statelessProtocol.protocolVersion;
  const selectHttpProtocol = (headers, input) => {
    const protocolVersion = headers[MCP_PROTOCOL_VERSION_HEADER];
    const inputRecord = asRecord(input);
    const metadata = asRecord(asRecord(inputRecord?.params)?._meta);
    const claim = protocolVersionClaim(metadata);
    const id = inputRecord?.id;
    const isInitialize = inputRecord?.jsonrpc === "2.0" && inputRecord.method === "initialize" && (typeof id === "string" || typeof id === "number");
    const isCancellationNotification = inputRecord?.jsonrpc === "2.0" && inputRecord.method === "notifications/cancelled" && id === undefined;
    const isStatelessRequest = claim.present || (!isInitialize || stateful === undefined) && statelessProtocol !== undefined && (protocolVersion === statelessProtocol.protocolVersion || stateful === undefined && inputRecord?.jsonrpc === "2.0" && typeof inputRecord.method === "string" && (typeof id === "string" || typeof id === "number"));
    if (isStatelessRequest) {
      if (protocolVersion === undefined) {
        return headerMismatch("MCP-Protocol-Version header is required");
      }
      if (!isCancellationNotification && (metadata === undefined || typeof claim.value !== "string")) {
        return {
          _tag: "Rejected",
          status: 400,
          error: {
            code: PublicMcpSchema.INVALID_PARAMS_ERROR_CODE,
            message: "Required request metadata is missing"
          }
        };
      }
      if ((!isCancellationNotification || claim.present) && claim.value !== protocolVersion) {
        return headerMismatch("MCP-Protocol-Version header does not match request metadata");
      }
      if (!isCancellationNotification && asRecord(metadata?.[CLIENT_CAPABILITIES_METADATA_KEY]) === undefined) {
        return {
          _tag: "Rejected",
          status: 400,
          error: {
            code: PublicMcpSchema.INVALID_PARAMS_ERROR_CODE,
            message: `${CLIENT_CAPABILITIES_METADATA_KEY} request metadata is required`
          }
        };
      }
      if (statelessProtocol === undefined || protocolVersion !== statelessProtocol.protocolVersion) {
        return {
          _tag: "Rejected",
          status: 400,
          error: unsupportedProtocolVersion(protocolVersion)
        };
      }
      const method = inputRecord?.method;
      if (typeof method !== "string" || headers[MCP_METHOD_HEADER] !== method) {
        return headerMismatch("Mcp-Method header does not match request method");
      }
      const nameKey = routingNameKey(method);
      if (nameKey !== undefined) {
        const name = asRecord(inputRecord?.params)?.[nameKey];
        const header = headers[MCP_NAME_HEADER];
        if (typeof name !== "string" || header === undefined || McpProtocol.decodeRoutingHeader(header) !== name) {
          return headerMismatch("Mcp-Name header does not match request parameters");
        }
      }
      return {
        _tag: "Accepted",
        binding: undefined,
        protocol: statelessProtocol
      };
    }
    return selectHttpSession(headers, isInitialize);
  };
  return ServerRuntime.of({
    protocols: registry.protocols,
    clientRpcs: registry.clientRpcs,
    selectProtocol: registry.select,
    protocolForInternalTag: registry.protocolForInternalTag,
    methodForInternalTag: registry.methodForInternalTag,
    routeClientRequest: registry.routeClientRequest,
    prepareRequest: Effect.fnUntraced(function* (clientId, headers, request) {
      const metadata = asRecord(request.payload)?._meta;
      const claim = protocolVersionClaim(metadata);
      const requestedVersion = typeof claim.value === "string" ? claim.value : undefined;
      const binding = claim.present ? undefined : stateful?.resolve(clientId, headers);
      let protocol;
      if (claim.present) {
        protocol = registry.protocols.find(protocol => protocol.protocolVersion === requestedVersion) ?? statelessProtocol ?? registry.protocols[0];
      } else if (binding !== undefined) {
        protocol = binding.protocol;
      } else if (request.tag === "initialize") {
        const offeredVersion = request.payload?.protocolVersion;
        const selected = selectStatefulProtocol(registry.protocols, offeredVersion);
        if (selected === undefined) {
          return yield* new McpProtocol.ProtocolError({
            code: PublicMcpSchema.UNSUPPORTED_PROTOCOL_VERSION_ERROR_CODE,
            message: `initialize is not supported by the configured MCP protocols (requested '${offeredVersion}')`
          });
        }
        protocol = selected;
      } else if (request.tag === "ping") {
        // An unversioned ping may precede initialize, even with a stateless adapter first.
        protocol = selectStatefulProtocol(registry.protocols, undefined) ?? registry.protocols[0];
      } else {
        protocol = registry.protocols[0];
      }
      if (protocol.runtime._tag === "Stateful") {
        return {
          protocol,
          binding
        };
      }
      if (request.isNotification && request.tag === "notifications/cancelled") {
        return {
          protocol
        };
      }
      if (statelessDescriptor === undefined) {
        return yield* Effect.die("MCP stateless runtime invariant failed");
      }
      if (requestedVersion !== undefined && requestedVersion !== protocol.protocolVersion) {
        return yield* new McpProtocol.ProtocolError(unsupportedProtocolVersion(requestedVersion));
      }
      const decodedProfile = yield* statelessDescriptor.profileFromRequestMetadata(metadata);
      const profile = {
        protocolVersion: decodedProfile.protocolVersion,
        clientCapabilities: decodedProfile.clientCapabilities,
        clientInfo: decodedProfile.clientInfo,
        requestMetadata: decodedProfile.requestMetadata
      };
      const requestContext = PublicMcpSchema.McpRequestContext.of({
        clientId,
        protocolVersion: profile.protocolVersion,
        clientCapabilities: profile.clientCapabilities,
        clientInfo: profile.clientInfo,
        requestMetadata: profile.requestMetadata
      });
      return {
        protocol,
        profile,
        requestContext
      };
    }),
    resolveRequest: (clientId, headers) => stateful?.resolve(clientId, headers),
    admitHttp: (request, parsed) => Effect.uninterruptible(Effect.withFiber(fiber => {
      const headers = request.headers;
      const reject = (status, error, id = null) => Effect.succeed({
        _tag: "Rejected",
        response: error === undefined ? HttpServerResponse.empty({
          status
        }) : jsonRpcError(status, error, id)
      });
      const accept = (acknowledge, isSubscription, sessionId, isStatefulInitialize) => {
        const admission = {
          _tag: "Accepted",
          acknowledge,
          isSubscription
        };
        if (stateful === undefined || maxSessions === Number.POSITIVE_INFINITY) {
          return Effect.succeed(admission);
        }
        if (sessionId !== undefined) {
          return stateful.acquireHttpSession(sessionId) ? Effect.as(Scope.addFinalizer(Context.getUnsafe(fiber.context, Scope.Scope), Effect.sync(() => stateful.releaseHttpSession(sessionId))), admission) : Effect.succeed(admission);
        }
        if (isStatefulInitialize === true) {
          const pending = {
            sessionId: undefined
          };
          initializeHolds.set(request, pending);
          return Effect.as(Scope.addFinalizer(Context.getUnsafe(fiber.context, Scope.Scope), Effect.sync(() => {
            initializeHolds.delete(request);
            if (pending.sessionId !== undefined) {
              stateful.releaseHttpSession(pending.sessionId);
            }
          })), admission);
        }
        return Effect.succeed(admission);
      };
      if (Result.isFailure(parsed)) {
        const version = headers[MCP_PROTOCOL_VERSION_HEADER];
        if (version !== undefined && !protocolVersions.includes(version)) {
          return reject(400, unsupportedProtocolVersion(version));
        }
        // Session and protocol-header errors take precedence over parse errors.
        const selection = isStatelessVersion(headers) ? undefined : selectHttpSession(headers, false);
        return selection?._tag === "Rejected" ? reject(selection.status, selection.error) : reject(200, new PublicMcpSchema.ParseError({
          message: "Parse error"
        }));
      }
      const input = parsed.success;
      if (Array.isArray(input)) {
        if (input.length === 0) {
          return reject(400, new PublicMcpSchema.InvalidRequest({
            message: "Invalid Request"
          }));
        }
        const admission = selectHttpSession(headers, false);
        if (admission._tag === "Rejected") {
          return reject(admission.status, admission.error);
        }
        if (isStatelessVersion(headers) || input.some(hasRequestProtocolVersion) || input.some(message => Predicate.hasProperty(message, "method") && message.method === "initialize") || admission.binding?.protocol.runtime.transport.jsonRpc.acceptsBatches !== true) {
          return reject(400, new PublicMcpSchema.InvalidRequest({
            message: "JSON-RPC batches are not supported; send each message in its own POST request"
          }));
        }
        return accept(!input.some(message => Predicate.hasProperty(message, "method") && Predicate.hasProperty(message, "id")), false, headers[MCP_SESSION_ID_HEADER]);
      }
      const hasId = Predicate.hasProperty(input, "id");
      const id = hasId && (typeof input.id === "string" || typeof input.id === "number") ? input.id : null;
      const isJsonRpc = Predicate.hasProperty(input, "jsonrpc") && input.jsonrpc === "2.0";
      const hasValidRequestId = !hasId || typeof input.id === "string" || typeof input.id === "number";
      const isRequest = isJsonRpc && hasValidRequestId && Predicate.hasProperty(input, "method") && typeof input.method === "string";
      const hasValidResponseId = hasId && (typeof input.id === "string" || typeof input.id === "number" || input.id === null);
      const hasResult = Predicate.hasProperty(input, "result");
      const hasError = Predicate.hasProperty(input, "error");
      const isResponse = isJsonRpc && hasValidResponseId && hasResult !== hasError;
      const admission = selectHttpProtocol(headers, input);
      if (admission._tag === "Rejected") {
        return reject(admission.status, admission.error, id);
      }
      if (!isRequest && !isResponse) {
        return reject(200, new PublicMcpSchema.InvalidRequest({
          message: "Invalid Request"
        }), id);
      }
      const isInitialize = Predicate.hasProperty(input, "method") && input.method === "initialize";
      const hasSession = headers[MCP_SESSION_ID_HEADER] !== undefined;
      if (isInitialize && hasSession) {
        return reject(400, new PublicMcpSchema.InvalidRequest({
          message: "initialize must not include an MCP-Session-Id header"
        }), id);
      }
      if (!isInitialize && !hasSession && admission.protocol?.runtime._tag !== "Stateless") {
        return reject(400, stateful === undefined ? undefined : new PublicMcpSchema.InvalidRequest({
          message: "MCP-Session-Id header is required; send initialize to start a session"
        }), id);
      }
      if (isRequest && admission.protocol?.runtime._tag === "Stateless" && !(admission.protocol.handlerRpcs?.requests.has(input.method) ?? admission.protocol.clientRpcs.requests.has(input.method))) {
        return reject(404, new PublicMcpSchema.MethodNotFound({
          message: `Method not found: ${input.method}`
        }), id);
      }
      return accept(!isRequest || !hasId, Predicate.hasProperty(input, "method") && input.method === "subscriptions/listen", admission.binding === undefined ? undefined : headers[MCP_SESSION_ID_HEADER], isInitialize && isRequest && hasId && admission.protocol?.runtime._tag !== "Stateless");
    })),
    effectLogLevel: (clientId, headers, fallback) => stateful?.effectLogLevel(clientId, headers, fallback) ?? fallback,
    disconnect: clientId => stateful?.disconnect(clientId),
    terminateHttpSession: headers => Effect.suspend(() => {
      const sessionId = headers[MCP_SESSION_ID_HEADER];
      if (sessionId === undefined) {
        return Effect.succeed(HttpServerResponse.empty({
          status: 400
        }));
      }
      const selection = selectHttpSession(headers, false);
      if (selection._tag === "Rejected") {
        return Effect.succeed(jsonRpcError(selection.status, selection.error));
      }
      const binding = selection.binding;
      stateful.terminateSession(sessionId);
      return Effect.as(Effect.forEach(sessionTerminationListeners, listener => listener(binding), {
        discard: true
      }), HttpServerResponse.empty({
        status: 204
      }));
    }),
    onSessionTerminated: listener => Effect.acquireRelease(Effect.sync(() => {
      sessionTerminationListeners.add(listener);
    }), () => Effect.sync(() => {
      sessionTerminationListeners.delete(listener);
    })),
    deliveryClientIds: () => stateful?.initializedClientIds() ?? [],
    canDeliver: (clientId, headers, notification, fallback, listChangeRevision) => stateful?.canDeliver(clientId, headers, notification, fallback, listChangeRevision) ?? true,
    installHandlers: Effect.fnUntraced(function* (options) {
      const contextMap = new Map();
      const installationContext = {
        subscribeServerNotifications: options.subscribeServerNotifications,
        getListChangeRevision: options.getListChangeRevision,
        awaitClientEnd: options.awaitClientEnd,
        ...(options.sendNotification === undefined ? {} : {
          sendNotification: options.sendNotification
        }),
        ...(options.markSubscriptionCancelled === undefined ? {} : {
          markSubscriptionCancelled: options.markSubscriptionCancelled
        }),
        ...(options.terminateSubscription === undefined ? {} : {
          terminateSubscription: options.terminateSubscription
        }),
        supportedVersions: protocolVersions,
        serverInfo: options.serverInfo,
        registrationPresence: options.core.registrationPresence
      };
      const handlerTarget = registry.handlerTarget(contextMap, installationContext);
      for (const protocol of registry.protocols) {
        if (protocol.runtime._tag === "Stateless") {
          yield* protocol.installHandlers(options.core, undefined, handlerTarget);
          continue;
        }
        if (stateful === undefined) {
          return yield* Effect.die("MCP sessionful runtime invariant failed");
        }
        yield* handlerTarget.install(protocol, PingRpcs, PingRpcs.of({
          ping: () => Effect.succeed({})
        }));
        const lifecycle = {
          initialize: Effect.fnUntraced(function* (protocolVersion, profile, clientId) {
            const presence = yield* options.core.registrationPresence;
            return yield* Effect.withFiber(fiber => {
              const httpRequest = Context.getOrUndefined(fiber.context, HttpServerRequest.HttpServerRequest);
              const capabilities = {
                completions: true,
                logging: true,
                ...(presence.tools ? {
                  tools: {
                    listChanged: true
                  }
                } : {}),
                ...(presence.resources ? {
                  resources: {
                    listChanged: true,
                    subscribe: httpRequest === undefined
                  }
                } : {}),
                ...(presence.prompts ? {
                  prompts: {
                    listChanged: true
                  }
                } : {})
              };
              const extensions = McpSkills.declareExtension(options.serverInfo.extensions, presence.skills);
              if (extensions !== undefined) capabilities.extensions = extensions;
              const initializePayload = PublicMcpSchema.Initialize.payloadSchema.make({
                protocolVersion,
                capabilities: profile.clientCapabilities,
                clientInfo: profile.clientInfo,
                _meta: profile.requestMetadata
              });
              const registration = {
                initializePayload,
                negotiatedProfile: profile,
                protocol: protocol,
                supportsResourceSubscriptions: httpRequest === undefined && capabilities.resources?.subscribe === true,
                logLevel: options.defaultLogLevel,
                listChangeRevision: options.getListChangeRevision?.() ?? 0
              };
              if (httpRequest !== undefined) {
                const sessionId = SecureRandom.uuidV4Unsafe();
                const hold = initializeHolds.get(httpRequest);
                stateful.registerHttp(sessionId, registration, hold !== undefined);
                if (hold !== undefined) hold.sessionId = sessionId;
                appendPreResponseHandlerUnsafe(fiber.context, (_request, response) => Effect.succeed(HttpServerResponse.setHeaders(response, {
                  [MCP_SESSION_ID_HEADER]: sessionId,
                  [MCP_PROTOCOL_VERSION_HEADER]: protocol.protocolVersion
                })));
              } else {
                stateful.registerConnection(clientId, registration);
              }
              return Effect.succeed({
                capabilities,
                instructions: options.serverInfo.instructions,
                serverInfo: PublicMcpSchema.Implementation.make({
                  name: options.serverInfo.name,
                  version: options.serverInfo.version,
                  description: options.serverInfo.description,
                  websiteUrl: options.serverInfo.websiteUrl,
                  icons: options.serverInfo.icons
                })
              });
            });
          }),
          setLogLevel: stateful.setLogLevel,
          subscribe: stateful.subscribe,
          unsubscribe: stateful.unsubscribe,
          clientNotification: Effect.fnUntraced(function* (notification, clientId) {
            if (notification._tag === "Initialized") {
              stateful.markInitialized(clientId);
            }
          })
        };
        yield* protocol.installHandlers(options.core, lifecycle, handlerTarget);
      }
      return Context.makeUnsafe(contextMap);
    })
  });
});
/**
 * @internal
 */
export const layer = (protocols, maxSessions) => Layer.effect(ServerRuntime)(make(protocols, maxSessions));
//# sourceMappingURL=mcpRuntime.js.map