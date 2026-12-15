/**
 * Version-neutral MCP server records and semantic operations.
 */
import * as Arr from "../../Array.js";
import * as Cause from "../../Cause.js";
import * as Data from "../../Data.js";
import * as Effect from "../../Effect.js";
import * as McpSchema from "../McpSchema.js";
/**
 * @internal
 */
export const OperationOutcome = {
  Complete: value => ({
    _tag: "Complete",
    value
  }),
  InputRequired: fields => ({
    _tag: "InputRequired",
    ...fields
  })
};
// NOTE: McpInvocation is runtime context, not a wire DTO. It combines the
// negotiated profile with the request-scoped service used by handlers.
/**
 * @internal
 */
export class ResourceNotFound extends /*#__PURE__*/Data.TaggedError("ResourceNotFound") {}
// NOTE: Core errors preserve semantic failure categories before adapters map
// them to dated MCP error codes and messages.
/**
 * @internal
 */
export class ToolNotFound extends /*#__PURE__*/Data.TaggedError("ToolNotFound") {}
/**
 * @internal
 */
export class InvalidToolInput extends /*#__PURE__*/Data.TaggedError("InvalidToolInput") {}
/**
 * @internal
 */
export class InvalidToolContinuation extends /*#__PURE__*/Data.TaggedError("InvalidToolContinuation") {}
/**
 * @internal
 */
export class ToolExecutionError extends /*#__PURE__*/Data.TaggedError("ToolExecutionError") {}
/**
 * @internal
 */
export class UnsupportedByProtocol extends /*#__PURE__*/Data.TaggedError("UnsupportedByProtocol") {}
/**
 * A request rejected outside the handler, for example by MCP middleware.
 * Adapters send it as a JSON-RPC error with its code, message and data, never
 * as a tool result. `error` keeps the original failure for in-process callers.
 *
 * @internal
 */
export class RequestRejected extends /*#__PURE__*/Data.TaggedError("RequestRejected") {}
/**
 * @internal
 */
export class SkillNotFound extends /*#__PURE__*/Data.TaggedError("SkillNotFound") {}
/**
 * @internal
 */
export class DirectoryNotFound extends /*#__PURE__*/Data.TaggedError("DirectoryNotFound") {}
/**
 * @internal
 */
export class PromptNotFound extends /*#__PURE__*/Data.TaggedError("PromptNotFound") {}
/**
 * @internal
 */
export const ClientNotification = /*#__PURE__*/Data.taggedEnum();
/**
 * @internal
 */
export const ServerNotification = /*#__PURE__*/Data.taggedEnum();
// Whether one skill directory contains the other, or both are the same.
const skillsOverlap = (a, b) => {
  const rootA = a.slice(0, -"/SKILL.md".length);
  const rootB = b.slice(0, -"/SKILL.md".length);
  return rootA === rootB || rootA.startsWith(`${rootB}/`) || rootB.startsWith(`${rootA}/`);
};
/**
 * @internal
 */
export const make = /*#__PURE__*/Effect.sync(() => {
  const registrations = new Map();
  const toolSources = [];
  const resourceRegistrations = [];
  const resourceTemplateRegistrations = [];
  const promptRegistrations = new Map();
  const skillRegistrations = new Map();
  const skillFiles = new Set();
  const completionRegistrations = new Map();
  const filterList = (registrations, invocation) => Effect.map(Effect.filter(Arr.filter(registrations, entry => entry.isVisible(invocation.protocol)), entry => entry.visible === undefined ? Effect.succeed(true) : entry.visible(invocation)), entries => entries.map(entry => entry.descriptor));
  const toolSource = name => toolSources.find(source => source.owns(name));
  const tools = {
    register: registration => Effect.sync(() => {
      registrations.set(registration.descriptor.name, registration);
    }),
    registerSource: source => Effect.sync(() => {
      toolSources.push(source);
    }),
    list: invocation => {
      const registered = filterList(registrations.values(), invocation);
      if (toolSources.length === 0) {
        return registered;
      }
      // Tools registered at this point (even hidden) take precedence over the
      // sources, and each name is listed once.
      const seen = new Set(registrations.keys());
      return Effect.map(Effect.all([registered, ...toolSources.map(source => Effect.map(source.list(invocation), Arr.filter(({
        name
      }) => {
        if (seen.has(name) || toolSource(name) !== source) {
          return false;
        }
        seen.add(name);
        return true;
      })))], {
        concurrency: "unbounded"
      }), Arr.flatten);
    },
    call: (call, invocation, beforeHandle) => Effect.suspend(() => {
      const registration = registrations.get(call.name);
      if (registration === undefined) {
        const source = toolSource(call.name);
        return source === undefined ? new ToolNotFound({
          name: call.name
        }) : source.handle(call, invocation);
      }
      if (!registration.isVisible(invocation.protocol)) {
        return new ToolNotFound({
          name: call.name
        });
      }
      return registration.handle(call, invocation, beforeHandle === undefined ? Effect.void : Effect.suspend(() => beforeHandle(registration.descriptor)));
    })
  };
  const resources = {
    register: registration => {
      const index = resourceRegistrations.findIndex(entry => entry.descriptor.uri === registration.descriptor.uri);
      if (index === -1) {
        resourceRegistrations.push(registration);
      } else {
        resourceRegistrations[index] = registration;
      }
    },
    registerTemplate: registration => Effect.sync(() => {
      const index = resourceTemplateRegistrations.findIndex(entry => entry.descriptor.uriTemplate === registration.descriptor.uriTemplate);
      if (index === -1) {
        resourceTemplateRegistrations.push(registration);
      } else {
        resourceTemplateRegistrations[index] = registration;
      }
    }),
    list: invocation => filterList(resourceRegistrations, invocation),
    listTemplates: invocation => filterList(resourceTemplateRegistrations, invocation),
    read: Effect.fnUntraced(function* (uri, invocation) {
      const resource = resourceRegistrations.find(entry => entry.descriptor.uri === uri);
      if (resource !== undefined && resource.isVisible(invocation.protocol)) {
        return yield* resource.read(invocation);
      }
      for (const template of resourceTemplateRegistrations) {
        const params = template.match(uri);
        if (params !== undefined && template.isVisible(invocation.protocol)) {
          return yield* template.read(uri, params, invocation);
        }
      }
      return yield* new ResourceNotFound({
        uri
      });
    })
  };
  const prompts = {
    register: registration => Effect.sync(() => {
      promptRegistrations.set(registration.descriptor.name, registration);
    }),
    list: invocation => filterList(promptRegistrations.values(), invocation),
    get: Effect.fnUntraced(function* (name, args, invocation) {
      const registration = promptRegistrations.get(name);
      if (registration === undefined || !registration.isVisible(invocation.protocol)) {
        return yield* new PromptNotFound({
          name
        });
      }
      return yield* registration.get(args, invocation);
    })
  };
  const completions = {
    register: (key, complete) => Effect.sync(() => {
      completionRegistrations.set(key, complete);
    }),
    complete: Effect.fnUntraced(function* (request, invocation) {
      const key = request.reference.type === "prompt" ? `prompt/${request.reference.name}/${request.argument.name}` : `resource/${request.reference.uriTemplate}/${request.argument.name}`;
      const complete = completionRegistrations.get(key);
      if (complete === undefined) {
        return yield* new McpSchema.InvalidParams({
          message: "Unknown completion reference or argument"
        });
      }
      const result = yield* complete(request, invocation);
      const values = Arr.take(result.values, 100);
      return {
        ...result,
        values,
        hasMore: result.hasMore === true || values.length < result.values.length
      };
    })
  };
  const skills = {
    register: registration => Effect.suspend(() => {
      const {
        uri,
        resources
      } = registration.entry;
      const fail = reason => Effect.fail(new Cause.IllegalArgumentError(`Skill ${uri}: ${reason}`));
      for (const other of skillRegistrations.keys()) {
        if (skillsOverlap(uri, other)) return fail(`its directory overlaps the skill ${other}`);
      }
      const files = resources === "dynamic" ? [] : resources.map(resource => resource.uri);
      for (const file of files) {
        if (resourceRegistrations.some(entry => entry.descriptor.uri === file)) {
          return fail(`${file} is already registered as a resource`);
        }
      }
      skillRegistrations.set(uri, registration);
      for (const file of files) skillFiles.add(file);
      return Effect.void;
    }),
    ownsFile: uri => skillFiles.has(uri),
    list: invocation => filterList(Array.from(skillRegistrations.values(), registration => ({
      descriptor: registration.entry,
      isVisible: registration.isVisible,
      visible: registration.visible
    })), invocation),
    get: (uri, invocation) => Effect.suspend(() => {
      const registration = skillRegistrations.get(uri);
      return registration !== undefined && registration.isVisible(invocation.protocol) ? registration.get(invocation) : Effect.fail(new SkillNotFound({
        uri
      }));
    }),
    readDirectory: Effect.fnUntraced(function* (uri, invocation) {
      const children = new Map();
      let found = false;
      for (const registration of skillRegistrations.values()) {
        const own = registration.directory(uri);
        if (own === undefined || !registration.isVisible(invocation.protocol)) continue;
        if (registration.visibleInDirectories !== undefined && !(yield* registration.visibleInDirectories(invocation))) continue;
        found = true;
        for (const child of own) children.set(child.uri, child);
      }
      if (!found) {
        return yield* new DirectoryNotFound({
          uri
        });
      }
      return Array.from(children.values()).sort((a, b) => a.uri < b.uri ? -1 : a.uri > b.uri ? 1 : 0);
    })
  };
  const registrationPresence = Effect.sync(() => ({
    tools: registrations.size > 0 || toolSources.length > 0,
    resources: resourceRegistrations.length > 0 || resourceTemplateRegistrations.length > 0,
    prompts: promptRegistrations.size > 0,
    skills: skillRegistrations.size > 0
  }));
  return {
    tools,
    resources,
    prompts,
    completions,
    skills,
    registrationPresence
  };
});
//# sourceMappingURL=mcpCore.js.map