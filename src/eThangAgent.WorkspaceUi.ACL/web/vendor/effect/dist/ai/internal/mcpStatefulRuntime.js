/**
 * Stateful lifecycle storage for MCP revisions before v2026-07-28.
 */
import * as Effect from "../../Effect.js";
import * as LogLevel from "../../LogLevel.js";
import * as PublicMcpSchema from "../McpSchema.js";
import * as McpProtocol from "./mcpProtocol.js";
const MCP_SESSION_ID_HEADER = "mcp-session-id";
const makeSession = registration => ({
  initializePayload: registration.initializePayload,
  negotiatedProfile: registration.negotiatedProfile,
  protocol: registration.protocol,
  resourceSubscriptions: registration.supportsResourceSubscriptions ? new Set() : undefined,
  listChangeRevision: registration.listChangeRevision,
  logLevel: {
    _tag: "Effect",
    level: registration.logLevel
  },
  inFlight: 0
});
/**
 * @internal
 */
export const make = maxSessions => {
  // Idle sessions are ordered by their last completed POST, oldest first.
  const bySessionId = new Map();
  const byClientId = new Map();
  const initializedClientIds = new Set();
  const resolveSession = (clientId, headers) => {
    const sessionId = headers[MCP_SESSION_ID_HEADER];
    return sessionId === undefined ? byClientId.get(clientId) : bySessionId.get(sessionId);
  };
  const effectLogLevel = (clientId, headers, fallback) => {
    const session = resolveSession(clientId, headers);
    return session?.logLevel._tag === "Mcp" ? McpProtocol.mcpLogLevels[session.logLevel.level].effect : session?.logLevel.level ?? fallback;
  };
  return {
    registerHttp: (sessionId, registration, held = false) => {
      for (const [id, existing] of bySessionId) {
        if (bySessionId.size < maxSessions) break;
        if (existing.inFlight === 0) {
          bySessionId.delete(id);
        }
      }
      const session = makeSession(registration);
      if (held) session.inFlight = 1;
      bySessionId.set(sessionId, session);
      return session;
    },
    registerConnection: (clientId, registration) => {
      const session = makeSession(registration);
      byClientId.set(clientId, session);
      return session;
    },
    acquireHttpSession: sessionId => {
      const session = bySessionId.get(sessionId);
      if (session === undefined) return false;
      session.inFlight++;
      return true;
    },
    releaseHttpSession: sessionId => {
      const session = bySessionId.get(sessionId);
      if (session !== undefined && --session.inFlight === 0) {
        bySessionId.delete(sessionId);
        bySessionId.set(sessionId, session);
      }
    },
    resolve: resolveSession,
    resolveSessionId: sessionId => bySessionId.get(sessionId),
    terminateSession: sessionId => bySessionId.delete(sessionId),
    setLogLevel: (level, clientId, headers) => Effect.sync(() => {
      const session = resolveSession(clientId, headers);
      if (session !== undefined) {
        session.logLevel = {
          _tag: "Mcp",
          level
        };
      }
    }),
    subscribe: (uri, clientId, headers) => {
      const subscriptions = resolveSession(clientId, headers)?.resourceSubscriptions;
      if (subscriptions === undefined) {
        return Effect.fail(new McpProtocol.ProtocolError({
          code: PublicMcpSchema.METHOD_NOT_FOUND_ERROR_CODE,
          message: "Resource subscriptions are not supported"
        }));
      }
      return Effect.sync(() => subscriptions.add(uri)).pipe(Effect.asVoid);
    },
    unsubscribe: (uri, clientId, headers) => {
      const subscriptions = resolveSession(clientId, headers)?.resourceSubscriptions;
      if (subscriptions === undefined) {
        return Effect.fail(new McpProtocol.ProtocolError({
          code: PublicMcpSchema.METHOD_NOT_FOUND_ERROR_CODE,
          message: "Resource subscriptions are not supported"
        }));
      }
      return Effect.sync(() => subscriptions.delete(uri)).pipe(Effect.asVoid);
    },
    effectLogLevel,
    canDeliver: (clientId, headers, notification, fallbackLogLevel, listChangeRevision) => {
      const session = resolveSession(clientId, headers);
      if (listChangeRevision !== undefined) {
        // A client without a session on this channel has not initialized.
        return session !== undefined && listChangeRevision > session.listChangeRevision;
      }
      if (notification._tag === "LoggingMessage") {
        const minimum = session?.logLevel;
        return minimum?._tag === "Mcp" ? McpProtocol.mcpLogLevels[notification.level].order >= McpProtocol.mcpLogLevels[minimum.level].order : LogLevel.isGreaterThanOrEqualTo(McpProtocol.mcpLogLevels[notification.level].effect, minimum?.level ?? fallbackLogLevel);
      }
      return notification._tag !== "ResourceUpdated" || session?.resourceSubscriptions?.has(notification.uri) === true;
    },
    markInitialized: clientId => {
      initializedClientIds.add(clientId);
    },
    initializedClientIds: () => initializedClientIds.values(),
    disconnect: clientId => {
      byClientId.delete(clientId);
      initializedClientIds.delete(clientId);
    }
  };
};
//# sourceMappingURL=mcpStatefulRuntime.js.map