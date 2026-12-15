/**
 * Descriptors of `.proto` files: their messages, enums, extensions and
 * services, resolved from the `FileDescriptorProto`s that protoc, buf, gRPC
 * server reflection and protoc plugins exchange.
 *
 * **Mental model**
 *
 * - A {@link Registry} holds the files of one set of `.proto` files and finds
 *   their types by full name, such as `"acme.v1.User"`.
 * - Descriptors are resolved: every field states its presence, packing,
 *   encoding and UTF-8 validation, as the file's syntax or edition and its
 *   features decide them, and refers to the descriptor of its type.
 * - `ProtobufMessage` encodes and decodes the values of a message descriptor.
 *   Neither module depends on Effect Schema. A Schema can separately transform
 *   these plain values into application types.
 * - Field and oneof names are preserved exactly in JavaScript values.
 *
 * **Gotchas**
 *
 * - Type references must be fully qualified, with a leading dot, as protoc and
 *   buf write them.
 * - proto2, proto3 and editions 2023, 2024 and 2026 are supported. Unknown
 *   editions are rejected rather than interpreted with older defaults.
 * - Descriptors are compiler output. Source-level naming, visibility and
 *   definition-size rules are enforced by protoc, before runtime resolution.
 * - `descriptor.proto` itself is part of this module: `descriptorFile`,
 *   and per message an interface and a `MessageDescriptor` of the same name,
 *   such as `FileDescriptorProto`, generated from protoc's descriptor of it.
 *
 * **Example** (Finding a message)
 *
 * ```ts import.meta.vitest
 * import { Result } from "effect"
 * import { ProtobufDescriptor } from "effect/protobuf"
 *
 * const registry = Result.getOrThrow(ProtobufDescriptor.make([{
 *   name: "user.proto",
 *   package: "acme.v1",
 *   syntax: "proto3",
 *   dependency: [],
 *   message_type: [{
 *     name: "User",
 *     field: [{ name: "display_name", number: 1, label: 1, type: 9 }]
 *   }]
 * }]))
 *
 * const user = registry.getMessage("acme.v1.User")!
 * user.fields.map((field) => field.name) // => ["display_name"]
 * ```
 *
 * @stability experimental
 * @since 4.1.5
 */
import * as Data from "../Data.js";
import * as Result from "../Result.js";
import * as Binary from "./internal/binary.js";
import * as Resolve from "./internal/resolve.js";
import { FileDescriptorSet as FileDescriptorSetMessage } from "./ProtobufDescriptorProto.js";
/**
 * The error for descriptors that do not resolve, such as a missing
 * dependency or type, or an unsupported edition.
 *
 * @stability experimental
 * @category errors
 * @since 4.1.5
 */
export class ProtobufDescriptorError extends /*#__PURE__*/Data.TaggedError("ProtobufDescriptorError") {}
/**
 * Resolves `FileDescriptorProto`s into a {@link Registry}. Files may come in
 * any order, but every dependency must be among them.
 *
 * **Details**
 *
 * Resolving checks references and the field layout used by the message codec,
 * including field-number bounds, duplicate names and numbers, oneof membership,
 * and map key types. Invalid layouts return a {@link ProtobufDescriptorError}.
 * This does not replace protoc's validation of `.proto` source files.
 *
 * **Example** (Resolving a file)
 *
 * ```ts import.meta.vitest
 * import { Result } from "effect"
 * import { ProtobufDescriptor } from "effect/protobuf"
 *
 * const registry = Result.getOrThrow(ProtobufDescriptor.make([{
 *   name: "point.proto",
 *   syntax: "proto3",
 *   dependency: [],
 *   message_type: [{
 *     name: "Point",
 *     field: [
 *       { name: "x", number: 1, label: 1, type: 5 },
 *       { name: "y", number: 2, label: 1, type: 5 }
 *     ]
 *   }]
 * }]))
 *
 * const x = registry.getMessage("Point")!.fields[0]
 * x.kind === "singular" && x.presence // => "implicit"
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 4.1.5
 */
export const make = files => {
  try {
    return Result.succeed(Resolve.resolve(files));
  } catch (e) {
    if (e instanceof Resolve.ResolveError) return Result.fail(new ProtobufDescriptorError({
      message: e.message
    }));
    throw e;
  }
};
/**
 * Decodes a `FileDescriptorSet`, as `protoc --descriptor_set_out` and
 * `buf build` write it, and resolves its files into a {@link Registry}.
 *
 * @stability experimental
 * @category constructors
 * @since 4.1.5
 */
export const fromFileDescriptorSet = bytes => {
  const set = Binary.decode(FileDescriptorSetMessage, bytes, undefined);
  if (Result.isFailure(set)) return Result.fail(new ProtobufDescriptorError({
    message: set.failure.message
  }));
  return make(set.success.file ?? []);
};
// -----------------------------------------------------------------------------
// descriptor.proto
// -----------------------------------------------------------------------------
export * from "./ProtobufDescriptorProto.js";
//# sourceMappingURL=ProtobufDescriptor.js.map