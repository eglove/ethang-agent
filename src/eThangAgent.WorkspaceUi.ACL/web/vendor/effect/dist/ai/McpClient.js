/**
 * Connects to MCP servers with scoped Effect clients.
 *
 * Clients discover tools, prompts, resources and Agent Skills using the protocol revision
 * selected by their transport. `callTool` returns tool-reported errors as results; supplying a schema
 * turns them into a `ToolError` reason that retains the original result. Transport and
 * protocol failures fail the Effect. Interactive server requests, subscriptions, OAuth
 * and retries are not included.
 *
 * @stability experimental
 * @since 4.0.6
 */
import * as ByteSize from "../ByteSize.js";
import * as Context from "../Context.js";
import * as Digest from "../crypto/Digest.js";
import * as Deferred from "../Deferred.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import * as Base64 from "../encoding/Base64.js";
import * as Sse from "../encoding/Sse.js";
import * as Equal from "../Equal.js";
import * as HttpClient from "../http/HttpClient.js";
import * as HttpClientRequest from "../http/HttpClientRequest.js";
import * as Layer from "../Layer.js";
import * as Option from "../Option.js";
import * as Predicate from "../Predicate.js";
import { ChildProcessSpawner } from "../process/ChildProcessSpawner.js";
import * as Queue from "../Queue.js";
import * as Schema from "../Schema.js";
import * as Stream from "../Stream.js";
import { BASE64_SENTINEL_PREFIX, BASE64_SENTINEL_SUFFIX } from "./internal/mcpProtocol.js";
import * as McpSkills from "./internal/mcpSkills.js";
import { ClosedError, ConfigurationError, HttpError, InputRequiredError, isMcpClientError, LimitError, McpClientError, ProtocolError, TimeoutError, ToolError, TransportError, UnsupportedError, ValidationError } from "./McpClientError.js";
import * as McpSchema from "./McpSchema.js";
import * as Prompt from "./Prompt.js";
import * as Tool from "./Tool.js";
import * as Toolkit from "./Toolkit.js";
/**
 * Service tag for applications that provide one default MCP connection.
 *
 * @stability experimental
 * @category services
 * @since 4.0.6
 */
export const McpClient = /*#__PURE__*/Context.Service("effect/ai/McpClient");
/**
 * Returns whether a value is an MCP client.
 *
 * @stability experimental
 * @category guards
 * @since 4.0.6
 */
export const isMcpClient = value => Predicate.hasProperty(value, TypeId);
// =============================================================================
// Constructors
// =============================================================================
/**
 * Constructs and connects a client using the supplied MCP transport service and its protocol adapter.
 *
 * **Details**
 *
 * `name`, `version` and the optional `title`, `description`, `websiteUrl` and
 * `icons` identify the client to the server. `timeout` defaults to 60 seconds
 * and bounds initialization and each complete `listTools`, `listToolsWithCacheHint`,
 * `listPrompts`, `listResources`, `listSkills` or `readResourceDirectory` scan.
 * `discoveryLimits` sets the default scan limits of 100 pages and 10,000
 * items. `callTool`, `getPrompt`, `readResource`, `getSkill` and
 * `readSkillResource` have no deadline unless their own `timeout` option is
 * supplied.
 *
 * `extensions` selects the protocol extensions the client declares. With
 * `skills: true` it declares the Skills extension (SEP-2640) and enables
 * `listSkills`, `getSkill`, `readResourceDirectory` and `readSkillResource`;
 * without it they fail with a `ConfigurationError`. They run only against a
 * server that declares the extension too, and skill entries are checked
 * against its rules. `readSkillResource` checks digests with SHA-256 on
 * `crypto.subtle`.
 * `capabilities` declares elicitation, sampling or roots support for `2026-07-28`
 * tool call continuations; earlier revisions reject them with `ConfigurationError`.
 * Schema decoding requires the schema's services from the caller.
 *
 * @stability experimental
 * @category constructors
 * @since 4.0.6
 */
export const make = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const transport = yield* Transport;
  const protocol = transport.protocol;
  const version = protocol.protocolVersion;
  const modern = version === "2026-07-28";
  const timeout = options.timeout ?? DEFAULT_TIMEOUT;
  const discoveryLimits = yield* resolveDiscoveryLimits(options.discoveryLimits, DEFAULT_DISCOVERY_LIMITS);
  const closed = yield* Deferred.make();
  yield* Effect.addFinalizer(() => Deferred.fail(closed, fail(new ClosedError({
    description: "MCP client scope closed"
  }))));
  let nextId = 1;
  const clientInfo = encodeImplementation({
    name: options.name,
    title: options.title,
    version: options.version,
    description: options.description,
    websiteUrl: options.websiteUrl,
    icons: options.icons
  });
  // Modern requests carry the client identity in every request.
  // https://modelcontextprotocol.io/specification/2026-07-28/basic/index
  const skillsEnabled = options.extensions?.skills === true;
  const inputCapabilities = normalizeInputCapabilities(options.capabilities);
  // Earlier revisions request input via server-to-client RPCs, which this client does not handle.
  if (!modern && Object.keys(inputCapabilities).length > 0) {
    return yield* fail(new ConfigurationError({
      description: "MCP client input capabilities require protocol 2026-07-28"
    }));
  }
  const clientCapabilities = {
    ...inputCapabilities,
    ...(skillsEnabled ? {
      extensions: {
        [McpSkills.EXTENSION_ID]: {}
      }
    } : {})
  };
  const meta = {
    "io.modelcontextprotocol/protocolVersion": version,
    "io.modelcontextprotocol/clientInfo": clientInfo,
    "io.modelcontextprotocol/clientCapabilities": clientCapabilities
  };
  const request = Effect.fnUntraced(function* (method, params, tool, onValidated) {
    const rpc = protocol.clientRpcs.requests.get(method);
    if (rpc === undefined) {
      return yield* fail(new UnsupportedError({
        description: `Unsupported MCP method: ${method}`
      }));
    }
    const codecs = protocol.payloadCodecs(rpc);
    const payload = yield* codecs.decode(modern ? {
      ...params,
      _meta: meta
    } : params).pipe(Effect.flatMap(codecs.encode), Effect.mapError(validationError));
    const response = yield* transport.request({
      jsonrpc: "2.0",
      id: nextId++,
      method,
      params: payload
    }, tool);
    if ("error" in response) {
      return yield* fail(new ProtocolError({
        code: response.error.code,
        data: response.error.data,
        description: response.error.message
      }));
    }
    let result = response.result;
    // Older modern peers may omit the complete discriminator.
    if (modern && isRecord(result) && result.resultType === undefined) result = {
      ...result,
      resultType: "complete"
    };
    if (method === "tools/list" && isRecord(result) && Array.isArray(result.tools)) {
      result = {
        ...result,
        tools: result.tools.filter(tool => !requiresTasks(tool))
      };
    }
    const validated = yield* decodeUnknown(rpc.successSchema, result);
    if (isRecord(validated) && validated.resultType === "input_required") {
      if (method !== "tools/call") {
        return yield* fail(new UnsupportedError({
          description: "MCP input continuation is not supported"
        }));
      }
      // The wire schema guarantees `inputRequests` or `requestState`; the error schema drops the other fields.
      return yield* fail(new InputRequiredError({
        result: validated
      }));
    }
    const publicRpc = publicRpcs.get(method);
    const decoded = publicRpc === undefined ? validated : yield* decodeUnknown(publicRpc.successSchema, result);
    onValidated?.(validated);
    return decoded;
  });
  // Initialization and discovery default to `timeout`; other operations are bounded only on request.
  const withDeadline = (effect, operation, duration) => {
    const open = Effect.raceFirst(effect, Deferred.await(closed));
    return duration === undefined ? open : open.pipe(Effect.timeoutOrElse({
      duration,
      orElse: () => Effect.fail(fail(new TimeoutError({
        operation
      })))
    }));
  };
  const initialize = Effect.gen(function* () {
    if (!modern) {
      return yield* request("initialize", {
        protocolVersion: version,
        capabilities: clientCapabilities,
        clientInfo
      });
    }
    const discover = request("server/discover", {});
    // Retry once when the server rejects a version that it reports as supported.
    return yield* discover.pipe(Effect.catchIf(error => {
      const reason = error.reason;
      if (reason._tag !== "ProtocolError" && reason._tag !== "HttpError") return false;
      const rejection = Option.getOrUndefined(decodeVersionRejection(reason.data));
      return reason.code === McpSchema.UNSUPPORTED_PROTOCOL_VERSION_ERROR_CODE && rejection?.requested === version && rejection.supported.includes(version);
    }, () => discover));
  });
  const {
    capabilities,
    instructions,
    serverInfo
  } = yield* withDeadline(Effect.gen(function* () {
    const result = yield* initialize;
    if (modern ? !result.supportedVersions?.includes(version) : result.protocolVersion !== version) {
      return yield* fail(new UnsupportedError({
        description: "Server does not support the explicitly selected protocol version"
      }));
    }
    const identity = modern ? result._meta?.["io.modelcontextprotocol/serverInfo"] : result.serverInfo;
    const capabilities = yield* decodeServerCapabilities(result.capabilities);
    const serverInfo = identity === undefined ? undefined : yield* decodeImplementation(identity);
    if (!modern) yield* transport.notify({
      jsonrpc: "2.0",
      method: "notifications/initialized"
    });
    return {
      capabilities,
      instructions: result.instructions,
      serverInfo
    };
  }).pipe(Effect.mapError(cause => Schema.isSchemaError(cause) ? fail(new ProtocolError({
    description: "Invalid MCP initialization result",
    cause
  })) : cause)), "initialization", timeout);
  // Retrieval requires the capability; discovery treats a missing one as empty.
  const call = (kind, method, params, tool) => capabilities[kind] === undefined ? Effect.fail(fail(new UnsupportedError({
    description: `Server does not advertise ${kind}`
  }))) : request(method, params, tool);
  const paginate = Effect.fnUntraced(function* (label, method, key, params, limits, onPage) {
    const items = [];
    const cursors = new Set();
    let cursor;
    for (let page = 0; page < limits.maxPages; page++) {
      const result = yield* request(method, cursor === undefined ? params : {
        ...params,
        cursor
      }, undefined, onPage);
      if (items.length + result[key].length > limits.maxItems) {
        return yield* limitError(`MCP ${label} discovery exceeded its item limit`);
      }
      for (const item of result[key]) items.push(item);
      if (result.nextCursor === undefined) return items;
      if (cursors.has(result.nextCursor)) {
        return yield* limitError(`MCP ${label} discovery repeated a cursor`);
      }
      cursors.add(cursor = result.nextCursor);
    }
    return yield* limitError(`MCP ${label} discovery exceeded its page limit`);
  });
  const list = kind => Effect.fnUntraced(function* (callOptions) {
    const limits = yield* resolveDiscoveryLimits(callOptions?.limits, discoveryLimits);
    if (capabilities[kind] === undefined) return [];
    return yield* paginate(kind, `${kind}/list`, kind, {}, limits);
  }, (effect, callOptions) => withDeadline(effect, `${kind} discovery`, callOptions?.timeout ?? timeout));
  // Hosts must not call the extension's methods unless the server declares it,
  // and the extension requires the resources capability.
  const skillsSettings = capabilities.extensions?.[McpSkills.EXTENSION_ID];
  const servesSkills = isRecord(skillsSettings) && capabilities.resources !== undefined;
  const servesDirectories = servesSkills && isRecord(skillsSettings) && skillsSettings.directoryRead === true;
  const digest = yield* Effect.provide(Digest.Digest, Digest.layerWebCrypto);
  const invalid = description => Effect.fail(fail(new ValidationError({
    description
  })));
  const unsupported = description => Effect.fail(fail(new UnsupportedError({
    description
  })));
  const requireSkillsOption = skillsEnabled ? Effect.void : Effect.fail(fail(new ConfigurationError({
    description: "MCP skills methods require extensions: { skills: true }"
  })));
  const decodeSkill = Effect.fnUntraced(function* (entry) {
    const skill = yield* decodeUnknown(McpSchema.Skill, entry);
    const problem = McpSkills.entryProblem(skill);
    return problem === undefined ? skill : yield* invalid(`Invalid MCP skill ${skill.uri}: ${problem}`);
  });
  const listSkills = Effect.fnUntraced(function* (options) {
    yield* requireSkillsOption;
    const limits = yield* resolveDiscoveryLimits(options?.limits, discoveryLimits);
    if (!servesSkills) return [];
    const entries = yield* paginate("skills", "skills/list", "skills", {}, limits);
    // A catalog that changes between pages can list a skill twice; the first entry wins.
    const skills = new Map();
    for (const entry of entries) {
      const decoded = yield* Effect.result(decodeSkill(entry));
      if (decoded._tag === "Failure") {
        if (options?.onInvalidSkill === undefined) return yield* Effect.fail(decoded.failure);
        yield* options.onInvalidSkill({
          entry,
          error: decoded.failure
        });
        continue;
      }
      if (!skills.has(decoded.success.uri)) skills.set(decoded.success.uri, decoded.success);
    }
    return Array.from(skills.values());
  }, (effect, callOptions) => withDeadline(effect, "skills discovery", callOptions?.timeout ?? timeout));
  const getSkill = Effect.fnUntraced(function* (params, _options) {
    yield* requireSkillsOption;
    if (!servesSkills) return yield* unsupported("Server does not declare the MCP Skills extension");
    const result = yield* request("skills/get", {
      uri: params.uri
    });
    const skill = yield* decodeSkill(result.skill);
    return skill.uri === params.uri ? skill : yield* invalid(`MCP server returned skill ${skill.uri} for ${params.uri}`);
  }, (effect, _params, callOptions) => withDeadline(effect, "skills/get", callOptions?.timeout));
  const readResourceDirectory = Effect.fnUntraced(function* (params, options) {
    yield* requireSkillsOption;
    const limits = yield* resolveDiscoveryLimits(options?.limits, discoveryLimits);
    if (!servesDirectories) {
      return yield* unsupported("Server does not declare directory reads for the MCP Skills extension");
    }
    const entries = yield* paginate("directory", "resources/directory/read", "resources", {
      uri: params.uri
    }, limits);
    // A directory that changes between pages can list a child twice; the first entry wins.
    const children = new Map();
    for (const entry of entries) {
      const child = yield* decodeUnknown(McpSchema.Resource, entry);
      if (!McpSkills.isDirectChild(params.uri, child.uri)) {
        return yield* invalid(`${child.uri} is not a child of the MCP directory ${params.uri}`);
      }
      if (!children.has(child.uri)) children.set(child.uri, child);
    }
    return Array.from(children.values());
  }, (effect, _params, callOptions) => withDeadline(effect, "directory discovery", callOptions?.timeout ?? timeout));
  const readSkillResource = Effect.fnUntraced(function* (params, _options) {
    yield* requireSkillsOption;
    const {
      skill,
      uri
    } = params;
    // A file missing from the manifest is a change to the skill, not a file to
    // trust. A dynamic skill has no manifest, so any file in its directory is read.
    const manifest = skill.resources === "dynamic" ? undefined : skill.resources;
    const listed = manifest?.find(resource => resource.uri === uri);
    if (manifest === undefined ? !McpSkills.isSkillFile(skill.uri, uri) : listed === undefined) {
      return yield* invalid(`${uri} is not a file of the MCP skill ${skill.uri}`);
    }
    const result = yield* call("resources", "resources/read", {
      uri
    });
    const [content, ...rest] = result.contents;
    if (content === undefined || rest.length > 0 || content.uri !== uri) {
      return yield* invalid(`MCP resources/read returned other contents than ${uri}`);
    }
    const bytes = "text" in content ? encoder.encode(content.text) : content.blob;
    if (listed !== undefined) {
      const actual = `sha256:${yield* digest.digestHex(Digest.sha256, bytes)}`;
      if (bytes.byteLength !== listed.size || actual !== listed.digest) {
        return yield* invalid(`${uri} does not match the digest and size listed by the MCP skill ${skill.uri}`);
      }
    }
    if (uri !== skill.uri) return result;
    // Verified bytes can still carry other frontmatter than the listing, and
    // hosts must not load a skill whose two descriptions differ.
    const frontmatter = McpSkills.parseFrontmatter("text" in content ? content.text : decoder.decode(bytes));
    return frontmatter !== undefined && Equal.equals(frontmatter, skill.frontmatter) ? result : yield* invalid(`The frontmatter of ${uri} differs from the frontmatter listed for the MCP skill`);
  }, (effect, _params, callOptions) => withDeadline(effect, "resources/read", callOptions?.timeout));
  const listToolsWithCacheHint = Effect.fnUntraced(function* (callOptions) {
    const limits = yield* resolveDiscoveryLimits(callOptions?.limits, discoveryLimits);
    if (capabilities.tools === undefined) return {
      tools: [],
      cacheHint: undefined
    };
    let cacheHint;
    // The `2026-07-28` decoder already requires `ttlMs` and `cacheScope` on every page.
    const onPage = modern ? page => {
      const {
        cacheScope,
        ttlMs
      } = page;
      cacheHint = {
        ttlMs: Math.min(cacheHint?.ttlMs ?? ttlMs, ttlMs),
        cacheScope: cacheHint?.cacheScope === "private" ? "private" : cacheScope
      };
    } : undefined;
    const tools = yield* paginate("tools", "tools/list", "tools", {}, limits, onPage);
    return {
      tools: tools.filter(tool => transport.isCallable(tool)),
      cacheHint
    };
  }, (effect, callOptions) => withDeadline(effect, "tools discovery", callOptions?.timeout ?? timeout));
  const callTool = Effect.fnUntraced(function* (params, _options) {
    if (!modern && (params.inputResponses !== undefined || params.requestState !== undefined)) {
      return yield* fail(new ConfigurationError({
        description: "MCP input continuation requires protocol 2026-07-28"
      }));
    }
    const result = yield* call("tools", "tools/call", {
      name: params.tool.name,
      ...(params.arguments === undefined ? {} : {
        arguments: params.arguments
      }),
      ...(params.inputResponses === undefined ? {} : {
        inputResponses: params.inputResponses
      }),
      ...(params.requestState === undefined ? {} : {
        requestState: params.requestState
      })
    }, params.tool);
    if (params.schema === undefined) return result;
    if (result.isError === true) {
      return yield* fail(new ToolError({
        result
      }));
    }
    return yield* Schema.decodeUnknownEffect(params.schema)(result.structuredContent).pipe(Effect.mapError(cause => fail(new ValidationError({
      description: "MCP structured result validation failed",
      cause
    }))));
  }, (effect, _params, callOptions) => withDeadline(effect, "tools/call", callOptions?.timeout));
  return {
    [TypeId]: TypeId,
    protocolVersion: version,
    capabilities,
    serverInfo,
    instructions,
    listTools: callOptions => listToolsWithCacheHint(callOptions).pipe(Effect.map(({
      tools
    }) => tools)),
    listToolsWithCacheHint,
    listPrompts: list("prompts"),
    listResources: list("resources"),
    getPrompt: (params, callOptions) => withDeadline(call("prompts", "prompts/get", {
      name: params.prompt.name,
      ...(params.arguments === undefined ? {} : {
        arguments: params.arguments
      })
    }), "prompts/get", callOptions?.timeout),
    readResource: (params, callOptions) => withDeadline(call("resources", "resources/read", {
      uri: params.uri
    }), "resources/read", callOptions?.timeout),
    listSkills,
    getSkill,
    readResourceDirectory,
    readSkillResource,
    callTool: callTool
  };
});
// =============================================================================
// Toolkit
// =============================================================================
/**
 * Annotation containing the remote descriptor used to bind an MCP tool.
 *
 * **Details**
 *
 * The descriptor is server-provided and should be treated as untrusted.
 *
 * @stability experimental
 * @category services
 * @since 4.1.1
 */
export class ToolDescriptor extends /*#__PURE__*/Context.Service()("effect/ai/McpClient/ToolDescriptor") {}
export function toolkit(client, options = "") {
  return Effect.gen(function* () {
    const config = typeof options === "string" ? {
      prefix: options
    } : options;
    const descriptors = config.tools ?? (yield* client.listTools());
    const complete = config.resultMode === "complete";
    const success = complete ? McpSchema.CallToolResult : Schema.String;
    const failureMode = config.failureMode ?? "error";
    const tools = [];
    const handlers = Object.create(null);
    for (const descriptor of descriptors) {
      const name = `${config.prefix ?? ""}${descriptor.name}`;
      if (!/^[a-zA-Z0-9_-]{1,64}$/.test(name) || Object.hasOwn(handlers, name)) {
        return yield* fail(new ConfigurationError({
          description: `Invalid or duplicate MCP model tool name: ${name}`
        }));
      }
      const spec = {
        parameters: descriptor.inputSchema,
        description: descriptor.description,
        success,
        failure: McpClientError,
        toModelOutput: complete ? toModelOutput : undefined
      };
      // The identical branches narrow `failureMode` to a single `RemoteTool` member.
      let tool = (failureMode === "return" ? Tool.dynamic(name, {
        ...spec,
        failureMode
      }) : Tool.dynamic(name, {
        ...spec,
        failureMode
      })).annotate(Tool.Strict, false).annotate(ToolDescriptor, descriptor);
      if (config.trustAnnotations && descriptor.annotations !== undefined) {
        tool = tool.annotate(Tool.Readonly, descriptor.annotations.readOnlyHint).annotate(Tool.Destructive, descriptor.annotations.destructiveHint).annotate(Tool.Idempotent, descriptor.annotations.idempotentHint).annotate(Tool.OpenWorld, descriptor.annotations.openWorldHint);
        if (descriptor.annotations.title !== undefined) tool = tool.annotate(Tool.Title, descriptor.annotations.title);
      }
      tools.push(config.transformTool === undefined ? tool : config.transformTool(tool, descriptor));
      handlers[name] = Effect.fnUntraced(function* (params) {
        const args = yield* decodeToolArguments(params).pipe(Effect.mapError(cause => fail(new ValidationError({
          description: "MCP tool arguments must be a JSON object",
          cause
        }))));
        const result = yield* client.callTool({
          tool: descriptor,
          arguments: args
        }, {
          timeout: config.timeout
        });
        if (result.isError === true) return yield* fail(new ToolError({
          result
        }));
        return complete ? result : yield* toText(result);
      });
    }
    const toolkit = Toolkit.make(...tools);
    return yield* toolkit.pipe(Effect.provideContext(yield* toolkit.toHandlers(handlers)));
  });
}
// =============================================================================
// Transports
// =============================================================================
/**
 * Service supplied by the built-in MCP transport constructors and layers.
 *
 * **Details**
 *
 * Transport construction owns cleanup through its Effect scope.
 *
 * @stability experimental
 * @category services
 * @since 4.0.6
 */
export const Transport = /*#__PURE__*/Context.Service("effect/ai/McpClient/Transport");
/**
 * Starts a scoped subprocess using newline-delimited JSON-RPC.
 *
 * @stability experimental
 * @category constructors
 * @since 4.0.6
 */
export const stdio = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const maxBytes = yield* messageLimit(options.maxMessageBytes);
  const spawner = yield* ChildProcessSpawner;
  const process = yield* spawner.spawn(options.command).pipe(Effect.mapError(cause => fail(new TransportError({
    description: "Cannot spawn MCP server",
    cause
  }))));
  const pending = new Map();
  const failure = yield* Deferred.make();
  let failed;
  const close = error => Effect.suspend(() => {
    failed ??= error;
    return Deferred.fail(failure, failed);
  });
  const input = yield* Queue.unbounded();
  const write = Effect.fnUntraced(function* (message) {
    if (failed !== undefined) return yield* failed;
    const json = yield* encodeMessage(message, maxBytes);
    yield* Queue.offer(input, json + "\n");
  });
  const receive = Effect.fnUntraced(function* (message) {
    if (isRequest(message)) return yield* write(replyToServer(message));
    if (!isResponse(message)) return;
    // Without an ID the error cannot be correlated, so no pending request can be trusted.
    if (message.id === undefined || message.id === null) {
      return yield* fail(new ProtocolError({
        description: "Server returned an uncorrelated JSON-RPC error"
      }));
    }
    const response = pending.get(message.id);
    if (response !== undefined) yield* Deferred.succeed(response, message);
  });
  yield* Stream.fromQueue(input).pipe(Stream.encodeText, Stream.run(process.stdin), Effect.catch(cause => close(fail(new TransportError({
    description: "MCP stdin failed",
    cause
  })))), Effect.forkScoped);
  yield* Stream.runDrain(process.stderr).pipe(Effect.ignore, Effect.forkScoped);
  const drained = yield* Deferred.make();
  let buffer = "";
  yield* process.stdout.pipe(Stream.decodeText(), Stream.runForEach(Effect.fnUntraced(function* (chunk) {
    buffer += chunk;
    let start = 0;
    let index;
    while ((index = buffer.indexOf("\n", start)) >= 0) {
      const line = buffer.slice(start, index);
      start = index + 1;
      if (line.trim() !== "") yield* receive(yield* parseMessage(line, maxBytes));
    }
    buffer = buffer.slice(start);
    if (buffer.length > maxBytes) {
      return yield* limitError("MCP message exceeds maxMessageBytes");
    }
  })), Effect.mapError(cause => isMcpClientError(cause) ? cause : fail(new TransportError({
    description: "MCP stdout failed",
    cause
  }))), Effect.andThen(Effect.fail(fail(new TransportError({
    description: "MCP server closed stdout"
  })))), Effect.catch(close), Effect.ensuring(Deferred.succeed(drained, undefined)), Effect.forkScoped);
  // Output written just before exit is delivered before pending requests fail.
  yield* process.exitCode.pipe(Effect.map(code => `MCP process exited (${code})`), Effect.orElseSucceed(() => "MCP process exited"), Effect.tap(() => Deferred.await(drained).pipe(Effect.timeoutOption(CLOSE_TIMEOUT))), Effect.flatMap(description => close(fail(new TransportError({
    description
  })))), Effect.forkScoped);
  // Close stdin, then escalate to SIGTERM and SIGKILL if the server does not exit.
  // https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle#stdio
  yield* Effect.addFinalizer(Effect.fnUntraced(function* () {
    yield* close(fail(new ClosedError({
      description: "MCP transport closed"
    })));
    yield* Queue.end(input);
    const exited = yield* process.exitCode.pipe(Effect.timeoutOption(CLOSE_TIMEOUT), Effect.option);
    if (Option.isNone(exited) || Option.isNone(exited.value)) {
      yield* process.kill({
        killSignal: "SIGTERM",
        forceKillAfter: Duration.toMillis(CLOSE_TIMEOUT)
      }).pipe(Effect.ignore);
    }
  }));
  return {
    [TransportTypeId]: TransportTypeId,
    protocol: options.protocol,
    isCallable: () => true,
    notify: write,
    request: Effect.fnUntraced(function* (message) {
      const response = yield* Deferred.make();
      pending.set(message.id, response);
      return yield* write(message).pipe(Effect.andThen(Deferred.await(response)), Effect.raceFirst(Deferred.await(failure)), Effect.onInterrupt(() => message.method === "initialize" ? Effect.void : Deferred.isDone(response).pipe(Effect.flatMap(done => done ? Effect.void : write(cancelled(message.id)).pipe(Effect.ignore)))), Effect.ensuring(Effect.sync(() => pending.delete(message.id))));
    })
  };
});
/**
 * Provides a connected MCP client over stdio using the child process spawner.
 *
 * **Details**
 *
 * The layer scope owns the client and subprocess. The options are those of
 * {@link make} and {@link stdio}.
 *
 * @see {@link layerHttp}
 * @stability experimental
 * @category layers
 * @since 4.0.6
 */
export const layerStdio = options => Layer.effect(McpClient)(make(options)).pipe(Layer.provide(Layer.effect(Transport)(stdio(options))));
/**
 * Creates a Streamable HTTP transport with request-owned JSON or SSE responses.
 *
 * @stability experimental
 * @category constructors
 * @since 4.0.6
 */
export const http = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const maxBytes = yield* messageLimit(options.maxMessageBytes);
  const client = HttpClient.withScope(yield* HttpClient.HttpClient);
  const modern = options.protocol.protocolVersion === "2026-07-28";
  const closed = yield* Deferred.make();
  let failed;
  // Legacy servers may assign a session during initialization.
  let session;
  const baseHeaders = {
    ...options.headers,
    accept: "application/json, text/event-stream",
    "mcp-protocol-version": options.protocol.protocolVersion
  };
  const headers = () => session === undefined ? baseHeaders : {
    ...baseHeaders,
    "mcp-session-id": session
  };
  const httpError = Effect.fnUntraced(function* (response) {
    // Error bodies may carry a JSON-RPC error without an ID, e.g. an unsupported protocol version.
    const remote = mediaType(response) === "application/json" ? yield* readBody(response, maxBytes).pipe(Effect.flatMap(text => parseMessage(text, maxBytes)), Effect.map(message => "error" in message ? message.error : undefined), Effect.orElseSucceed(() => undefined)) : undefined;
    return yield* fail(new HttpError({
      status: response.status,
      code: remote?.code,
      data: remote?.data,
      description: remote?.message,
      wwwAuthenticate: response.headers["www-authenticate"],
      retryAfter: response.headers["retry-after"]
    }));
  });
  // Posts one message and returns the successful response, tracking legacy sessions.
  const send = Effect.fnUntraced(function* (message, tool) {
    if (failed !== undefined) return yield* failed;
    const body = yield* encodeMessage(message, maxBytes);
    const request = HttpClientRequest.post(options.url).pipe(HttpClientRequest.setHeaders({
      ...headers(),
      ...(modern ? yield* routingHeaders(message, tool) : {})
    }), HttpClientRequest.bodyText(body, "application/json"));
    const response = yield* client.execute(request).pipe(
    // Clients using `filterStatusOk` surface error responses as failures.
    Effect.catch(cause => cause.response === undefined ? Effect.fail(fail(new TransportError({
      description: "MCP HTTP request failed",
      cause
    }))) : Effect.succeed(cause.response)));
    // A legacy session ends when the server no longer recognizes its ID.
    if (session !== undefined && response.status === 404) {
      failed ??= fail(new ClosedError({
        sessionExpired: true
      }));
      return yield* failed;
    }
    if (response.status < 200 || response.status >= 300) return yield* httpError(response);
    if (!modern) session = response.headers["mcp-session-id"] ?? session;
    return response;
  });
  const exchange = effect => effect.pipe(Effect.mapError(cause => isMcpClientError(cause) ? cause : fail(new TransportError({
    description: "Cannot read MCP response",
    cause
  }))), Effect.raceFirst(Deferred.await(closed)), Effect.scoped);
  const notify = message => exchange(Effect.asVoid(send(message)));
  const readResponse = Effect.fnUntraced(function* (response, request) {
    const match = Effect.fnUntraced(function* (message) {
      if (isRequest(message)) {
        yield* notify(replyToServer(message));
        return undefined;
      }
      if (!isResponse(message)) return undefined;
      // A response on this exchange belongs to its request; an error may omit the ID.
      if (message.id !== request.id && !("error" in message && message.id == null)) {
        return yield* fail(new ProtocolError({
          description: "HTTP MCP response id does not match its request"
        }));
      }
      return message;
    });
    switch (mediaType(response)) {
      case "application/json":
        {
          const message = yield* match(yield* parseMessage(yield* readBody(response, maxBytes), maxBytes));
          if (message === undefined) break;
          return message;
        }
      case "text/event-stream":
        {
          const events = [];
          const parser = Sse.makeParser(event => {
            // Resumption is unsupported, so retry directives and event IDs are ignored.
            if (event._tag === "Event" && event.data !== "") events.push(event.data);
          }, {
            maxEventSize: maxBytes
          });
          const message = yield* response.stream.pipe(Stream.decodeText(), Stream.flatMap(chunk => {
            const error = parser.feed(chunk);
            const parsed = Stream.fromIterable(events.splice(0));
            // Events before an oversized one can still complete the request.
            return error === undefined ? parsed : parsed.pipe(Stream.concat(Stream.fail(limitError("MCP SSE event exceeds maxMessageBytes"))));
          }), Stream.mapEffect(data => parseMessage(data, maxBytes).pipe(Effect.flatMap(match))), Stream.filter(Predicate.isNotUndefined), Stream.runHead);
          if (Option.isNone(message)) break;
          return message.value;
        }
      default:
        {
          return yield* fail(new ProtocolError({
            description: "Unsupported MCP response Content-Type"
          }));
        }
    }
    return yield* fail(new TransportError({
      description: "MCP response ended before the terminal response"
    }));
  });
  yield* Effect.addFinalizer(Effect.fnUntraced(function* () {
    failed ??= fail(new ClosedError({
      description: "MCP HTTP transport closed"
    }));
    yield* Deferred.fail(closed, failed);
    if (session === undefined || failed.reason._tag !== "ClosedError" || failed.reason.sessionExpired) return;
    // Explicitly terminate a legacy session.
    // https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#session-management
    yield* client.execute(HttpClientRequest.delete(options.url).pipe(HttpClientRequest.setHeaders(headers()))).pipe(Effect.scoped, Effect.timeoutOption(CLOSE_TIMEOUT), Effect.ignore);
  }));
  return {
    [TransportTypeId]: TransportTypeId,
    protocol: options.protocol,
    isCallable: tool => !modern || headerParameters(tool) !== undefined,
    notify,
    request: (message, tool) => exchange(send(message, tool).pipe(Effect.flatMap(response => response.status === 202 || response.status === 204 ? fail(new ProtocolError({
      description: "MCP request received no response"
    })) : readResponse(response, message)))).pipe(
    // Modern servers treat a closed response stream as cancellation.
    Effect.onInterrupt(() => modern || message.method === "initialize" ? Effect.void : notify(cancelled(message.id)).pipe(Effect.timeoutOption(CLOSE_TIMEOUT), Effect.ignore)))
  };
});
/**
 * Provides a connected MCP client over Streamable HTTP using the HTTP client.
 *
 * **Details**
 *
 * The layer scope owns the client and connection. The options are those of
 * {@link make} and {@link http}.
 *
 * **Example** (Providing an HTTP client connection)
 *
 * ```ts import.meta.vitest
 * import { Layer } from "effect"
 * import { McpClient, McpProtocol } from "effect/ai"
 * import { FetchHttpClient } from "effect/http"
 *
 * const ClientLayer = McpClient.layerHttp({
 *   name: "report-workflow",
 *   version: "1.0.0",
 *   protocol: McpProtocol.v2026_07_28,
 *   url: "http://localhost:3000/mcp"
 * }).pipe(Layer.provide(FetchHttpClient.layer))
 * ```
 *
 * @see {@link layerStdio}
 * @stability experimental
 * @category layers
 * @since 4.0.6
 */
export const layerHttp = options => Layer.effect(McpClient)(make(options)).pipe(Layer.provide(Layer.effect(Transport)(http(options))));
// =============================================================================
// Internal
// =============================================================================
const TypeId = "~effect/ai/McpClient";
const TransportTypeId = "~effect/ai/McpClient/Transport";
const DEFAULT_MAX_MESSAGE_BYTES = /*#__PURE__*/ByteSize.mebibytes(16);
const DEFAULT_TIMEOUT = /*#__PURE__*/Duration.seconds(60);
const CLOSE_TIMEOUT = /*#__PURE__*/Duration.seconds(5);
const DEFAULT_DISCOVERY_LIMITS = {
  maxPages: 100,
  maxItems: 10_000
};
const HEADER_TOKEN = /^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/;
const encoder = /*#__PURE__*/new TextEncoder();
const decoder = /*#__PURE__*/new TextDecoder();
const fail = reason => new McpClientError({
  reason
});
const limitError = description => fail(new LimitError({
  description
}));
const normalizeInputCapabilities = capabilities => {
  if (!isRecord(capabilities)) return {};
  const result = {};
  if (isRecord(capabilities.roots)) result.roots = {};
  if (isRecord(capabilities.sampling)) {
    result.sampling = {
      ...(isRecord(capabilities.sampling.context) ? {
        context: {}
      } : {}),
      ...(isRecord(capabilities.sampling.tools) ? {
        tools: {}
      } : {})
    };
  }
  if (isRecord(capabilities.elicitation)) {
    result.elicitation = {
      ...(isRecord(capabilities.elicitation.form) ? {
        form: {}
      } : {}),
      ...(isRecord(capabilities.elicitation.url) ? {
        url: {}
      } : {})
    };
  }
  return result;
};
const resolveDiscoveryLimits = (limits, defaults) => {
  const maxPages = limits?.maxPages ?? defaults.maxPages;
  const maxItems = limits?.maxItems ?? defaults.maxItems;
  return Number.isSafeInteger(maxPages) && maxPages >= 0 && Number.isSafeInteger(maxItems) && maxItems >= 0 ? Effect.succeed({
    maxPages,
    maxItems
  }) : Effect.fail(fail(new ConfigurationError({
    description: "MCP discovery limits must be nonnegative safe integers"
  })));
};
const validationError = cause => fail(new ValidationError({
  description: "Invalid MCP payload",
  cause
}));
const isRecord = Predicate.isReadonlyObject;
const decodeMessage = /*#__PURE__*/Schema.decodeUnknownEffect(McpSchema.JsonRpcMessage, {
  onExcessProperty: "error"
});
const decodeVersionRejection = /*#__PURE__*/Schema.decodeUnknownOption(/*#__PURE__*/Schema.Struct({
  requested: Schema.String,
  supported: /*#__PURE__*/Schema.Array(Schema.String)
}));
const decodeServerCapabilities = /*#__PURE__*/Schema.decodeUnknownEffect(McpSchema.ServerCapabilities);
const decodeImplementation = /*#__PURE__*/Schema.decodeUnknownEffect(McpSchema.Implementation);
const encodeImplementation = /*#__PURE__*/Schema.encodeSync(McpSchema.Implementation);
// The protocol payload codec validates argument values; the toolkit only checks for an object.
const decodeToolArguments = /*#__PURE__*/Schema.decodeUnknownEffect(/*#__PURE__*/Schema.Record(Schema.String, Schema.Unknown));
const decodeUnknown = (schema, value) => Schema.decodeUnknownEffect(schema)(value).pipe(Effect.mapError(validationError));
const publicRpcs = McpSchema.ClientRequestRpcs.requests;
// Tools that require task-augmented execution cannot be called without the tasks extension.
const requiresTasks = tool => isRecord(tool) && isRecord(tool.execution) && tool.execution.taskSupport === "required";
const messageLimit = (input = DEFAULT_MAX_MESSAGE_BYTES) => {
  const bytes = Option.flatMap(ByteSize.fromInput(input), ByteSize.toNumber);
  return Option.isSome(bytes) && bytes.value > 0 ? Effect.succeed(bytes.value) : Effect.fail(fail(new ConfigurationError({
    description: "maxMessageBytes must be a positive safe integer"
  })));
};
const encodeMessage = /*#__PURE__*/Effect.fnUntraced(function* (message, maxBytes) {
  const json = yield* Effect.try({
    try: () => JSON.stringify(message),
    catch: cause => fail(new TransportError({
      description: "Cannot encode MCP message",
      cause
    }))
  });
  if (encoder.encode(json).length > maxBytes) {
    return yield* limitError("MCP message exceeds maxMessageBytes");
  }
  return json;
});
const parseMessage = /*#__PURE__*/Effect.fnUntraced(function* (text, maxBytes) {
  if (encoder.encode(text).length > maxBytes) {
    return yield* limitError("MCP message exceeds maxMessageBytes");
  }
  const json = yield* Effect.try({
    try: () => JSON.parse(text),
    catch: cause => fail(new ProtocolError({
      description: "Invalid MCP JSON",
      cause
    }))
  });
  return yield* decodeMessage(json).pipe(Effect.mapError(cause => fail(new ProtocolError({
    description: "Invalid JSON-RPC message",
    cause
  }))));
});
const isRequest = message => "method" in message && "id" in message;
const isResponse = message => !("method" in message);
// The client advertises no capability that lets a server send it requests, so it answers pings and
// declines every other server request.
const replyToServer = request => request.method === "ping" ? {
  jsonrpc: "2.0",
  id: request.id,
  result: {}
} : {
  jsonrpc: "2.0",
  id: request.id,
  error: {
    code: McpSchema.METHOD_NOT_FOUND_ERROR_CODE,
    message: `Unsupported MCP method: ${request.method}`
  }
};
const cancelled = id => ({
  jsonrpc: "2.0",
  method: "notifications/cancelled",
  params: {
    requestId: id
  }
});
// =============================================================================
// Internal: Streamable HTTP
// =============================================================================
const mediaType = response => response.headers["content-type"]?.split(";", 1)[0].trim().toLowerCase();
const readBody = (response, maxBytes) => response.stream.pipe(Stream.mapError(cause => fail(new TransportError({
  description: "Cannot read MCP response",
  cause
}))), Stream.limitBytes(maxBytes, () => Stream.fail(limitError("MCP response exceeds maxMessageBytes"))), Stream.mkUint8Array, Effect.map(bytes => decoder.decode(bytes)));
// Values that are not plain visible ASCII are sent Base64 encoded.
// https://modelcontextprotocol.io/specification/2026-07-28/basic/transports#custom-headers-from-tool-parameters
const headerValue = value => /^[\x20-\x7e]*$/.test(value) && value.trim() === value && !(value.startsWith(BASE64_SENTINEL_PREFIX) && value.endsWith(BASE64_SENTINEL_SUFFIX)) ? value : `${BASE64_SENTINEL_PREFIX}${Base64.encode(value)}${BASE64_SENTINEL_SUFFIX}`;
// JSON Schema keywords whose values are schemas, maps of schemas or arrays of schemas.
const SCHEMA_KEYWORDS = /*#__PURE__*/new Set(["additionalProperties", "unevaluatedProperties", "propertyNames", "items", "additionalItems", "unevaluatedItems", "contains", "not", "if", "then", "else", "contentSchema"]);
const SCHEMA_MAP_KEYWORDS = /*#__PURE__*/new Set(["properties", "patternProperties", "$defs", "definitions", "dependentSchemas", "dependencies"]);
const SCHEMA_ARRAY_KEYWORDS = /*#__PURE__*/new Set(["allOf", "anyOf", "oneOf", "prefixItems", "items"]);
// Collects `x-mcp-header` annotations along chains of `properties` keys, or
// returns undefined when an annotation is invalid or found anywhere else.
// https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http#schema-extension
const headerParameters = tool => {
  const parameters = [];
  const names = new Set();
  // `path` is undefined once the traversal leaves a properties-only chain.
  const visit = (schema, path) => {
    if (!isRecord(schema)) return true;
    const name = schema["x-mcp-header"];
    if (name !== undefined) {
      if (path === undefined || path.length === 0 || typeof name !== "string" || !HEADER_TOKEN.test(name) || names.has(name.toLowerCase()) || !["string", "integer", "boolean"].includes(schema.type)) return false;
      names.add(name.toLowerCase());
      parameters.push({
        path,
        header: `mcp-param-${name.toLowerCase()}`,
        type: schema.type
      });
    }
    return Object.entries(schema).every(([keyword, value]) => {
      if (SCHEMA_MAP_KEYWORDS.has(keyword) && isRecord(value)) {
        return Object.entries(value).every(([key, child]) => visit(child, keyword === "properties" && path !== undefined ? [...path, key] : undefined));
      }
      if (Array.isArray(value)) {
        return !SCHEMA_ARRAY_KEYWORDS.has(keyword) || value.every(child => visit(child, undefined));
      }
      return !SCHEMA_KEYWORDS.has(keyword) || visit(value, undefined);
    });
  };
  return visit(tool.inputSchema, []) ? parameters : undefined;
};
const routingHeaders = /*#__PURE__*/Effect.fnUntraced(function* (message, tool) {
  if (!("method" in message)) return {};
  const headers = {
    "mcp-method": message.method
  };
  const params = message.params ?? {};
  const name = message.method === "resources/read" ? params.uri : params.name;
  if (typeof name === "string" && (message.method === "tools/call" || message.method === "prompts/get" || message.method === "resources/read")) {
    headers["mcp-name"] = headerValue(name);
  }
  if (message.method !== "tools/call") return headers;
  const parameters = tool === undefined ? undefined : headerParameters(tool);
  if (parameters === undefined) {
    return yield* fail(new UnsupportedError({
      description: "Tool has invalid x-mcp-header annotations"
    }));
  }
  for (const {
    header,
    path,
    type
  } of parameters) {
    let value = params.arguments;
    for (const key of path) value = isRecord(value) && Object.hasOwn(value, key) ? value[key] : undefined;
    if (value === undefined || value === null) continue;
    if (type === "integer" ? !Number.isSafeInteger(value) : typeof value !== type) {
      return yield* fail(new ValidationError({
        description: `Invalid value for MCP header parameter ${header}`
      }));
    }
    headers[header] = headerValue(String(value));
  }
  return headers;
});
const toModelOutput = result => {
  const parts = [];
  for (const block of result.content) {
    switch (block.type) {
      case "text":
        {
          parts.push(Prompt.textPart({
            text: block.text
          }));
          break;
        }
      case "image":
      case "audio":
        {
          parts.push(Prompt.filePart({
            mediaType: block.mimeType,
            data: block.data
          }));
          break;
        }
      case "resource_link":
        {
          parts.push(Prompt.textPart({
            text: resourceLinkText(block)
          }));
          break;
        }
      case "resource":
        {
          parts.push("text" in block.resource ? Prompt.textPart({
            text: block.resource.text
          }) : Prompt.filePart({
            mediaType: block.resource.mimeType ?? "application/octet-stream",
            data: block.resource.blob
          }));
          break;
        }
    }
  }
  if (parts.length === 0 && result.structuredContent !== undefined) {
    parts.push(Prompt.textPart({
      text: JSON.stringify(result.structuredContent)
    }));
  }
  return parts;
};
const resourceLinkText = link => `${link.title ?? link.name}: ${link.uri}${link.description === undefined ? "" : `\n${link.description}`}`;
const toText = result => {
  const unsupported = content => Effect.fail(fail(new UnsupportedError({
    description: `MCP ${content} requires an application text converter`,
    result
  })));
  const parts = [];
  for (const block of result.content) {
    switch (block.type) {
      case "text":
        {
          parts.push(block.text);
          break;
        }
      case "resource_link":
        {
          parts.push(resourceLinkText(block));
          break;
        }
      case "resource":
        {
          if (!("text" in block.resource)) return unsupported("binary resources");
          parts.push(block.resource.text);
          break;
        }
      default:
        {
          return unsupported(`${block.type} content`);
        }
    }
  }
  return Effect.succeed(parts.length === 0 && result.structuredContent !== undefined ? JSON.stringify(result.structuredContent) : parts.join("\n"));
};
//# sourceMappingURL=McpClient.js.map