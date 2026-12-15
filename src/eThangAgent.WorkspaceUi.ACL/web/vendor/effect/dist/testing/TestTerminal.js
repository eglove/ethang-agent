import * as Effect from "../Effect.js";
import * as Layer from "../Layer.js";
import * as Option from "../Option.js";
import * as Queue from "../Queue.js";
import * as Terminal from "../Terminal.js";
/**
 * Creates a `TestTerminal` with fixed dimensions and an empty script.
 *
 * **Details**
 *
 * `readLine` returns the text up to the next `enter` or `return`. When input
 * ends first, it returns the partial line, or fails with `Terminal.QuitError`
 * when no text was typed. Escape, Ctrl+C and Ctrl+D fail with `Terminal.QuitError`,
 * even after partial input.
 *
 * @see {@link layer} for providing the terminal as the `Terminal` service
 *
 * @stability unstable
 * @category constructors
 * @since 4.1.8
 */
export const make = options => Effect.sync(() => {
  const columns = options?.columns ?? 80;
  const rows = options?.rows ?? 24;
  let open = options?.open === true;
  let script = [];
  const readers = new Set();
  const output = [];
  // The oldest reader receives input until its input ends or its scope closes.
  const deliver = () => {
    for (const reader of readers) {
      const quit = script.findIndex(isQuitKey);
      Queue.offerAllUnsafe(reader, script.splice(0, quit === -1 ? script.length : quit + 1));
      if (quit === -1 && open) return;
      Queue.endUnsafe(reader);
      readers.delete(reader);
    }
  };
  const enqueue = inputs => Effect.sync(() => {
    script = script.concat(inputs);
    deliver();
  });
  const readInput = Effect.acquireRelease(Effect.tap(Queue.make(), reader => Effect.sync(() => {
    readers.add(reader);
    deliver();
  })), reader => Effect.map(Queue.clear(reader), unread => {
    readers.delete(reader);
    Queue.endUnsafe(reader);
    script = unread.concat(script);
    deliver();
  }));
  const readLine = Effect.scoped(Effect.gen(function* () {
    const reader = yield* readInput;
    let line = "";
    while (true) {
      const input = yield* Effect.option(Queue.take(reader));
      if (Option.isNone(input)) {
        return line.length > 0 ? line : yield* new Terminal.QuitError({});
      }
      if (isQuitKey(input.value)) return yield* new Terminal.QuitError({});
      const {
        key
      } = input.value;
      if (key.name === "enter" || key.name === "return") return line;
      if (Option.isSome(input.value.input)) line += input.value.input.value;
    }
  }));
  const terminal = Terminal.make({
    columns: Effect.succeed(columns),
    rows: Effect.succeed(rows),
    size: Effect.acquireRelease(Effect.tap(Queue.make(), queue => Queue.offer(queue, {
      columns,
      rows
    })), Queue.end),
    readInput,
    readLine,
    display: text => Effect.sync(() => {
      output.push(text);
    })
  });
  return Object.assign(terminal, {
    inputText: text => enqueue(Array.from(text, textInput)),
    inputKey: (name, modifiers) => enqueue([keyInput(name, modifiers)]),
    endInput: Effect.sync(() => {
      open = false;
      deliver();
    }),
    output: Effect.sync(() => output.slice())
  });
});
/**
 * Creates a `Layer` that provides a fresh `TestTerminal` as the `Terminal`
 * service.
 *
 * **Example** (Feeding input to a running prompt)
 *
 * ```ts import.meta.vitest
 * import { Effect, Fiber } from "effect"
 * import { Prompt } from "effect/cli"
 * import { TestTerminal } from "effect/testing"
 *
 * const program = Effect.gen(function*() {
 *   const fiber = yield* Effect.forkChild(Prompt.run(Prompt.String({ message: "Name" })))
 *   yield* Effect.yieldNow
 *   yield* TestTerminal.inputText("Ada\n")
 *   return yield* Fiber.join(fiber)
 * }).pipe(Effect.provide(TestTerminal.layer({ open: true })))
 *
 * await Effect.runPromise(program) // => "Ada"
 * ```
 *
 * @see {@link TestTerminal.Options} for the terminal options
 *
 * @stability unstable
 * @category layers
 * @since 4.1.8
 */
export const layer = options => Layer.effect(Terminal.Terminal, make(options));
const testTerminalWith = f => Effect.flatMap(Terminal.Terminal, terminal => f(terminal));
/**
 * Queues one key event per character of `text` on the provided
 * `TestTerminal`, with `\n` as `enter` and `\r` as `return`.
 *
 * @see {@link inputKey} for named keys and modifiers
 *
 * @stability unstable
 * @category testing
 * @since 4.1.8
 */
export const inputText = text => testTerminalWith(terminal => terminal.inputText(text));
/**
 * Queues one key event on the provided `TestTerminal`.
 *
 * **Details**
 *
 * Only single-character names carry `input`. Escape, Ctrl+C and Ctrl+D end
 * input for the reader that receives them.
 *
 * @see {@link inputText} for typing text
 *
 * @stability unstable
 * @category testing
 * @since 4.1.8
 */
export const inputKey = (name, modifiers) => testTerminalWith(terminal => terminal.inputKey(name, modifiers));
/**
 * Ends input on a `TestTerminal` created with `open: true` once the queued
 * script has been read.
 *
 * @stability unstable
 * @category testing
 * @since 4.1.8
 */
export const endInput = /*#__PURE__*/testTerminalWith(terminal => terminal.endInput);
/**
 * Returns every chunk displayed on the provided `TestTerminal`, in order.
 *
 * @stability unstable
 * @category testing
 * @since 4.1.8
 */
export const output = /*#__PURE__*/testTerminalWith(terminal => terminal.output);
const isQuitKey = ({
  key
}) => key.name === "escape" || key.ctrl && (key.name === "c" || key.name === "d");
const keyInput = (name, modifiers) => ({
  input: Array.from(name).length === 1 ? Option.some(name) : Option.none(),
  key: {
    name,
    ctrl: modifiers?.ctrl === true,
    meta: modifiers?.meta === true,
    shift: modifiers?.shift === true
  }
});
const textInput = char => keyInput(char === "\n" ? "enter" : char === "\r" ? "return" : char);
//# sourceMappingURL=TestTerminal.js.map