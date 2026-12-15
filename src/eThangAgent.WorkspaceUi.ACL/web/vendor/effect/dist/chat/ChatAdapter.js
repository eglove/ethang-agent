/**
 * What a chat platform adapter implements.
 *
 * An adapter is a set of `Ops` plus a static `Descriptor` of what the
 * platform supports. Adapters register in the `Registry`, which `Chat`
 * routes through by `thread.platform`.
 *
 * **Details**
 *
 * - Every op exists on every platform. Where the platform has no equivalent
 *   the op fails with `Unsupported`, naming the capability.
 * - A post notifies nobody unless asked: mentions in Markdown do not notify by
 *   default.
 * - Length is checked before the call, with `checkMessageLength`, in the
 *   unit the descriptor's `measure` counts.
 * - Adapters retry `retry` failures with `retrySafe` and never retry
 *   `uncertain` ones.
 *
 * @stability unstable
 * @since 4.1.5
 */
import * as Context from "../Context.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import * as Layer from "../Layer.js";
import { ChatError, TooLarge } from "./ChatError.js";
import { RetriesDisabled } from "./internal/retries.js";
/**
 * Service that holds the adapters by platform. `Chat.layer` provides it.
 *
 * **Details**
 *
 * `get` fails with `NoAdapter` for a platform with no adapter registered.
 * Registering a second adapter for a platform replaces the first.
 *
 * @stability unstable
 * @category services
 * @since 4.1.5
 */
export class Registry extends /*#__PURE__*/Context.Service()("effect/chat/ChatAdapter/Registry") {}
/**
 * Creates the layer that registers an adapter in the `Registry`.
 *
 * **When to use**
 *
 * Use when building an adapter package's layer. A platform that is off is a
 * layer left out.
 *
 * @stability unstable
 * @category layers
 * @since 4.1.5
 */
export const layer = adapter => Layer.effectDiscard(Effect.gen(function* () {
  const registry = yield* Registry;
  yield* registry.register(yield* adapter);
}));
/**
 * Fails with `TooLarge` when Markdown does not fit the descriptor's
 * `limits.messageLength`, measured with the descriptor's `measure`.
 *
 * **When to use**
 *
 * Use when implementing `post`, `edit` and `NativeStream.start` in an adapter,
 * so a message that is too long fails without a call to the platform.
 *
 * **Details**
 *
 * Pass the string the adapter is about to send, after escaping. For a
 * `measure` that counts what escaping adds, measuring the escaped string
 * gives the exact cost, so a post is neither refused when the platform would
 * take it nor passed when the platform would refuse it on length. Pass the
 * message's `actions` too, so they are measured with it.
 *
 * @stability unstable
 * @category validation
 * @since 4.1.5
 */
export const checkMessageLength = (descriptor, op, markdown, actions) => descriptor.measure(markdown, actions ?? []) <= descriptor.limits.messageLength ? Effect.void : Effect.fail(new ChatError({
  platform: descriptor.platform,
  op,
  reason: new TooLarge({
    subject: "text",
    detail: "message_too_long"
  })
}));
const maxRetries = 3;
const baseDelay = /*#__PURE__*/Duration.millis(500);
/**
 * Retries an adapter request with the policy adapters share.
 *
 * **Details**
 *
 * - Only failures whose retry value is `retry` are retried, up to three
 *   times. `uncertain` and `denied` failures are returned at once.
 * - The wait is the error's `retryAfter` when it has one, otherwise an
 *   exponential backoff from 500 milliseconds.
 * - Inside `Chat.withoutRetries` the request runs once.
 *
 * @stability unstable
 * @category error handling
 * @since 4.1.5
 */
export const retrySafe = effect => Effect.flatMap(RetriesDisabled, disabled => {
  if (disabled) {
    return effect;
  }
  const loop = attempt => Effect.catchIf(effect, error => error.retry === "retry" && attempt < maxRetries, error => Effect.flatMap(Effect.sleep(error.retryAfter ?? Duration.times(baseDelay, 2 ** attempt)), () => loop(attempt + 1)));
  return loop(0);
});
//# sourceMappingURL=ChatAdapter.js.map