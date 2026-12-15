import * as Cause from "effect/Cause";
import * as Channel from "effect/Channel";
import * as Effect from "effect/Effect";
import * as Scope from "effect/Scope";
import * as Stream from "effect/Stream";
/** @internal */
export const make = args => ({
  latest: args,
  closed: false,
  readers: new Set(),
  order: new Set()
});
/** @internal */
export const publish = (self, args) => {
  self.latest = args;
  for (const reader of self.readers) {
    if (reader.behind) reader.unread[reader.unread.length - 1] = args;else {
      reader.behind = true;
      reader.unread.push(args);
    }
  }
  // A woken reader runs at once, and can start a reader, wait again or publish. A reader that began to
  // wait during this publish has nothing unread.
  for (const reader of self.order) {
    const resume = reader.resume;
    if (resume === undefined || reader.unread.length === 0) continue;
    self.order.delete(reader);
    reader.resume = undefined;
    // Preserve these args if more arrive before the reader consumes them.
    reader.behind = false;
    resume(Effect.void);
  }
};
const done = /*#__PURE__*/Cause.done();
/**
 * Ends every reader, the newest first: what they haven't read is dropped.
 *
 * @internal
 */
export const close = self => {
  self.closed = true;
  for (const reader of Array.from(self.readers).reverse()) {
    reader.resume?.(Effect.void);
  }
  self.readers.clear();
  self.order.clear();
};
/** @internal */
export const changes = self => Stream.fromChannel(Channel.fromTransform((_, scope) => {
  const reader = {
    unread: [self.latest],
    behind: false,
    resume: undefined
  };
  if (!self.closed) self.readers.add(reader);
  const pull = Effect.flatMap(
  // Check and register without yielding, so an update or close cannot go unnoticed.
  Effect.callback(resume => {
    if (self.closed || reader.unread.length > 0) return resume(Effect.void);
    reader.resume = resume;
    self.order.add(reader);
    return Effect.sync(() => {
      reader.resume = undefined;
      self.order.delete(reader);
    });
  }),
  // The close can come between the wake and this reader's turn.
  () => {
    if (self.closed) return done;
    const unread = reader.unread;
    reader.unread = [];
    reader.behind = false;
    return Effect.succeed(unread);
  });
  return Effect.as(Scope.addFinalizer(scope, Effect.sync(() => {
    self.readers.delete(reader);
    self.order.delete(reader);
  })), pull);
}));
//# sourceMappingURL=mountArgs.js.map