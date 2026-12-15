/**
 * Groups AI tools together with their handlers.
 *
 * A toolkit connects `Tool` schemas to the handler functions an application
 * provides for a language model workflow. It can build a handler context or
 * layer and execute tool calls by name. Execution validates parameters, runs the
 * handler, encodes the result, supports preliminary streamed results, and
 * applies the tool's failure mode.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Cause from "../Cause.js";
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as Effectable from "../Effectable.js";
import * as Exit from "../Exit.js";
import * as Fiber from "../Fiber.js";
import { identity } from "../Function.js";
import * as InternalRecord from "../internal/record.js";
import * as Layer from "../Layer.js";
import * as Predicate from "../Predicate.js";
import * as Queue from "../Queue.js";
import * as Result from "../Result.js";
import * as Schema from "../Schema.js";
import * as Stream from "../Stream.js";
import * as AiError from "./AiError.js";
import * as Tool from "./Tool.js";
const TypeId = "~effect/ai/Toolkit";
/**
 * Cause annotation identifying the phase of a typed `Toolkit.handle` failure.
 *
 * **Details**
 *
 * Typed failures raised by `Toolkit.handle` carry one of these origins:
 *
 * - `"parameters"`: the tool call arguments failed to decode
 * - `"handler"`: the tool handler itself failed
 * - `"result"`: the handler's output failed to validate or encode
 *
 * Unannotated causes default to `"result"`, allowing consumers to treat them
 * as internal failures.
 *
 * Returned failures expose the same origin in `Tool.HandlerResult.failureOrigin`.
 *
 * **Example** (Reading a handler failure's origin)
 *
 * ```ts import.meta.vitest
 * import { Cause, Context, Effect, Schema, Stream } from "effect"
 * import { Tool, Toolkit } from "effect/ai"
 *
 * const toolkit = Toolkit.make(Tool.make("Lookup", {
 *   failure: Schema.String,
 *   failureMode: "error"
 * }))
 *
 * const program = Effect.gen(function*() {
 *   const handlers = yield* toolkit
 *   yield* handlers.handle("Lookup", {}).pipe(Effect.flatMap(Stream.runDrain))
 * }).pipe(
 *   Effect.catchCause((cause) =>
 *     Effect.succeed(Context.get(Cause.annotations(cause), Toolkit.FailureOrigin))
 *   ),
 *   Effect.provide(toolkit.toLayer({ Lookup: () => Effect.fail("Not found") }))
 * )
 *
 * await Effect.runPromise(program) // => "handler"
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const FailureOrigin = /*#__PURE__*/Context.Reference("effect/ai/Toolkit/FailureOrigin", {
  defaultValue: () => "result"
});
/**
 * Limits how many preliminary results `Toolkit.handle` buffers per tool call.
 *
 * **Details**
 *
 * Defaults to `"unbounded"`. Provide it as a positive integer around `handle`,
 * or around a program that calls it, and `HandlerContext.preliminary` suspends
 * once that many results are unconsumed. Any other value is a defect.
 *
 * The bound only applies to the stream returned by `handle`. Consume that
 * stream while the handler runs; waiting for the handler before reading it
 * deadlocks once the buffer fills. `LanguageModel` moves results into its own
 * buffers, so the bound does not limit memory end to end there.
 *
 * **Example** (Bounding preliminary results)
 *
 * ```ts import.meta.vitest
 * import { Effect, Schema, Stream } from "effect"
 * import { Tool, Toolkit } from "effect/ai"
 *
 * const toolkit = Toolkit.make(Tool.make("Progress", { success: Schema.Number }))
 *
 * const program = Effect.gen(function*() {
 *   const handlers = yield* toolkit
 *   const stream = yield* handlers.handle("Progress", {}).pipe(
 *     Effect.provideService(Toolkit.PreliminaryBuffer, 16)
 *   )
 *   const results = yield* Stream.runCollect(stream)
 *   return results.length
 * }).pipe(
 *   Effect.provide(toolkit.toLayer({
 *     Progress: Effect.fnUntraced(function*(_, ctx) {
 *       for (let i = 0; i < 64; i++) yield* ctx.preliminary(i)
 *       return 64
 *     })
 *   }))
 * )
 *
 * await Effect.runPromise(program) // => 65
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.1.0
 */
export const PreliminaryBuffer = /*#__PURE__*/Context.Reference("effect/ai/Toolkit/PreliminaryBuffer", {
  defaultValue: () => "unbounded"
});
/**
 * Controls whether tool call arguments are recorded on the current span.
 *
 * **Details**
 *
 * Defaults to `false`: `Toolkit.handle` records only `gen_ai.tool.name` and,
 * when a call id is given, `gen_ai.tool.call.id`. Provide `true` to also record
 * the arguments as JSON in `gen_ai.tool.call.arguments`. `McpServer` reads the
 * same setting for `tools/call` requests.
 *
 * **Gotchas**
 *
 * Arguments can contain user data. Only enable this where your traces may hold
 * it.
 *
 * **Example** (Recording tool arguments)
 *
 * ```ts import.meta.vitest
 * import { Layer } from "effect"
 * import { Toolkit } from "effect/ai"
 *
 * export const RecordToolArgumentsLive = Layer.succeed(Toolkit.RecordToolArguments, true)
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.1.3
 */
export const RecordToolArguments = /*#__PURE__*/Context.Reference("effect/ai/Toolkit/RecordToolArguments", {
  defaultValue: () => false
});
/**
 * Formats tool arguments for the `gen_ai.tool.call.arguments` span attribute.
 *
 * @internal
 */
export const stringifyToolArguments = params => {
  try {
    return JSON.stringify(params) ?? "null";
  } catch {
    return String(params);
  }
};
const failureCause = (error, origin) => Cause.annotate(Cause.fail(error), Context.make(FailureOrigin, origin));
const failureOrigin = error => Schema.isSchemaError(error) ? "result" : "handler";
const Proto = {
  ... /*#__PURE__*/Effectable.Prototype({
    label: "Toolkit",
    evaluate: /*#__PURE__*/Effect.fnUntraced(function* (parent) {
      const tools = this.tools;
      const services = parent.context;
      const schemasCache = new WeakMap();
      const getSchemas = tool => {
        let schemas = schemasCache.get(tool);
        if (Predicate.isUndefined(schemas)) {
          const handler = services.mapUnsafe.get(tool.id);
          const decodeParameters = Schema.isSchema(tool.parametersSchema) ? Schema.decodeUnknownEffect(Schema.toCodecJson(tool.parametersSchema)) : u => Effect.succeed(u);
          const encodeSuccess = Schema.encodeUnknownEffect(Schema.toCodecJson(tool.successSchema));
          const encodeFailure = Schema.encodeUnknownEffect(Schema.toCodecJson(Tool.failureResultSchema(tool)));
          const encodeResult = (u, isFailure) => isFailure ? encodeFailure(u) : encodeSuccess(u);
          schemas = {
            context: handler.context,
            handler: handler.handler,
            decodeParameters,
            encodeResult
          };
          schemasCache.set(tool, schemas);
        }
        return schemas;
      };
      const handle = Effect.fnUntraced(function* (name, params, toolCallId, options) {
        const tool = Object.hasOwn(tools, name) ? tools[name] : undefined;
        yield* Effect.annotateCurrentSpan("gen_ai.tool.name", name);
        if (toolCallId !== undefined) {
          yield* Effect.annotateCurrentSpan("gen_ai.tool.call.id", toolCallId);
        }
        if (yield* RecordToolArguments) {
          yield* Effect.annotateCurrentSpan("gen_ai.tool.call.arguments", stringifyToolArguments(params));
        }
        if (Predicate.isUndefined(tool)) {
          return yield* AiError.make({
            module: "Toolkit",
            method: `${name}.handle`,
            reason: new AiError.ToolNotFoundError({
              toolName: name,
              availableTools: Object.keys(tools)
            })
          });
        }
        if (Tool.isClientExecuted(tool)) {
          return yield* Effect.die(new Error(`Tool "${name}" is executed by the client and has no handler`));
        }
        const schemas = getSchemas(tool);
        const encodeResult = (result, isFailure) => schemas.encodeResult(result, isFailure).pipe(Effect.mapError(cause => AiError.make({
          module: "Toolkit",
          method: `${name}.handle`,
          reason: new AiError.ToolResultEncodingError({
            toolName: name,
            toolResult: result,
            description: cause.message
          })
        })));
        const decodedParamsResult = yield* Effect.result(schemas.decodeParameters(params, options));
        if (Result.isFailure(decodedParamsResult)) {
          const error = AiError.make({
            module: "Toolkit",
            method: `${name}.handle`,
            reason: new AiError.ToolParameterValidationError({
              toolName: name,
              description: decodedParamsResult.failure.message
            })
          });
          if (tool.failureMode === "error") {
            return yield* Effect.failCause(failureCause(error, "parameters"));
          }
          return Stream.fromEffect(Effect.map(encodeResult(error, true), encodedResult => ({
            result: error,
            isFailure: true,
            failureOrigin: "parameters",
            preliminary: false,
            encodedResult
          })));
        }
        const decodedParams = decodedParamsResult.success;
        const capacity = yield* PreliminaryBuffer;
        if (capacity !== "unbounded" && !(Number.isInteger(capacity) && capacity > 0)) {
          return yield* Effect.die(`Tool "${name}": PreliminaryBuffer must be a positive integer, got ${capacity}`);
        }
        const queue = yield* Queue.make(capacity === "unbounded" ? undefined : {
          capacity
        });
        let modelOutput;
        const context = {
          toolCallId,
          preliminary: result => Effect.asVoid(Queue.offer(queue, {
            result,
            isFailure: false,
            preliminary: true
          })),
          modelOutput: parts => Effect.sync(() => {
            modelOutput = parts;
          })
        };
        const fiber = yield* schemas.handler(decodedParams, context).pipe(Effect.flatMap(result => Queue.offer(queue, {
          result,
          isFailure: false,
          preliminary: false,
          ...(modelOutput !== undefined ? {
            modelOutput
          } : undefined)
        })), Effect.updateContext(input => Context.merge(schemas.context, input)), Effect.matchCauseEffect({
          onFailure: cause => Queue.failCause(queue, cause),
          onSuccess: () => Queue.end(queue)
        }), Effect.forkChild({
          startImmediately: true
        }));
        // Drain the last offer only once stream cleanup can no longer interrupt the producer.
        fiber.addObserver(() => Queue.flushUnsafe(queue));
        const normalizeError = error => {
          const normalizedError = Schema.isSchemaError(error) ? AiError.make({
            module: "Toolkit",
            method: `${name}.handle`,
            reason: new AiError.InvalidToolResultError({
              toolName: name,
              description: `Tool handler returned invalid result: ${error.message}`
            })
          }) : AiError.isAiErrorReason(error) ? AiError.make({
            module: "Toolkit",
            method: `${name}.handle`,
            reason: error
          }) : error;
          return normalizedError;
        };
        return Stream.fromQueue(queue).pipe(tool.failureMode === "error" ? Stream.catchCause(cause => Stream.failCause(Cause.map(Cause.fromReasons(cause.reasons.map(reason => Cause.isFailReason(reason) ? reason.annotate(Context.make(FailureOrigin, failureOrigin(reason.error)), {
          overwrite: true
        }) : reason)), normalizeError))) : Stream.catch(error => Stream.succeed({
          result: normalizeError(error),
          isFailure: true,
          failureOrigin: failureOrigin(error),
          preliminary: false
        })), Stream.mapEffect(Effect.fnUntraced(function* (output) {
          const encodedResult = yield* encodeResult(output.result, output.isFailure);
          if (output.isFailure || output.preliminary) {
            return {
              ...output,
              encodedResult
            };
          }
          const parts = ("modelOutput" in output ? output.modelOutput : undefined) ?? tool.toModelOutput?.(output.result);
          return parts === undefined ? {
            ...output,
            encodedResult
          } : {
            ...output,
            encodedResult,
            modelOutput: parts
          };
        })), Stream.ensuring(Effect.flatMap(Effect.andThen(Fiber.interrupt(fiber), Fiber.await(fiber)), exit => {
          const dies = Exit.isFailure(exit) ? exit.cause.reasons.filter(Cause.isDieReason) : [];
          return dies.length > 0 ? Effect.failCause(Cause.fromReasons(dies)) : Effect.void;
        })));
      });
      return {
        tools,
        handle: handle
      };
    })
  }),
  [TypeId]: TypeId,
  of: identity,
  toHandlers(build) {
    return Effect.gen({
      self: this
    }, function* () {
      const services = yield* Effect.context();
      const handlers = Effect.isEffect(build) ? yield* build : build;
      const context = new Map();
      for (const [name, handler] of Object.entries(handlers)) {
        const tool = Object.hasOwn(this.tools, name) ? this.tools[name] : undefined;
        if (tool !== undefined) {
          context.set(tool.id, {
            name,
            handler,
            context: services
          });
        }
      }
      return Context.makeUnsafe(context);
    });
  },
  toLayer(build) {
    return Layer.effectContext(this.toHandlers(build));
  },
  toJSON() {
    return {
      _id: "effect/ai/Toolkit",
      tools: Array.from(Object.values(this.tools)).map(tool => tool.name)
    };
  }
};
const makeProto = tools => Object.assign(function () {}, Proto, {
  tools
});
const resolveInput = (...tools) => {
  const output = {};
  for (const tool of tools) {
    InternalRecord.assignProperty(output, tool.name, tool);
  }
  return output;
};
/**
 * An empty toolkit with no tools.
 *
 * **When to use**
 *
 * Use when you need an empty starting point for building toolkits or a default
 * toolkit value that can be extended with `merge`.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const empty = /*#__PURE__*/makeProto({});
/**
 * Creates a new toolkit from the specified tools.
 *
 * **Details**
 *
 * This is the primary constructor for creating toolkits. It accepts multiple
 * tools and organizes them into a toolkit that can be provided to AI language
 * models.
 *
 * **Example** (Creating a toolkit)
 *
 * ```ts import.meta.vitest
 * import { Effect, Schema } from "effect"
 * import { Tool, Toolkit } from "effect/ai"
 *
 * const GetCurrentTime = Tool.make("GetCurrentTime", {
 *   description: "Get the current timestamp",
 *   success: Schema.Number
 * })
 *
 * const GetWeather = Tool.make("get_weather", {
 *   description: "Get weather information",
 *   parameters: Schema.Struct({ location: Schema.String }),
 *   success: Schema.Struct({
 *     temperature: Schema.Number,
 *     condition: Schema.String
 *   })
 * })
 *
 * const toolkit = Toolkit.make(GetCurrentTime, GetWeather)
 * const ready = toolkit.pipe(Effect.provide(toolkit.toLayer({
 *   GetCurrentTime: () => Effect.succeed(0),
 *   get_weather: () => Effect.succeed({ temperature: 20, condition: "clear" })
 * })))
 *
 * Object.keys((await Effect.runPromise(ready)).tools) // => ["GetCurrentTime", "get_weather"]
 * ```
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = (...tools) => makeProto(resolveInput(...tools));
/**
 * Merges multiple toolkits into a single toolkit.
 *
 * **Details**
 *
 * Combines all tools from the provided toolkits into one unified toolkit.
 * If there are naming conflicts, tools from later toolkits will override
 * tools from earlier ones.
 *
 * **Example** (Merging toolkits)
 *
 * ```ts import.meta.vitest
 * import { Effect, Schema } from "effect"
 * import { Tool, Toolkit } from "effect/ai"
 *
 * const mathToolkit = Toolkit.make(
 *   Tool.make("add", { success: Schema.Number }),
 *   Tool.make("subtract", { success: Schema.Number })
 * )
 *
 * const utilityToolkit = Toolkit.make(
 *   Tool.make("get_time", { success: Schema.Number }),
 *   Tool.make("get_weather", { success: Schema.String })
 * )
 *
 * const combined = Toolkit.merge(mathToolkit, utilityToolkit)
 * const ready = combined.pipe(Effect.provide(combined.toLayer({
 *   add: () => Effect.succeed(1),
 *   subtract: () => Effect.succeed(0),
 *   get_time: () => Effect.succeed(0),
 *   get_weather: () => Effect.succeed("clear")
 * })))
 *
 * Object.keys((await Effect.runPromise(ready)).tools) // => ["add", "subtract", "get_time", "get_weather"]
 * ```
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const merge = (
/**
 * The toolkits to merge together.
 */
...toolkits) => {
  const tools = {};
  for (const toolkit of toolkits) {
    for (const [name, tool] of Object.entries(toolkit.tools)) {
      InternalRecord.assignProperty(tools, name, tool);
    }
  }
  return makeProto(tools);
};
//# sourceMappingURL=Toolkit.js.map