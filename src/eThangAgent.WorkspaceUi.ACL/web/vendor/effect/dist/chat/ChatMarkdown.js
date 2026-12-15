/**
 * Posting long and streamed Markdown through `Chat`.
 *
 * `post` splits Markdown that outgrows one message into parts at block
 * boundaries. `stream` writes a stream of Markdown deltas as it arrives, by
 * the adapter's native stream when it has one, otherwise by posting and then
 * editing, and on an adapter without `edit` by posting each part once. Both
 * sit above the adapter ops and use one splitter.
 *
 * **Example** (Streaming a reply)
 *
 * ```ts
 * import { Effect, Stream } from "effect"
 * import { ChatMarkdown, ChatThread } from "effect/chat"
 *
 * const reply = (deltas: Stream.Stream<string>) =>
 *   Effect.gen(function*() {
 *     const result = yield* ChatMarkdown.stream(ChatThread.make("slack", "T1/C1"), deltas)
 *     return result.parts.map((part) => part.messageId)
 *   })
 * ```
 *
 * @stability unstable
 * @since 4.1.5
 */
import * as Cause from "../Cause.js";
import * as Clock from "../Clock.js";
import * as Data from "../Data.js";
import * as Duration from "../Duration.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import * as Fiber from "../Fiber.js";
import * as Latch from "../Latch.js";
import * as Option from "../Option.js";
import * as Scope from "../Scope.js";
import * as Stream from "../Stream.js";
import * as Chat from "./Chat.js";
import { Registry } from "./ChatAdapter.js";
import { ChatError, fileRefused, TooLarge } from "./ChatError.js";
/**
 * Error for a call that did not deliver its whole input.
 *
 * **Details**
 *
 * - `posted` is text the platform confirmed, `uncertain` is text sent in a
 *   write that failed `uncertain` and was never confirmed since, and
 *   `remaining` was never sent. The `text` of `posted`, then `uncertain`,
 *   then `remaining` is the input, with nothing in two of them.
 * - `remainingFence` is set when `remaining` starts inside a code fence:
 *   the line that opened it, with its info string. Text sent later starts
 *   with that line and a newline, then `remaining`.
 * - `cause` is a `ChatError` from a write, the upstream's error `E`, or
 *   `Overflow` when the input outgrew `maxParts` and the overflow file.
 *
 * **Gotchas**
 *
 * It is not a `Schema.TaggedError`: it is generic in `E` and carries
 * message text. `message` and `toJSON` leave the text out.
 *
 * @stability unstable
 * @category errors
 * @since 4.1.5
 */
export class ChatMarkdownError extends /*#__PURE__*/Data.TaggedError("ChatMarkdownError") {
  get message() {
    const cause = this.cause._tag === "Chat" ? "Chat(" + this.cause.error.reason._tag + ")" : this.cause._tag;
    return "ChatMarkdown failed after " + this.posted.length + " part(s): " + cause;
  }
  /**
   * The error without its message text.
   */
  toJSON() {
    return {
      _tag: this._tag,
      posted: this.posted.map(part => ({
        messageId: part.messageId,
        kind: part.kind,
        transport: part.transport
      })),
      cause: this.cause._tag === "Chat" ? {
        _tag: "Chat",
        error: this.cause.error.toJSON()
      } : {
        _tag: this.cause._tag
      }
    };
  }
}
const fencePattern = /^ {0,3}(`{3,}|~{3,})(.*)$/;
const fenceAfter = (fence, line) => {
  const match = fencePattern.exec(line);
  if (match === null) return {
    fence,
    closed: false
  };
  const marker = match[1];
  if (fence === undefined) {
    return marker[0] === "`" && match[2].includes("`") ? {
      fence,
      closed: false
    } : {
      fence: {
        marker,
        line: line.trimStart()
      },
      closed: false
    };
  }
  return marker[0] === fence.marker[0] && marker.length >= fence.marker.length && match[2].trim() === "" ? {
    fence: undefined,
    closed: true
  } : {
    fence,
    closed: false
  };
};
/**
 * The lines of `text`, read from a state of `fence`. Only complete lines
 * count, unless `complete` says the text is finished.
 */
const scanLines = (text, fence, complete) => {
  const lines = [];
  let start = 0;
  while (start < text.length) {
    const newline = text.indexOf("\n", start);
    if (newline === -1 && !complete) break;
    const end = newline === -1 ? text.length : newline + 1;
    const line = text.slice(start, newline === -1 ? text.length : newline).replace(/\r$/, "");
    const step = fenceAfter(fence, line);
    fence = step.fence;
    lines.push({
      end,
      fence,
      closed: step.closed,
      boundary: fence === undefined && (step.closed || line.trim() === "")
    });
    start = end;
  }
  return lines;
};
const fenceAt = (lines, initial, index) => {
  let fence = initial;
  for (const line of lines) {
    if (line.end > index) break;
    fence = line.fence;
  }
  return fence;
};
const closing = (fence, markdown) => fence === undefined ? "" : (markdown === "" || markdown.endsWith("\n") ? "" : "\n") + fence.marker;
const reopening = fence => fence === undefined ? "" : fence.line + "\n";
const isBlank = text => text.trim() === "";
/** Markdown for `text` written as a whole message: an open fence is closed. */
const render = (prefix, text, fence) => {
  const markdown = prefix + text;
  return markdown + closing(fenceAt(scanLines(text, fence, true), fence, text.length), markdown);
};
/**
 * Where to cut `text` so that `prefix`, the cut text and a closing fence
 * measure at most `room`: prefer a fitting block boundary, else cut after
 * the last line, else after the last whitespace, else at the last character.
 * Never inside a grapheme cluster, and never at 0.
 */
const fitCut = (measure, text, fence, prefix, room) => {
  const lines = scanLines(text, fence, false);
  const size = cut => {
    const markdown = prefix + text.slice(0, cut);
    return measure(markdown + closing(fenceAt(lines, fence, cut), markdown));
  };
  const fits = cut => size(cut) <= room;
  let low = 0;
  let high = text.length;
  while (low < high) {
    const middle = Math.ceil((low + high) / 2);
    if (fits(middle)) low = middle;else high = middle - 1;
  }
  const most = low;
  // Closing a fence removes the synthetic suffix. Look ahead two real closes
  // beyond the estimate, farthest first, to bound the extra measurements.
  const closes = lines.filter(line => line.closed && line.end > most).slice(0, 2);
  const candidates = closes.map(line => line.end).reverse();
  for (let i = lines.length - 1; i >= 0; i--) {
    if (lines[i].boundary && lines[i].end <= most) candidates.push(lines[i].end);
  }
  for (let i = lines.length - 1; i >= 0; i--) {
    if (lines[i].end <= most) candidates.push(lines[i].end);
  }
  for (let i = most - 1; i > 0; i--) {
    if (/\s/.test(text[i])) {
      candidates.push(i + 1);
      break;
    }
  }
  candidates.push(most);
  const clusters = graphemes(text);
  for (const candidate of candidates) {
    const cut = clusterStart(clusters, text, candidate);
    if (cut > 0 && fits(cut)) return cut;
  }
  // Not even one cluster fits: the cut goes after the first one, and the write fails `TooLarge`.
  return clusterStart(clusters, text, most) || clusterEnd(clusters, 0);
};
let segmenter;
/** The grapheme clusters of `text`. `Intl.Segmenter` is created on first use. */
const graphemes = text => (segmenter ??= new Intl.Segmenter(undefined, {
  granularity: "grapheme"
})).segment(text);
/** The grapheme cluster boundary at or before `cut`. */
const clusterStart = (clusters, text, cut) => cut <= 0 || cut >= text.length ? cut : clusters.containing(cut).index;
/** The end of the grapheme cluster that contains `index`. */
const clusterEnd = (clusters, index) => {
  const cluster = clusters.containing(index);
  return cluster.index + cluster.segment.length;
};
/** Where the last grapheme cluster of `text` that is not whitespace starts, or -1 for blank text. */
const lastContentStart = text => {
  const end = text.trimEnd().length;
  return end === 0 ? -1 : graphemes(text).containing(end - 1).index;
};
/** Past this many held characters, a held line is released up to its last whitespace. */
const holdLimit = 300;
/**
 * What an append may send of `pending` before the input is finished: up to
 * the last complete line, unless inside a code fence.
 */
const releasable = (pending, fence) => {
  const lines = scanLines(pending, fence, false);
  const complete = lines.length === 0 ? 0 : lines[lines.length - 1].end;
  if (complete === pending.length) return pending;
  if (fenceAt(lines, fence, complete) === undefined) {
    const tail = pending.slice(complete);
    if (tail.length <= holdLimit) return pending.slice(0, complete);
    const space = tail.search(/\s\S*$/);
    if (space !== -1) return pending.slice(0, complete + space + 1);
  }
  // The next delta may still extend the trailing cluster, even inside a fence.
  // A split surrogate may complete a code point that extends the preceding cluster.
  const text = /[\ud800-\udbff]$/.test(pending) ? pending.slice(0, -1) : pending;
  let last = 0;
  for (const cluster of graphemes(text)) last = cluster.index;
  return pending.slice(0, last);
};
const utf8Length = text => {
  let bytes = 0;
  for (let i = 0; i < text.length; i++) {
    const code = text.charCodeAt(i);
    bytes += code < 0x80 ? 1 : code < 0x800 ? 2 : code >= 0xd800 && code <= 0xdfff ? 2 : 3;
  }
  return bytes;
};
// -----------------------------------------------------------------------------
// the reply
// -----------------------------------------------------------------------------
const defaultMaxParts = 5;
/** Consecutive `retry` failures of appends on one stream before the repair. Provisional. */
const appendRetryLimit = 3;
/** A native stream rolls over at the next block boundary past this share of `streamLength`. */
const softShare = 0.85;
/** A native stream rotates once it is this share of `streamAge` old. */
const ageShare = 0.8;
/** How long finishing a failed or interrupted reply may take. */
const finishTimeout = /*#__PURE__*/Duration.seconds(5);
const firstError = exit => Option.getOrUndefined(Exit.findErrorOption(exit));
/** Whether a write was cut off before the platform answered. */
const unanswered = exit => Exit.isFailure(exit) && Cause.hasInterruptsOnly(exit.cause);
/** Whether the adapter guarantees the files were refused and nothing remains posted. */
const isFileRefusal = exit => {
  const reason = firstError(exit)?.reason;
  return reason?.retry === "denied" && reason.detail === fileRefused;
};
const reply = options => Effect.suspend(() => {
  const {
    chat,
    descriptor,
    thread
  } = options;
  const measure = descriptor.measure;
  const limits = descriptor.limits;
  const interval = Duration.toMillis(options.minWriteInterval ?? limits.minWriteInterval);
  let maxParts = Math.max(1, options.maxParts ?? defaultMaxParts);
  const overflow = options.overflow ?? "fail";
  const streamLength = Math.min(limits.streamLength ?? limits.messageLength, limits.messageLength);
  const streamAge = limits.streamAge === undefined ? undefined : Duration.toMillis(limits.streamAge);
  const onPart = options.onPart ?? (() => Effect.void);
  const native = options.native;
  const latch = Latch.makeUnsafe(false);
  /** Opens when the upstream fails, which ends the loop even while a write is in flight. */
  const upstreamFailed = Latch.makeUnsafe(false);
  /** Holds the write fibers, so they outlive the loop and the finalizer can wait for them. */
  const writes = Scope.makeUnsafe();
  let input = options.initial;
  let upstream = options.deltas === undefined ? Exit.void : undefined;
  let state = {
    _tag: "Running"
  };
  let finishing = false;
  let nativeAllowed = native !== undefined && options.recipient !== undefined;
  /** Without `edit`, a streamed part is posted once, when it is final. */
  const buffered = options.deltas !== undefined && !descriptor.capabilities.has("edit");
  let renderedNatively = false;
  let lastWrite = Number.NEGATIVE_INFINITY;
  let retryAt;
  let overflowStart;
  let overflowBytes = 0;
  let overflowUncertain = false;
  let overflowFilesRefused = false;
  let note;
  const parts = [];
  const isRunning = () => state._tag === "Running";
  const fail = cause => {
    if (isRunning()) state = {
      _tag: "Failed",
      cause
    };
  };
  const failChat = error => fail({
    _tag: "Chat",
    error
  });
  const done = stopped => {
    if (isRunning()) state = {
      _tag: "Done",
      stopped
    };
  };
  const newPart = (start, fence) => ({
    start,
    fence,
    prefix: reopening(fence),
    transport: options.deltas === undefined ? "post" : nativeAllowed ? "native" : buffered ? "post" : "edit",
    native: nativeAllowed,
    posted: undefined,
    confirmed: start,
    uncertain: start,
    sent: start,
    attempted: -1,
    markdown: "",
    startedAt: 0,
    retries: 0,
    closing: undefined,
    stoppedAt: undefined
  });
  let current = newPart(0, undefined);
  const partOf = (posted, markdown, text, kind, transport) => ({
    messageId: posted.id,
    timestamp: posted.timestamp,
    markdown,
    text,
    kind,
    transport
  });
  const toPart = (part, posted, markdown, end) => partOf(posted, markdown, input.slice(part.start, end), "text", part.transport);
  /** Only the reply's first message replies to `replyTo`. */
  const firstReplyTo = () => parts.length === 0 && options.replyTo !== undefined ? {
    replyTo: options.replyTo
  } : {};
  /** The open fence at `index` of the input, read from the current part's complete lines. */
  const fenceAtInput = (part, index) => {
    const text = input.slice(part.start, index);
    return fenceAt(scanLines(text, part.fence, false), part.fence, text.length);
  };
  const now = Clock.currentTimeMillis;
  /** Waits for the floor since the previous write returned. */
  const pace = Effect.flatMap(now, time => {
    const wait = lastWrite + interval - time;
    return wait > 0 ? Effect.sleep(Duration.millis(wait)) : Effect.void;
  });
  const wrote = Effect.flatMap(now, time => Effect.sync(() => void (lastWrite = time)));
  /**
   * Sends an edit or a stop after the floor. Both are safe to send again, so
   * they stay interruptible. `commit` records the answer, or that there was
   * none, before an interrupt can land.
   */
  const write = (effect, commit) => Effect.andThen(pace, Effect.uninterruptibleMask(restore => Effect.exit(restore(effect)).pipe(Effect.ensuring(wrote), Effect.flatMap(exit => Effect.sync(() => commit(exit))))));
  /** The post, start or append in flight. */
  let inflight;
  /**
   * Sends a post, a start or an append after the floor. Sending one again
   * could repeat text, so neither an interrupt of the reply nor a failure of
   * the upstream cuts it off: it runs in a fiber of its own, outside the
   * loop, which commits the answer, and the finalizer waits for it. Only the
   * finish timeout cuts it off, and `commit` then records that there was no
   * answer.
   */
  const send = (effect, commit) => Effect.andThen(pace, Effect.uninterruptibleMask(restore => Effect.forkIn(Effect.uninterruptibleMask(restoreRequest => Effect.exit(restoreRequest(effect)).pipe(Effect.ensuring(wrote), Effect.tap(exit => Effect.flatMap(now, time => commit(exit, time))), Effect.ensuring(Effect.sync(() => void (inflight = undefined))))), writes).pipe(Effect.flatMap(fiber => {
    inflight = fiber;
    return restore(Fiber.join(fiber));
  }))));
  /**
   * Creates a message, records it and runs `onPart` for it, in one commit,
   * so an interrupt can neither lose an id nor make the finalizer create the
   * message again.
   */
  const create = (effect, part, commit) => send(effect, (exit, time) => {
    commit(exit, time);
    return Exit.isSuccess(exit) ? onPart(part(exit.value)) : Effect.void;
  });
  const finishPart = end => {
    const part = current;
    parts.push(toPart(part, part.posted, part.markdown, end));
    current = newPart(end, fenceAtInput(part, end));
    if (parts.length >= maxParts) {
      overflowStart = end;
      overflowBytes = utf8Length(input.slice(end));
    }
  };
  /** Ends the reply. Blank text left over is given to the last part, since it can't be posted alone. */
  const finishReply = from => {
    const rest = input.slice(from);
    const last = parts.length - 1;
    if (rest !== "" && last >= 0) parts[last] = {
      ...parts[last],
      text: parts[last].text + rest
    };
    done(false);
  };
  const hasFiles = (options.files?.length ?? 0) > 0;
  const actions = options.actions ?? [];
  const hasActions = actions.length > 0;
  /** What the reply's last part costs, measured with the actions it carries. */
  const measureLast = hasActions ? markdown => measure(markdown, actions) : measure;
  /** The last part takes the files and the actions. */
  const hasExtras = hasFiles || hasActions;
  /**
   * Set when not even the text's last grapheme cluster fits beside the
   * actions: the text is posted without them, and the files and the
   * actions follow in a message of their own.
   */
  let extrasAlone = false;
  /** Whether the note posted on its own takes the actions. */
  let noteActions = false;
  /** Set when the actions fit beside neither the text nor the note: they follow in a message of their own. */
  let actionsAfter = false;
  // --- post-then-edit --------------------------------------------------------
  /**
   * Writes the current part as `input[start, end)`. `last` marks the part's
   * final write, and `withFiles` the reply's last part, which takes the files.
   */
  const writeEdit = (end, last, withFiles) => Effect.suspend(() => {
    const part = current;
    const markdown = render(part.prefix, input.slice(part.start, end), part.fence);
    part.attempted = input.length;
    if (part.posted === undefined) return postPart(part, end, markdown, withFiles && hasExtras);
    if (part.confirmed === end && part.markdown === markdown) return Effect.void;
    const edit = chat.edit(thread, part.posted.id, {
      markdown
    });
    return write(last ? edit : Chat.withoutRetries(edit), exit => {
      if (Exit.isSuccess(exit)) {
        part.confirmed = part.uncertain = end;
        part.markdown = markdown;
        return;
      }
      // Cut off, so it may have landed. The finalizer edits again.
      if (unanswered(exit)) part.uncertain = Math.max(part.uncertain, end);
      const error = firstError(exit);
      if (error === undefined) return;
      if (error.retry === "uncertain") part.uncertain = Math.max(part.uncertain, end);
      if (last || error.retry === "denied") failChat(error);
    });
  });
  const postPart = (part, end, markdown, withFiles) => {
    const files = withFiles && hasFiles ? options.files : undefined;
    const unattachedNote = files === undefined ? undefined : options.unattachedNote;
    const withActions = withFiles && hasActions;
    const settle = (exit, markdown) => {
      if (Exit.isSuccess(exit)) {
        part.posted = exit.value;
        part.markdown = markdown;
        part.confirmed = part.uncertain = end;
        return;
      }
      if (unanswered(exit)) part.uncertain = end;
      const error = firstError(exit);
      if (error === undefined) return;
      if (error.retry === "uncertain") part.uncertain = end;
      failChat(error);
    };
    const attempt = (markdown, files, fallback, withActions) => create(chat.post(thread, {
      markdown,
      ...firstReplyTo(),
      ...(files === undefined ? {} : {
        files
      }),
      ...(withActions ? {
        actions
      } : {})
    }), posted => toPart(part, posted, markdown, end), exit => {
      // Left unsettled: the post goes out again without the files.
      if (fallback && isFileRefusal(exit)) return;
      settle(exit, markdown);
    });
    const withoutFiles = () => {
      // Replace refused files with the unattached note.
      const text = unattachedNote(files);
      if (measureLast(markdown + text) <= limits.messageLength) {
        return Effect.asVoid(attempt(markdown + text, undefined, false, withActions));
      }
      // The note is the last message now, so it takes the actions, or they follow it on their own.
      noteActions = withActions && measure(text, actions) <= limits.messageLength;
      actionsAfter = withActions && !noteActions;
      // With no text to post, this part is the note.
      if (isBlank(markdown)) return Effect.asVoid(attempt(text, undefined, false, noteActions));
      note = text;
      return Effect.asVoid(attempt(markdown, undefined, false, false));
    };
    if (overflowFilesRefused && files !== undefined) return withoutFiles();
    return Effect.flatMap(attempt(markdown, files, unattachedNote !== undefined, withActions), exit => unattachedNote !== undefined && isFileRefusal(exit) ? withoutFiles() : Effect.void);
  };
  /** Posts a message after the text that is not part of it: the unattached note, or the actions alone. */
  const postAfter = (text, withActions) => {
    const part = posted => partOf(posted, text, "", "text", "post");
    const post = chat.post(thread, {
      markdown: text,
      ...(withActions ? {
        actions
      } : {})
    });
    return Effect.flatMap(create(post, part, exit => {
      if (Exit.isSuccess(exit)) return void parts.push(part(exit.value));
      const error = firstError(exit);
      if (error !== undefined) failChat(error);
    }), () => isRunning() ? finishAfter : Effect.void);
  };
  /**
   * Ends the reply once the text is posted: the unattached note that did
   * not fit the last part follows, then the actions when they fit beside
   * neither. The actions' message counts against `maxParts`, and with no
   * part left the reply fails `Overflow`.
   */
  const finishAfter = Effect.suspend(() => {
    if (note !== undefined) {
      const text = note;
      note = undefined;
      return postAfter(text, noteActions);
    }
    if (actionsAfter) {
      actionsAfter = false;
      if (parts.length >= maxParts) {
        fail({
          _tag: "Overflow"
        });
        return Effect.void;
      }
      return postAfter("", true);
    }
    done(false);
    return Effect.void;
  });
  /**
   * Posts the files and the actions in a message of their own, after the
   * text. It counts against `maxParts`, and there is no text left to put in
   * an overflow file, so with no part left the reply fails `Overflow`.
   */
  const postExtras = Effect.suspend(() => {
    extrasAlone = false;
    if (parts.length >= maxParts) {
      fail({
        _tag: "Overflow"
      });
      return Effect.void;
    }
    const part = newPart(input.length, undefined);
    current = part;
    return Effect.flatMap(postPart(part, input.length, "", true), () => {
      if (!isRunning()) return Effect.void;
      finishPart(input.length);
      return finishAfter;
    });
  });
  const stepEdit = final => Effect.suspend(() => {
    const part = current;
    if (part.stoppedAt !== undefined) {
      // A user clicked stop during a repair: settle what was sent, then end the reply.
      return Effect.map(writeEdit(part.stoppedAt, false, false), () => {
        if (!isRunning()) return;
        finishPart(part.confirmed);
        done(true);
      });
    }
    const body = input.slice(part.start);
    if (part.posted === undefined && isBlank(body) && !(final && hasExtras && parts.length === 0)) {
      if (final) finishReply(part.start);
      return Effect.void;
    }
    const end = last => {
      if (!last || !isRunning()) return Effect.void;
      return extrasAlone ? postExtras : finishAfter;
    };
    const cutAt = cut => {
      // Only blank text follows the cut: this is the last part, so it takes the files, the actions and that text.
      const last = final && isBlank(input.slice(cut));
      return Effect.flatMap(writeEdit(cut, true, last && !extrasAlone), () => {
        if (!isRunning()) return Effect.void;
        finishPart(last ? input.length : cut);
        return end(last);
      });
    };
    /** A cut that would end the reply has to leave room for the actions. */
    const lastFits = cut => !final || !hasActions || extrasAlone || !isBlank(input.slice(cut)) || measureLast(render(part.prefix, input.slice(part.start, cut), part.fence)) <= limits.messageLength;
    const cut = measure(render(part.prefix, body, part.fence)) > limits.messageLength ? part.start + fitCut(measure, body, part.fence, part.prefix, limits.messageLength) : input.length;
    if (!lastFits(cut)) {
      // Reserve the last grapheme for a part with actions. If they cannot
      // fit together, send the actions in their own message.
      const keep = lastContentStart(body);
      const tailStart = part.start + keep;
      const tailFence = fenceAtInput(part, tailStart);
      const tail = render(reopening(tailFence), input.slice(tailStart), tailFence);
      if (keep > 0 && measureLast(tail) <= limits.messageLength) {
        return cutAt(part.start + fitCut(measure, body.slice(0, keep), part.fence, part.prefix, limits.messageLength));
      }
      extrasAlone = true;
    }
    if (cut < input.length) return cutAt(cut);
    if (buffered && !final) {
      // Nothing to post until the part is final: it rolls over or the reply ends.
      part.attempted = input.length;
      return Effect.void;
    }
    return Effect.flatMap(writeEdit(input.length, final, final && !extrasAlone), () => {
      if (final && isRunning()) finishPart(input.length);
      return end(final);
    });
  });
  // --- native ----------------------------------------------------------------
  /** Sends the stop the current part is closing with. A stop carries no text, so its failures are ignored. */
  const sendStop = (part, closing) => write(native.stop(thread, part.posted.id, {
    end: closing.end
  }), exit => {
    // Cut off, so the stream may still be open. The finalizer sends the stop again.
    if (unanswered(exit)) return;
    part.closing = undefined;
    part.native = false;
    closing.onStop(Exit.isSuccess(exit) && exit.value.stopped);
  });
  /** Ends a native part at `end` once its stop is answered. The reply ends when `last`, or when a user had clicked stop. */
  const rollNative = (part, end, last) => {
    part.closing = {
      end: last ? "done" : "rotating",
      onStop: stopped => {
        finishPart(end);
        if (stopped) done(true);else if (last) finishReply(end);
      }
    };
  };
  /**
   * Stops the stream and carries on by post-then-edit: the next edit writes
   * the part's whole known text, the chunk that failed included.
   */
  const repair = part => {
    part.closing = {
      end: "rotating",
      onStop: stopped => {
        part.attempted = -1;
        if (stopped) part.stoppedAt = Math.max(part.uncertain, part.sent);
      }
    };
  };
  const startNative = final => Effect.suspend(() => {
    const part = current;
    const pending = input.slice(part.start);
    const text = final ? pending : releasable(pending, part.fence);
    if (isBlank(text)) {
      if (final) finishReply(part.start);
      return Effect.void;
    }
    part.attempted = input.length;
    // Measured with the closing fence, so a start leaves room to close it.
    const whole = render(part.prefix, text, part.fence);
    const cut = measure(whole) > streamLength ? fitCut(measure, text, part.fence, part.prefix, streamLength) : text.length;
    const end = part.start + cut;
    const roll = cut < text.length;
    const markdown = roll || final ? render(part.prefix, text.slice(0, cut), part.fence) : part.prefix + text;
    return Effect.asVoid(create(native.start(thread, {
      markdown,
      ...firstReplyTo(),
      ...(parts.length === 0 ? {} : {
        continues: parts[parts.length - 1].messageId
      }),
      recipient: options.recipient
    }), posted => toPart(part, posted, markdown, end), (exit, time) => {
      if (Exit.isSuccess(exit)) {
        renderedNatively = true;
        part.posted = exit.value;
        part.markdown = markdown;
        part.confirmed = part.uncertain = part.sent = end;
        part.startedAt = time;
        if (roll || final) rollNative(part, end, !roll);
        return;
      }
      if (unanswered(exit)) part.uncertain = end;
      const error = firstError(exit);
      if (error === undefined) return;
      if (error.reason._tag === "Unsupported" && !renderedNatively) {
        nativeAllowed = false;
        current = newPart(part.start, part.fence);
        return;
      }
      if (error.retry === "uncertain") part.uncertain = end;
      failChat(error);
    }));
  });
  /**
   * What the next append sends, and whether the part ends after it. Every
   * append leaves room to close the code fence it ends in, so a part that
   * rolls over on length always ends with its fence closed. `rotate` sends
   * just that closing fence, for a stream about to rotate on age.
   */
  const nextAppend = (part, final, rotate) => {
    const pending = input.slice(part.sent);
    const fence = fenceAtInput(part, part.sent);
    const lines = scanLines(pending, fence, false);
    const size = text => measure(part.markdown + text);
    const closeAt = piece => closing(fenceAt(lines, fence, piece.length), part.markdown + piece);
    const closeOnly = {
      piece: "",
      extra: closeAt(""),
      roll: true
    };
    if (rotate) return closeOnly;
    const soft = softShare * streamLength;
    const piece = final ? pending : releasable(pending, fence);
    const reserve = final ? closing(fenceAt(scanLines(pending, fence, true), fence, pending.length), part.markdown + pending) : closeAt(piece);
    const extra = final ? reserve : "";
    if (size(piece + reserve) <= soft) return {
      piece,
      extra,
      roll: false
    };
    for (const line of lines) {
      if (!line.boundary || line.end > piece.length) continue;
      const measured = size(pending.slice(0, line.end));
      if (measured > streamLength) break;
      if (measured >= soft) return {
        piece: pending.slice(0, line.end),
        extra: "",
        roll: true
      };
    }
    if (size(piece + reserve) <= streamLength) return {
      piece,
      extra,
      roll: false
    };
    const cut = pending.slice(0, fitCut(measure, pending, fence, part.markdown, streamLength));
    // Not even the smallest cut fits with its closing fence: send just the closing fence.
    return size(cut + closeAt(cut)) <= streamLength ? {
      piece: cut,
      extra: closeAt(cut),
      roll: true
    } : closeOnly;
  };
  /**
   * Appends the next piece. What follows, a rollover, a repair or a retry,
   * is recorded in the commit, so an interrupt can't lose it.
   */
  const appendNative = (final, rotate) => Effect.suspend(() => {
    const part = current;
    const {
      extra,
      piece,
      roll
    } = nextAppend(part, final, rotate);
    if (piece === "" && extra === "") {
      if (roll || final) rollNative(part, part.sent, !roll);
      return Effect.void;
    }
    part.attempted = input.length;
    const markdown = piece + extra;
    const commit = (exit, time) => {
      if (Exit.isSuccess(exit)) {
        const {
          held,
          state
        } = exit.value;
        if (state === "stopped") {
          part.native = false;
          finishPart(part.sent);
          done(true);
        } else if (state === "closed") {
          part.native = false;
          part.attempted = -1;
        } else {
          const added = Math.max(0, markdown.length - held);
          part.retries = 0;
          part.sent += Math.min(piece.length, added);
          part.confirmed = part.uncertain = part.sent;
          part.markdown += markdown.slice(0, added);
          if (roll || final && part.sent === input.length) rollNative(part, part.sent, !roll);
        }
        return;
      }
      // Cut off by the finish timeout, so it may have landed.
      if (unanswered(exit)) {
        part.uncertain = part.sent + piece.length;
        return;
      }
      const error = firstError(exit);
      if (error === undefined) return;
      if (error.reason._tag === "TooLarge") {
        // Retry the chunk in the next part.
        rollNative(part, part.sent, false);
      } else if (error.retry === "retry") {
        part.retries++;
        if (part.retries >= appendRetryLimit) repair(part);else retryAt = time + (error.retryAfter === undefined ? interval : Duration.toMillis(error.retryAfter));
      } else if (error.retry === "uncertain") {
        part.uncertain = part.sent + piece.length;
        repair(part);
      } else {
        failChat(error);
        part.closing = {
          end: "done",
          onStop: () => {}
        };
      }
    };
    return Effect.asVoid(send(native.append(thread, part.posted.id, markdown, {
      flush: final || roll
    }), (exit, time) => Effect.sync(() => commit(exit, time))));
  });
  const stepNative = final => Effect.suspend(() => {
    const part = current;
    if (part.posted === undefined) return startNative(final);
    if (final || streamAge === undefined) return appendNative(final, false);
    return Effect.flatMap(now, time => appendNative(final, time - part.startedAt >= ageShare * streamAge));
  });
  // --- overflow --------------------------------------------------------------
  const stepOverflow = final => Effect.suspend(() => {
    const start = overflowStart;
    const rest = input.slice(start);
    if (isBlank(rest)) {
      if (final) finishReply(start);
      return Effect.void;
    }
    if (overflow === "fail" || overflowBytes > limits.uploadBytes) {
      fail({
        _tag: "Overflow"
      });
      return Effect.void;
    }
    // The upload is skipped when the reply failed or was interrupted.
    if (!final || finishing) {
      if (finishing) done(false);
      return Effect.void;
    }
    const file = {
      name: overflow.file.name,
      contentType: "text/markdown",
      content: new TextEncoder().encode(rest)
    };
    const part = markdown => posted => partOf(posted, markdown, rest, "overflowFile", "post");
    // Attach consumer files to the final message.
    const attempt = (markdown, files, fallback) => create(chat.post(thread, {
      markdown,
      files: [file, ...files],
      ...(hasActions ? {
        actions
      } : {})
    }), part(markdown), exit => {
      if (Exit.isSuccess(exit)) {
        parts.push(part(markdown)(exit.value));
        overflowStart = input.length;
        return done(false);
      }
      if (fallback && isFileRefusal(exit)) return;
      if (unanswered(exit)) overflowUncertain = true;
      const error = firstError(exit);
      if (error === undefined) return;
      overflowUncertain = error.retry === "uncertain";
      failChat(error);
    });
    const files = options.files ?? [];
    const unattachedNote = files.length === 0 ? undefined : options.unattachedNote;
    return Effect.asVoid(Effect.map(attempt("", files, unattachedNote !== undefined), exit => {
      if (unattachedNote === undefined || !isFileRefusal(exit)) return;
      // The overflow file was refused too. Drain the remaining text through
      // the normal splitter, without files or another maxParts overflow.
      overflowFilesRefused = true;
      overflowStart = undefined;
      maxParts = Infinity;
      nativeAllowed = false;
      current.native = false;
    }));
  });
  // --- the loop --------------------------------------------------------------
  /** Whether there is a write to make. A stop is sent even after the reply failed. */
  const active = () => isRunning() || current.closing !== undefined;
  const hasWork = () => {
    if (!isRunning() || upstream !== undefined || current.closing !== undefined) return true;
    if (overflowStart !== undefined) {
      return !isBlank(input.slice(overflowStart)) && (overflow === "fail" || overflowBytes > limits.uploadBytes);
    }
    const part = current;
    if (input.length <= part.attempted) return false;
    if (!part.native) return !isBlank(input.slice(part.start));
    return part.posted === undefined ? !isBlank(releasable(input.slice(part.start), part.fence)) : releasable(input.slice(part.sent), fenceAtInput(part, part.sent)) !== "";
  };
  /** Waits until there is something to write, or a retry is due. */
  const awaitWork = Effect.suspend(() => {
    if (retryAt !== undefined) {
      const at = retryAt;
      retryAt = undefined;
      return Effect.flatMap(now, time => time < at ? Effect.sleep(Duration.millis(at - time)) : Effect.void);
    }
    if (hasWork()) return Effect.void;
    latch.closeUnsafe();
    return Effect.andThen(latch.await, awaitWork);
  });
  const step = final => {
    const closing = current.closing;
    if (closing !== undefined) return sendStop(current, closing);
    if (overflowStart !== undefined) return stepOverflow(final);
    return current.native ? stepNative(final) : stepEdit(final);
  };
  const loop = Effect.suspend(() => active() ? Effect.flatMap(awaitWork, () => {
    if (!active()) return Effect.void;
    if (current.closing === undefined && upstream !== undefined && Exit.isFailure(upstream)) return Effect.void;
    // The write takes whatever arrived while it waited for the floor.
    return Effect.andThen(pace, Effect.suspend(() => step(upstream !== undefined))).pipe(Effect.andThen(loop));
  }) : Effect.void);
  /** Writes what was received as the end of the reply, closing an open fence, within a short timeout. */
  const finish = Effect.suspend(() => {
    finishing = true;
    const drain = Effect.suspend(() => active() ? Effect.andThen(step(true), drain) : Effect.void);
    // A write in flight commits first. Interruptible, so the timeout can cut it short in the interrupt finalizer.
    const awaitInflight = Effect.suspend(() => inflight === undefined ? Effect.void : Fiber.await(inflight));
    return Effect.timeoutOption(Effect.interruptible(Effect.andThen(awaitInflight, drain)), finishTimeout).pipe(Effect.andThen(Effect.suspend(() => inflight === undefined ? Effect.void : Fiber.interrupt(inflight))), Effect.asVoid);
  });
  const toError = cause => {
    const posted = parts.slice();
    let uncertain = "";
    let from;
    if (overflowStart !== undefined) {
      from = overflowStart;
      if (overflowUncertain) {
        uncertain = input.slice(from);
        from = input.length;
      }
    } else {
      const part = current;
      if (part.posted !== undefined) posted.push(toPart(part, part.posted, part.markdown, part.confirmed));
      from = Math.max(part.confirmed, part.uncertain);
      uncertain = input.slice(part.confirmed, from);
    }
    // Read from the start of the input, so it holds whichever part the cut fell in.
    const fence = from === input.length ? undefined : fenceAt(scanLines(input.slice(0, from), undefined, false), undefined, from);
    return new ChatMarkdownError({
      posted,
      remaining: input.slice(from),
      ...(fence === undefined ? {} : {
        remainingFence: fence.line
      }),
      ...(uncertain === "" ? {} : {
        uncertain
      }),
      cause
    });
  };
  const consume = options.deltas === undefined ? Effect.void : Effect.flatMap(Effect.exit(Stream.runForEach(options.deltas, chunk => Effect.sync(() => {
    input += chunk;
    if (overflowStart !== undefined) overflowBytes += utf8Length(chunk);
    latch.openUnsafe();
  }))), exit => Effect.sync(() => {
    upstream = exit;
    latch.openUnsafe();
    if (Exit.isFailure(exit)) upstreamFailed.openUnsafe();
  }));
  return Effect.gen(function* () {
    const fiber = yield* Effect.forkChild(consume);
    // A failed upstream ends the loop at once, so the finish timeout starts even while a write is in flight.
    yield* Effect.onInterrupt(Effect.raceFirst(loop, upstreamFailed.await), () => Effect.andThen(Fiber.interrupt(fiber), finish));
    yield* Fiber.interrupt(fiber);
    if (upstream !== undefined && Exit.isFailure(upstream) && (isRunning() || state._tag === "Done")) {
      const cause = upstream.cause;
      state = {
        _tag: "Running"
      };
      yield* finish;
      const error = Cause.findErrorOption(cause);
      if (Option.isNone(error)) return yield* Effect.failCause(cause);
      state = {
        _tag: "Failed",
        cause: {
          _tag: "Upstream",
          error: error.value
        }
      };
    } else if (current.closing !== undefined || inflight !== undefined) {
      // The reply failed already, and the race cut off its stop or write. The finish sends only that stop,
      // within the timeout, since a failed reply writes no more text, and keeps the error it failed with.
      yield* finish;
    }
    yield* Effect.annotateCurrentSpan("chat.markdown.transport", renderedNatively ? "native" : current.transport);
    if (state._tag === "Failed") return yield* Effect.fail(toError(state.cause));
    return {
      parts,
      stopped: state._tag === "Done" && state.stopped
    };
  }).pipe(Effect.ensuring(Scope.close(writes, Exit.void)));
});
// -----------------------------------------------------------------------------
// the calls
// -----------------------------------------------------------------------------
/**
 * Posts Markdown of any length, split into as many messages as it needs.
 *
 * **Details**
 *
 * - A part ends at a block boundary: after a blank line or a closed code
 *   fence. A block too long for one message is cut at a line, closing the code
 *   fence it is in and reopening it in the next part. Length is measured with
 *   the adapter's `measure`.
 * - Each part is posted once and never edited. Parts are paced by
 *   `minWriteInterval`.
 * - `files` go with the last part, or with the overflow file when there is
 *   one. Blank text after the last cut stays with the last part.
 * - With `unattachedNote`, a post with files that fails `denied` with
 *   detail `file_refused` is tried once more without them, ending in the note,
 *   or followed by the note when it does not fit. Any failure of that post
 *   fails the call. Without `unattachedNote` the first failure fails the
 *   call. If the overflow file is refused too, the remaining text is split
 *   into messages beyond `maxParts`, without files and ending in the note.
 *   An `uncertain` failure records the part in `uncertain` and posts no note.
 * - `actions` go with the last part too, which is cut so that
 *   `measure(part, actions) <= limits.messageLength`. The parts before it
 *   are filled without room for them. When not even the text's last grapheme
 *   cluster fits beside the actions, the files and the actions go in a
 *   message of their own after the text. Either can add a part, which counts
 *   against `maxParts`. When `measure("", actions)` is already over, the
 *   call fails `TooLarge` before anything is posted.
 * - An unattached note posted on its own takes the actions. When they don't
 *   fit beside it, they follow it in a message of their own, which counts
 *   against `maxParts`.
 * - A `TooLarge` without detail `file_refused` fails the call, even with
 *   `subject: "files"` or text that measured as fitting. Fallback requires
 *   `denied` plus `file_refused`; `subject` never controls it.
 * - An empty input posts nothing and succeeds with no parts, unless there are
 *   files or actions, which then go out in a message of their own.
 *
 * **Gotchas**
 *
 * A failure in the middle leaves the parts already posted in place. The error
 * says what was posted and what was not.
 *
 * @stability unstable
 * @category constructors
 * @since 4.1.5
 */
export const post = (thread, markdown, options) => Effect.gen(function* () {
  const chat = yield* Chat.Chat;
  const failed = error => new ChatMarkdownError({
    posted: [],
    remaining: markdown,
    cause: {
      _tag: "Chat",
      error
    }
  });
  const descriptor = yield* Effect.mapError(chat.descriptor(thread.platform), failed);
  const actions = options?.actions ?? [];
  if (actions.length > 0 && descriptor.measure("", actions) > descriptor.limits.messageLength) {
    return yield* Effect.fail(failed(new ChatError({
      platform: thread.platform,
      op: "post",
      reason: new TooLarge({
        detail: "actions_too_long"
      })
    })));
  }
  return yield* reply({
    ...options,
    thread,
    initial: markdown,
    descriptor,
    chat
  });
}).pipe(Effect.withSpan("ChatMarkdown.post", {
  attributes: {
    "chat.platform": thread.platform
  }
}));
/**
 * Writes a stream of Markdown deltas as one reply, as the text arrives.
 *
 * **Details**
 *
 * - With a `recipient` and an adapter that has a native stream, the reply is
 *   written by native appends. Otherwise, or when the first native start fails
 *   with `Unsupported`, it posts and then edits. The result and the span say
 *   which ran.
 * - On an adapter without `edit` the reply is buffered instead: each part is
 *   posted once, when it rolls over or the reply ends, with transport
 *   `post`. Nothing shows until then. An upstream failure or an interrupt
 *   posts what was received, as above.
 * - Text that outgrows a message rolls over into a new one at a block
 *   boundary, and each new message counts against `maxParts`. A native stream
 *   rolls over at the next block boundary past 85% of `limits.streamLength`,
 *   and rotates once it is 80% of `limits.streamAge` old. Every append leaves
 *   room to close the code fence it ends in, and a rollover or rotation closes
 *   it.
 * - Writes are paced by `minWriteInterval`, on `Clock`. The next write is
 *   scheduled only after the previous one returns, and takes all the text that
 *   arrived meanwhile.
 * - An append holds back the unfinished last line, unless inside a code fence.
 *   An edit closes an open code fence.
 * - An intermediate edit that fails `retry` or `uncertain` is dropped, since
 *   the next edit carries the whole text. A `denied` failure, and any failure
 *   of a post or of a part's last edit, fails the reply.
 * - A native append that fails `retry` is tried again after its
 *   `retryAfter`, or the write interval, whether or not new text arrived.
 *   Three in a row, or one `uncertain` failure, stop the stream, edit the part
 *   to its whole known text, the failed chunk included, and carry on by
 *   post-then-edit. `TooLarge` starts the next part with the chunk.
 * - `Result.stopped` is true when a user clicked stop on the reply. The
 *   upstream is then interrupted.
 * - When the upstream fails or the call is interrupted, what was received is
 *   written out, with an open code fence closed, within a short timeout, and
 *   left posted. The timeout starts at once, even while a write is in
 *   flight. A post, start or append in flight is not cut off by the failure
 *   or the interrupt, since sending it again could repeat text: the finalizer
 *   waits for it, then sends what follows, a stop cut off by the interrupt
 *   included. Only the timeout cuts a write off, and its text is then
 *   reported as `uncertain`.
 *
 * **Gotchas**
 *
 * - There are no files: post them after the result, when it is known whether
 *   the reply stopped.
 * - There are no actions either. Add them after the result with
 *   `chat.edit(thread, last.messageId, { markdown: last.markdown, actions })`,
 *   where `last` is the final entry of `Result.parts`. Without `edit` they
 *   can't be added to the reply: post them in a message of their own with
 *   `chat.post(thread, { markdown, actions })`.
 * - To stop a reply, end `deltas` with `Stream.interruptWhen` or
 *   `Stream.haltWhen`, so a `Result` still comes back. Interrupting the call
 *   leaves only the ids collected through `onPart`.
 * - Native writes go to the adapter through the `Registry`, so a layer that
 *   wraps `Chat` does not see them.
 * - A native part that is rolled over on `TooLarge` can end inside an open
 *   code fence, since it can no longer be appended to. The next part reopens
 *   the fence.
 *
 * @stability unstable
 * @category constructors
 * @since 4.1.5
 */
export const stream = (thread, deltas, options) => Effect.gen(function* () {
  const chat = yield* Chat.Chat;
  const registry = yield* Registry;
  const adapter = yield* Effect.mapError(registry.get(thread.platform), error => new ChatMarkdownError({
    posted: [],
    remaining: "",
    cause: {
      _tag: "Chat",
      error
    }
  }));
  const native = adapter.descriptor.capabilities.has("nativeStream") ? adapter.nativeStream : undefined;
  return yield* reply({
    ...options,
    thread,
    initial: "",
    deltas,
    descriptor: adapter.descriptor,
    chat,
    native
  });
}).pipe(Effect.withSpan("ChatMarkdown.stream", {
  attributes: {
    "chat.platform": thread.platform
  }
}));
//# sourceMappingURL=ChatMarkdown.js.map