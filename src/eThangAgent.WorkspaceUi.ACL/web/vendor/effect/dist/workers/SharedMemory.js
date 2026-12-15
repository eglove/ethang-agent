/**
 * Typed arrays in shared memory, for passing data to workers without copying.
 *
 * Use {@link make} to allocate shared arrays and {@link schema} for worker RPC
 * payloads. Unlike transferred buffers, shared buffers remain usable by the
 * sender and multiple workers.
 *
 * With RPC, provide `RpcClient.layerProtocolWorker` on the client and
 * `RpcServer.layerProtocolWorkerRunner` on the server, with platform worker layers.
 *
 * **Gotchas**
 *
 * - Shared memory works only between threads of one process, such as
 *   worker threads in Node, Bun and Deno, and web workers. A child process
 *   receives a copy, so the schema rejects it.
 * - In browsers, `SharedArrayBuffer` needs a cross-origin isolated page,
 *   served with `Cross-Origin-Opener-Policy: same-origin` and
 *   `Cross-Origin-Embedder-Policy: require-corp`. Check {@link isAvailable}.
 * - Threads that write to the same memory race. Let each worker write its own
 *   range, or use `Atomics`.
 * - A field declared as `Schema.Uint8Array` is encoded as base64 by worker
 *   codecs, so the worker gets a private copy and its writes are lost. Use
 *   {@link schema} for shared fields.
 *
 * **Example** (Workers that write into one shared array)
 *
 * ```ts
 * import { Effect, Schema } from "effect"
 * import { Rpc, RpcClient, RpcGroup } from "effect/rpc"
 * import { SharedMemory } from "effect/workers"
 *
 * // shared.ts
 * export const Fill = Rpc.make("Fill", {
 *   payload: {
 *     data: SharedMemory.schema(Int32Array),
 *     from: Schema.Number,
 *     to: Schema.Number
 *   }
 * })
 * export const Compute = RpcGroup.make(Fill)
 *
 * // worker.ts
 * export const ComputeLive = Compute.toLayer({
 *   Fill: ({ data, from, to }) =>
 *     Effect.sync(() => {
 *       for (let i = from; i < to; i++) data[i] = i * 2
 *     })
 * })
 *
 * // main.ts
 * export const fillOnWorkers = Effect.gen(function*() {
 *   const data = SharedMemory.make(Int32Array, 1_000_000)
 *   const client = yield* RpcClient.make(Compute)
 *   yield* Effect.forEach(
 *     [[0, 500_000], [500_000, 1_000_000]],
 *     ([from, to]) => client.Fill({ data, from, to }),
 *     { concurrency: "unbounded" }
 *   )
 *   return data
 * })
 * ```
 *
 * @stability unstable
 * @since 4.1.5
 */
import * as Data from "../Data.js";
import { passthroughLink } from "../internal/schema/passthrough.js";
import * as Schema from "../Schema.js";
/**
 * Thrown by {@link make} when shared memory is unavailable.
 *
 * @see {@link isAvailable} Check availability before allocating.
 *
 * @stability unstable
 * @category errors
 * @since 4.1.5
 */
export class SharedMemoryError extends /*#__PURE__*/Data.TaggedError("SharedMemoryError") {}
/**
 * Returns whether shared memory is available in this environment.
 *
 * **Details**
 *
 * True in Node, Bun and Deno. In browsers, true only on a cross-origin
 * isolated page (`crossOriginIsolated`).
 *
 * @stability unstable
 * @category guards
 * @since 4.1.5
 */
export const isAvailable = () => typeof SharedArrayBuffer === "function" && globalThis.crossOriginIsolated !== false;
/**
 * Returns whether the view's memory is a `SharedArrayBuffer`.
 *
 * @stability unstable
 * @category guards
 * @since 4.1.5
 */
export const isShared = view => typeof SharedArrayBuffer === "function" && view.buffer instanceof SharedArrayBuffer;
/**
 * Allocates a zero-filled typed array of `length` elements in shared memory.
 *
 * **Gotchas**
 *
 * Throws {@link SharedMemoryError} when shared memory is unavailable.
 *
 * **Example** (Copying existing values into shared memory)
 *
 * ```ts import.meta.vitest
 * import { SharedMemory } from "effect/workers"
 *
 * const values = Int32Array.of(1, 2, 3)
 * const shared = SharedMemory.make(Int32Array, values.length)
 * shared.set(values)
 * values[0] = 9
 * shared[0] // => 1
 * ```
 *
 * @stability unstable
 * @category constructors
 * @since 4.1.5
 */
export const make = (constructor, length) => {
  if (!isAvailable()) {
    throw new SharedMemoryError({
      message: "SharedArrayBuffer is unavailable. In browsers it needs a cross-origin isolated page, served with " + "`Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy: require-corp`."
    });
  }
  const Ctor = constructor;
  return new Ctor(new SharedArrayBuffer(length * constructor.BYTES_PER_ELEMENT));
};
/**
 * Creates a worker-message schema for a typed array backed by shared memory.
 *
 * **Details**
 *
 * - Decoding and encoding accept only instances of `constructor` backed by
 *   a `SharedArrayBuffer`. Serialized copies fail validation.
 * - `Schema.toCodecJson` passes the array through unchanged for `postMessage`.
 *
 * @stability unstable
 * @category schemas
 * @since 4.1.5
 */
export const schema = constructor => Schema.declare(u => u instanceof constructor && isShared(u), {
  expected: `${constructor.name} in shared memory`,
  toCodecJson: () => passthroughLink
});
//# sourceMappingURL=SharedMemory.js.map