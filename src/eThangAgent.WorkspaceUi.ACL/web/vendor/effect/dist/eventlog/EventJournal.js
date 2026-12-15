/**
 * Stores event-log entries and replication state.
 *
 * `EventJournal` records committed entries, exposes them for replay, publishes
 * local changes, and tracks the remote metadata needed to exchange entries with
 * other journals. Higher-level event-log schemas and handlers use this service
 * to rebuild projections, sync offline clients, import remote changes, and
 * coordinate writes per store. This module also defines journal errors, entry
 * and remote identifiers, schemas, and in-memory or IndexedDB-backed journal
 * layers.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Arr from "../Array.js";
import * as Clock from "../Clock.js";
import * as Context from "../Context.js";
import * as SecureRandom from "../crypto/SecureRandom.js";
import * as Data from "../Data.js";
import * as DateTime from "../DateTime.js";
import * as Effect from "../Effect.js";
import * as SchemaBinary from "../encoding/SchemaBinary.js";
import { constVoid } from "../Function.js";
import * as Uuid from "../internal/uuid.js";
import * as Layer from "../Layer.js";
import * as Order from "../Order.js";
import * as PubSub from "../PubSub.js";
import * as Schema from "../Schema.js";
import * as Semaphore from "../Semaphore.js";
import { ConflictIndex, entryIdOrder } from "./internal/conflicts.js";
/**
 * Context service for storing and replaying event journal entries.
 *
 * **Details**
 *
 * The service writes local entries, imports entries from remote journals, exposes
 * a stream of local changes, and provides per-store locking.
 *
 * Entries written by `EventLog` carry payloads encoded with their event's
 * `payloadSchemaBinary`; see {@link Entry} for how to decode them.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export class EventJournal extends /*#__PURE__*/Context.Service()("effect/eventlog/EventJournal") {}
const TypeId = "effect/eventlog/EventJournal/EventJournalError";
/**
 * Error raised by event journal operations.
 *
 * **Details**
 *
 * The error records the journal method that failed and the underlying cause.
 *
 * @stability unstable
 * @category errors
 * @since 4.0.0
 */
export class EventJournalError extends /*#__PURE__*/Data.TaggedError("EventJournalError") {
  /**
   * Marks this value as an event journal error for runtime guards.
   *
   * @stability unstable
   * @since 4.0.0
   */
  [TypeId] = TypeId;
}
/**
 * Runtime brand identifier used for `RemoteId` values.
 *
 * @stability unstable
 * @category type IDs
 * @since 4.0.0
 */
export const RemoteIdTypeId = "effect/eventlog/EventJournal/RemoteId";
/**
 * Schema for branded remote event journal identifiers.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const RemoteId = /*#__PURE__*/Schema.Uint8Array.pipe(/*#__PURE__*/Schema.brand(RemoteIdTypeId));
/**
 * Generates a new random `RemoteId`.
 *
 * **When to use**
 *
 * Use when generating a fresh event-log remote id internally and the UUID bytes
 * are trusted to satisfy the brand.
 *
 * **Gotchas**
 *
 * This is unsafe because the generated UUID bytes are cast to the brand without
 * schema validation.
 *
 * @stability unstable
 * @category unsafe
 * @since 4.0.0
 */
export const makeRemoteIdUnsafe = () => SecureRandom.uuidV4Unsafe({
  format: "bytes"
});
/**
 * Runtime brand identifier used for `EntryId` values.
 *
 * @stability unstable
 * @category type IDs
 * @since 4.0.0
 */
export const EntryIdTypeId = "effect/eventlog/EventJournal/EntryId";
/**
 * Schema for branded event journal entry identifiers.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export const EntryId = /*#__PURE__*/Schema.Uint8Array.pipe(/*#__PURE__*/Schema.brand(EntryIdTypeId));
/**
 * Provides an Ordering instance for entry identifiers based on their raw UUID bytes.
 *
 * @stability unstable
 * @category ordering
 * @since 4.0.0
 */
export const EntryIdOrder = entryIdOrder;
const maxEntryIdMillis = 2 ** 48 - 1;
const processEntryIds = {
  millis: 0,
  counter: 0
};
const nextEntryId = (sequence, now) => {
  if (now > sequence.millis) {
    sequence.millis = now;
    sequence.counter = 0;
  } else if (++sequence.counter > 0xfff) {
    sequence.millis++;
    sequence.counter = 0;
  }
  // The sequence only moves forward, so once exhausted it stays exhausted.
  if (sequence.millis > maxEntryIdMillis) {
    throw new RangeError("The entry id sequence has passed the last UUID v7 millisecond");
  }
  const bytes = Uuid.v7Bytes(sequence.millis, SecureRandom.randomBytesUnsafe(16));
  // The counter replaces the 12 random `rand_a` bits after the version.
  bytes[6] = 0x70 | sequence.counter >> 8;
  bytes[7] = sequence.counter & 0xff;
  return bytes;
};
// The process sequence, or a copy advanced to `floor` when that is later. The
// copy is never written back, so a floor read from uncommitted rows leaves the
// process sequence alone.
const sequenceAfter = floor => {
  if (floor === undefined) return processEntryIds;
  const millis = entryIdMillis(floor);
  // Continuing from the floor's `rand_a` sorts the next id after it.
  const counter = (floor[6] & 0x0f) << 8 | floor[7];
  return millis > processEntryIds.millis || millis === processEntryIds.millis && counter > processEntryIds.counter ? {
    millis,
    counter
  } : processEntryIds;
};
const maxEntryId = ids => {
  let latest;
  for (const id of ids) {
    if (latest === undefined || EntryIdOrder(id, latest) === 1) latest = id;
  }
  return latest;
};
/**
 * Generates a UUID v7 `EntryId`, optionally using the supplied millisecond
 * timestamp.
 *
 * **When to use**
 *
 * Use when generating an event-log entry id internally and the UUID v7 bytes
 * are trusted to satisfy the brand.
 *
 * **Details**
 *
 * Ids taken from the clock are strictly ascending within the current process.
 * Ids created in the same millisecond carry an incrementing 12-bit counter. If
 * the clock stalls or moves backwards, ids keep the last millisecond, and
 * after 4096 ids in one millisecond they move to the next one.
 *
 * The journals generate local ids from this sequence, or from a copy of it
 * advanced past the latest id in their store, so a local id sorts after every
 * entry committed to that store, even when the local clock is behind.
 *
 * **Gotchas**
 *
 * This is unsafe because the generated UUID bytes are cast to the brand without
 * schema validation.
 *
 * Throws a `RangeError` once the sequence passes the last UUID v7 millisecond.
 * Every later call throws too, because any id it could return would sort before
 * one already generated.
 *
 * Ids created with an explicit `msecs` are not part of the sequence, and clamp
 * to the UUID v7 range.
 *
 * @stability unstable
 * @category unsafe
 * @since 4.0.0
 */
export const makeEntryIdUnsafe = (options = {}) => options.msecs !== undefined ? Uuid.v7Bytes(options.msecs, SecureRandom.randomBytesUnsafe(16)) : nextEntryId(processEntryIds, Date.now());
// Imported ids further ahead of the local clock than this are logged.
const maxClockSkewMillis = 24 * 60 * 60 * 1000;
/**
 * Logs a warning when the latest of the imported `ids` is more than 24 hours
 * ahead of the supplied `clock`. Memory and IndexedDB journals call this after
 * commit; SQL calls it at the end of its transaction body, so a later rollback
 * (including an enclosing transaction rollback) can still leave a warning.
 *
 * @internal
 */
export const warnIfAhead = (clock, ids) => {
  const latest = maxEntryId(ids);
  if (latest === undefined) return Effect.void;
  const ahead = entryIdMillis(latest) - clock.currentTimeMillisUnsafe();
  if (ahead <= maxClockSkewMillis) return Effect.void;
  return Effect.logWarning(`Imported an entry id ${Math.round(ahead / 3_600_000)} hours ahead of the local clock`).pipe(Effect.annotateLogs({
    service: "EventJournal",
    entryId: Uuid.stringify(latest)
  }));
};
/**
 * Extracts the millisecond timestamp encoded in a UUID v7 `EntryId`.
 *
 * @stability unstable
 * @category getters
 * @since 4.0.0
 */
export const entryIdMillis = entryId =>
// Multiply instead of shifting: bitwise operators are signed 32-bit.
((((entryId[0] * 256 + entryId[1]) * 256 + entryId[2]) * 256 + entryId[3]) * 256 + entryId[4]) * 256 + entryId[5];
/**
 * Schema for a committed event journal entry.
 *
 * **Details**
 *
 * An entry records its ID, event tag, primary key, and SchemaBinary-encoded
 * payload, with helpers for array SchemaBinary encoding and creation timestamps.
 *
 * **Gotchas**
 *
 * `EventLog` encodes `payload` with the `payloadSchemaBinary` of the event whose
 * tag is `entry.event`, so decode it with that event's codec. A codec with an
 * incompatible wire layout, such as a union of a group's tagged payload schemas,
 * cannot read it. Entries from remote journals can carry tags the local schema
 * does not define.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export class Entry extends /*#__PURE__*/Schema.Class("effect/eventlog/EventJournal/Entry")({
  id: EntryId,
  event: Schema.String,
  primaryKey: Schema.String,
  payload: Schema.Uint8Array
}) {
  /**
   * SchemaBinary codec for arrays of committed event journal entries.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static arraySchemaBinary = /*#__PURE__*/Schema.Array(/*#__PURE__*/SchemaBinary.toCodec(Entry));
  /**
   * Encodes arrays of committed entries with the SchemaBinary entry codec.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static encodeArray = /*#__PURE__*/Schema.encodeUnknownEffect(Entry.arraySchemaBinary);
  /**
   * Decodes arrays of committed entries with the SchemaBinary entry codec.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static decodeArray = (input, options) => Effect.map(decodeEntryFieldsArray(input, options), Arr.map(entryFromFields));
  /**
   * Ordering for committed entries by their event journal entry id.
   *
   * @stability unstable
   * @since 4.0.0
   */
  static Order = /*#__PURE__*/Order.make((a, b) => EntryIdOrder(a.id, b.id));
  #idString;
  /**
   * String representation of the entry id.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get idString() {
    return this.#idString ??= Uuid.stringify(this.id);
  }
  /**
   * Creation timestamp encoded in the UUID v7 entry id, in epoch milliseconds.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get createdAtMillis() {
    return entryIdMillis(this.id);
  }
  /**
   * Creation timestamp encoded in the UUID v7 entry id, as a UTC date-time.
   *
   * @stability unstable
   * @since 4.0.0
   */
  get createdAt() {
    return DateTime.makeUnsafe(this.createdAtMillis);
  }
}
/**
 * Schema for an event journal entry received from a remote source.
 *
 * **Details**
 *
 * It pairs the remote sequence number with the journal entry payload.
 *
 * @stability unstable
 * @category schemas
 * @since 4.0.0
 */
export class RemoteEntry extends /*#__PURE__*/Schema.Class("effect/eventlog/EventJournal/RemoteEntry")({
  remoteSequence: Schema.Natural,
  entry: Entry
}) {}
// Decoding frames into the plain field structs and then constructing the
// classes from the already validated fields skips the per-instance class
// decode, which costs more than reading the frame. The wire format is the same.
/** @internal */
export const EntryFields = /*#__PURE__*/Schema.Struct(Entry.fields);
/** @internal */
export const entryFromFields = fields => Schema.makeClassTrusted(Entry, fields);
const decodeEntryFieldsArray = /*#__PURE__*/Schema.decodeUnknownEffect(/*#__PURE__*/Schema.Array(/*#__PURE__*/SchemaBinary.toCodec(EntryFields)));
/**
 * Creates local entries with ids after every id in `after`, normally the
 * latest id in the journal's store.
 *
 * @internal
 */
export const makeEntries = (entries, after) => Effect.try({
  try: () => {
    const sequence = sequenceAfter(maxEntryId(after));
    return Arr.map(entries, ({
      event,
      payload,
      primaryKey
    }) => new Entry({
      id: nextEntryId(sequence, Date.now()),
      event,
      primaryKey,
      payload
    }, {
      disableChecks: true
    }));
  },
  catch: cause => new EventJournalError({
    method: "writeMany",
    cause
  })
});
/**
 * Creates an in-memory `EventJournal` service.
 *
 * **Gotchas**
 *
 * Entries, remote tracking state, and locks live only in the current process and
 * are lost when the service is discarded.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const makeMemory = /*#__PURE__*/Effect.gen(function* () {
  const journal = [];
  // Local writes append in commit order, which unserialized direct callers can
  // make differ from id order, leaving the journal unordered until the next
  // import re-sorts it. Remote backlogs are subsequences of the journal, so one
  // flag covers them too.
  let journalSorted = true;
  // The latest committed id, the floor for local ids.
  let latestId;
  const commitLatest = ids => {
    latestId = maxEntryId(latestId === undefined ? ids : [latestId, ...ids]);
  };
  const clock = yield* Clock.Clock;
  const byId = new Map();
  const remotes = new Map();
  const pubsub = yield* PubSub.unbounded();
  const storeSemaphores = new Map();
  const withLock = storeId => {
    let semaphore = storeSemaphores.get(storeId);
    if (!semaphore) {
      semaphore = Semaphore.makeUnsafe(1);
      storeSemaphores.set(storeId, semaphore);
    }
    return semaphore.withPermit;
  };
  const ensureRemote = remoteId => {
    const remoteIdString = Uuid.stringify(remoteId);
    const remote = remotes.get(remoteIdString);
    if (remote) return remote;
    const created = {
      sequence: 0,
      missing: journal.slice()
    };
    remotes.set(remoteIdString, created);
    return created;
  };
  const writeMany = ({
    effect,
    entries
  }) => Effect.acquireUseRelease(Effect.suspend(() => makeEntries(entries, latestId === undefined ? [] : [latestId])), effect, (entries, exit) => Effect.suspend(() => {
    if (exit._tag === "Failure") return Effect.void;
    for (const entry of entries) {
      const last = journal[journal.length - 1];
      if (last !== undefined && Entry.Order(last, entry) > 0) {
        journalSorted = false;
      }
      journal.push(entry);
      byId.set(entry.idString, entry);
      remotes.forEach(remote => {
        remote.missing.push(entry);
      });
    }
    commitLatest(entries.map(entry => entry.id));
    return PubSub.publishAll(pubsub, entries);
  }));
  return EventJournal.of({
    entries: Effect.sync(() => journal.slice()),
    write: ({
      effect,
      ...entry
    }) => writeMany({
      entries: [entry],
      effect: entries => effect(entries[0])
    }),
    writeMany,
    writeFromRemote: Effect.fnUntraced(function* (options) {
      const remote = ensureRemote(options.remoteId);
      const uncommittedRemotes = [];
      const duplicateEntries = [];
      // Overlapping batches can repeat an entry; the first copy wins.
      const incomingIds = new Set();
      for (const remoteEntry of options.entries) {
        const idString = remoteEntry.entry.idString;
        if (byId.has(idString)) {
          duplicateEntries.push(remoteEntry.entry);
        } else if (!incomingIds.has(idString)) {
          incomingIds.add(idString);
          uncommittedRemotes.push(remoteEntry);
        }
      }
      const compacted = options.compact ? yield* options.compact(uncommittedRemotes) : uncommittedRemotes.map(remoteEntry => remoteEntry.entry);
      if (Arr.isReadonlyArrayNonEmpty(compacted)) {
        const index = new ConflictIndex(compacted);
        const oldest = index.oldest;
        // Only the suffix with greater ids can conflict, unless local writes
        // left the journal unordered.
        let i = journalSorted ? journal.length : 0;
        while (i > 0 && Entry.Order(journal[i - 1], oldest) > 0) i--;
        for (; i < journal.length; i++) {
          index.add(journal[i]);
        }
        yield* options.effect(index.toBatch());
      }
      for (const remoteEntry of uncommittedRemotes) {
        byId.set(remoteEntry.entry.idString, remoteEntry.entry);
      }
      // Sequences advance with the commit, so a failed batch is redelivered.
      remote.sequence = nextSequenceAfter(options.entries, remote.sequence);
      const imported = uncommittedRemotes.map(remoteEntry => remoteEntry.entry).sort(Entry.Order);
      insertOrdered(journal, journalSorted, imported);
      remotes.forEach(target => {
        if (target !== remote) {
          insertOrdered(target.missing, journalSorted, imported);
        } else if (!journalSorted) {
          target.missing.sort(Entry.Order);
        }
      });
      journalSorted = true;
      commitLatest(imported.map(entry => entry.id));
      yield* warnIfAhead(clock, imported.map(entry => entry.id));
      return {
        duplicateEntries
      };
    }),
    withRemoteUncommited: (remoteId, f) => Effect.acquireUseRelease(Effect.sync(() => ensureRemote(remoteId).missing.slice()), entries => Arr.isReadonlyArrayNonEmpty(entries) ? Effect.asSome(f(entries)) : Effect.succeedNone, (entries, exit) => Effect.sync(() => {
      if (exit._tag === "Failure") return;
      if (entries.length === 0) return;
      const uploaded = new Set(entries);
      const remote = ensureRemote(remoteId);
      remote.missing = remote.missing.filter(entry => !uploaded.has(entry));
    })),
    writeRemoteAcks: ({
      acks,
      firstSequence,
      remoteId
    }) => Effect.sync(() => {
      const remote = ensureRemote(remoteId);
      remote.sequence = advanceSequence(remote.sequence, acks, firstSequence);
    }),
    nextRemoteSequence: remoteId => Effect.sync(() => ensureRemote(remoteId).sequence),
    entriesById: ids => Effect.sync(() => ids.map(id => byId.get(Uuid.stringify(id)))),
    changes: PubSub.subscribe(pubsub),
    destroy: Effect.sync(() => {
      journal.length = 0;
      journalSorted = true;
      latestId = undefined;
      byId.clear();
      remotes.clear();
    }),
    withLock
  });
});
// Same result as appending `additions` and sorting by id.
const insertOrdered = (entries, sorted, additions) => {
  let i = entries.length - 1;
  for (let n = 0; n < additions.length; n++) {
    entries.push(additions[n]);
  }
  if (!sorted) {
    entries.sort(Entry.Order);
    return;
  }
  // Merge from the back, so additions sorting after the whole array cost O(additions).
  let j = additions.length - 1;
  let k = entries.length - 1;
  while (j >= 0) {
    if (i >= 0 && Entry.Order(entries[i], additions[j]) > 0) {
      entries[k--] = entries[i--];
    } else {
      entries[k--] = additions[j--];
    }
  }
};
/**
 * Layer that provides an in-memory `EventJournal`.
 *
 * **Gotchas**
 *
 * All journal data is stored in process memory and is not persisted across layer
 * lifetimes.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerMemory = /*#__PURE__*/Layer.effect(EventJournal, makeMemory);
/**
 * Creates an `EventJournal` backed by IndexedDB.
 *
 * **Details**
 *
 * The journal stores entries and remote replication metadata in the configured
 * browser database, publishes local changes, and requires `Scope` so the database
 * connection can be closed when the scope ends.
 *
 * When `BroadcastChannel` is available, entries other tabs commit to the same
 * database are published to `externalChanges`. `EventLog` invalidates their
 * reactivity keys without running their handlers, so keep projections in
 * storage the tabs share.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const makeIndexedDb = options => Effect.gen(function* () {
  const database = options?.database ?? "effect_event_journal";
  const openRequest = indexedDB.open(database, 2);
  openRequest.onupgradeneeded = event => {
    const db = openRequest.result;
    const tx = openRequest.transaction;
    if (event.oldVersion < 1) {
      const entries = db.createObjectStore("entries", {
        keyPath: "id"
      });
      entries.createIndex("id", "id", {
        unique: true
      });
      entries.createIndex("event", "event");
      db.createObjectStore("remoteEntryId", {
        keyPath: ["remoteId"]
      }).createIndex("id", "remoteId", {
        unique: true
      });
    }
    const entries = tx.objectStore("entries");
    // Bounds conflict reads to one event and primary key.
    entries.createIndex("conflict", ["event", "primaryKey", "id"]);
    // Entry ids order creation, not insertion, so uploads checkpoint an
    // insertion sequence instead.
    const sequence = db.createObjectStore("entrySequence", {
      autoIncrement: true
    });
    // The remote each imported entry came from, so uploads skip it.
    const sources = db.createObjectStore("entrySource");
    if (event.oldVersion < 1) return;
    // Number the existing entries in creation order.
    const entryIds = entries.openKeyCursor();
    entryIds.onsuccess = () => {
      const cursor = entryIds.result;
      if (!cursor) return;
      sequence.add(cursor.primaryKey);
      cursor.continue();
    };
    // Version 1 kept a `remotes` row per entry per remote and recorded upload
    // progress as an entry id, which cannot become a checkpoint. Keep one
    // source per entry and, walking each remote's rows in sequence order, its
    // download cursor; then drop the store.
    const progress = tx.objectStore("remoteEntryId");
    progress.clear();
    const remotes = tx.objectStore("remotes").index("sequence").openCursor();
    remotes.onsuccess = () => {
      const cursor = remotes.result;
      if (!cursor) {
        db.deleteObjectStore("remotes");
        return;
      }
      const row = cursor.value;
      sources.put(row.remoteId, row.entryId);
      progress.put({
        remoteId: row.remoteId,
        nextSequence: row.sequence + 1
      });
      cursor.continue();
    };
  };
  const db = yield* Effect.acquireRelease(idbReq("open", () => openRequest), db => Effect.sync(() => db.close()));
  const pubsub = yield* PubSub.unbounded();
  const clock = yield* Clock.Clock;
  const external = yield* makeTabChannel(database);
  // Other tabs share the database but not the entry id sequence.
  const latestEntryId = Effect.callback(resume => {
    const tx = db.transaction("entries", "readonly");
    const request = tx.objectStore("entries").openKeyCursor(null, "prev");
    onTransactionDone(tx, "writeMany", resume, () => {
      const key = request.result?.primaryKey;
      if (key === undefined) return [];
      return [ArrayBuffer.isView(key) ? new Uint8Array(key.buffer, key.byteOffset, key.byteLength) : new Uint8Array(key)];
    });
    return Effect.sync(() => tx.abort());
  });
  const writeMany = ({
    effect,
    entries
  }) => Effect.uninterruptibleMask(restore => latestEntryId.pipe(Effect.flatMap(latest => makeEntries(entries, latest)), Effect.flatMap(committed => restore(effect(committed)).pipe(Effect.tap(Effect.callback(resume => {
    const tx = db.transaction(["entries", "entrySequence"], "readwrite");
    const store = tx.objectStore("entries");
    const sequence = tx.objectStore("entrySequence");
    for (const entry of committed) {
      store.put(encodeEntryIdb(entry));
      sequence.add(entry.id);
    }
    onTransactionDone(tx, "writeMany", resume, () => external?.post(committed));
  })), Effect.tap(PubSub.publishAll(pubsub, committed))))));
  return EventJournal.of({
    entries: idbReq("entries", () => db.transaction("entries", "readonly").objectStore("entries").index("id").getAll()).pipe(Effect.map(rows => rows.map(entryFromIdb))),
    entriesById: ids => Effect.callback(resume => {
      const entries = ids.map(() => undefined);
      const tx = db.transaction("entries", "readonly");
      const store = tx.objectStore("entries");
      for (let i = 0; i < ids.length; i++) {
        const request = store.get(ids[i]);
        request.onsuccess = () => {
          if (request.result !== undefined) entries[i] = entryFromIdb(request.result);
        };
      }
      onTransactionDone(tx, "entriesById", resume, () => entries);
      return Effect.sync(() => tx.abort());
    }),
    write: ({
      effect,
      ...entry
    }) => writeMany({
      entries: [entry],
      effect: entries => effect(entries[0])
    }),
    writeMany,
    writeFromRemote: Effect.fnUntraced(function* (options) {
      const uncommittedRemotes = [];
      const duplicateEntries = [];
      // Overlapping batches can repeat an entry; the first copy wins.
      const incomingIds = new Set();
      yield* Effect.callback(resume => {
        const tx = db.transaction("entries", "readonly");
        const entries = tx.objectStore("entries");
        // Requests in a transaction complete in the order they were issued.
        for (const remoteEntry of options.entries) {
          const request = entries.getKey(remoteEntry.entry.id);
          request.onsuccess = () => {
            const idString = remoteEntry.entry.idString;
            if (request.result !== undefined) {
              duplicateEntries.push(remoteEntry.entry);
            } else if (!incomingIds.has(idString)) {
              incomingIds.add(idString);
              uncommittedRemotes.push(remoteEntry);
            }
          };
        }
        onTransactionDone(tx, "writeFromRemote", resume, constVoid);
        return Effect.sync(() => tx.abort());
      });
      const compacted = options.compact ? yield* options.compact(uncommittedRemotes) : uncommittedRemotes.map(remoteEntry => remoteEntry.entry);
      const index = Arr.isReadonlyArrayNonEmpty(compacted) ? new ConflictIndex(compacted) : undefined;
      if (index) {
        yield* Effect.callback(resume => {
          const tx = db.transaction("entries", "readonly");
          const conflicts = tx.objectStore("entries").index("conflict");
          // One read per group of the entries with a greater id than its
          // oldest, in id order.
          for (const group of index.groups()) {
            const request = conflicts.getAll(IDBKeyRange.bound([group.event, group.primaryKey, group.oldest.id], [group.event, group.primaryKey, entryIdUpperBound], true));
            request.onsuccess = () => {
              for (const row of request.result) index.add(entryFromIdb(row));
            };
          }
          onTransactionDone(tx, "writeFromRemote", resume, constVoid);
          return Effect.sync(() => tx.abort());
        });
        yield* options.effect(index.toBatch());
      }
      yield* Effect.callback(resume => {
        const tx = db.transaction(["entries", "entrySource", "entrySequence", "remoteEntryId"], "readwrite");
        const entries = tx.objectStore("entries");
        const sources = tx.objectStore("entrySource");
        const sequence = tx.objectStore("entrySequence");
        for (const remoteEntry of uncommittedRemotes) {
          entries.add(encodeEntryIdb(remoteEntry.entry));
          sequence.add(remoteEntry.entry.id);
          sources.put(options.remoteId, remoteEntry.entry.id);
        }
        // Sequences advance with the commit, so a failed batch is redelivered.
        advanceProgress(tx.objectStore("remoteEntryId"), options.remoteId, "nextSequence", () => nextSequenceAfter(options.entries));
        // Announce what the handlers applied, not the stored inputs.
        onTransactionDone(tx, "writeFromRemote", resume, () => {
          if (index) external?.post(index.batch);
        });
        return Effect.sync(() => tx.abort());
      });
      yield* warnIfAhead(clock, uncommittedRemotes.map(remoteEntry => remoteEntry.entry.id));
      return {
        duplicateEntries
      };
    }),
    withRemoteUncommited: (remoteId, f) => {
      const remoteIdKey = remoteId;
      return Effect.callback(resume => {
        const entries = [];
        // The last insertion sequence visited, or 0 when nothing follows the checkpoint.
        let sequence = 0;
        const tx = db.transaction(["entries", "entrySource", "remoteEntryId", "entrySequence"], "readonly");
        const entriesStore = tx.objectStore("entries");
        const sourcesStore = tx.objectStore("entrySource");
        const checkpoint = tx.objectStore("remoteEntryId").get([remoteIdKey]);
        checkpoint.onsuccess = () => {
          const cursorRequest = tx.objectStore("entrySequence").openCursor(IDBKeyRange.lowerBound(checkpoint.result?.sequence ?? 0, true));
          cursorRequest.onsuccess = () => {
            const cursor = cursorRequest.result;
            if (!cursor) return;
            sequence = cursor.key;
            const entryId = cursor.value;
            const source = sourcesStore.get(entryId);
            source.onsuccess = () => {
              if (source.result !== undefined && indexedDB.cmp(source.result, remoteIdKey) === 0) return;
              const entry = entriesStore.get(entryId);
              entry.onsuccess = () => {
                entries.push(entryFromIdb(entry.result));
              };
            };
            cursor.continue();
          };
        };
        onTransactionDone(tx, "withRemoteUncommited", resume, () => ({
          entries,
          sequence
        }));
        return Effect.sync(() => tx.abort());
      }).pipe(Effect.flatMap(({
        entries,
        sequence
      }) => {
        if (sequence === 0) return Effect.succeedNone;
        entries.sort(byEntryId);
        return Effect.uninterruptibleMask(restore => restore(Arr.isReadonlyArrayNonEmpty(entries) ? Effect.asSome(f(entries)) : Effect.succeedNone).pipe(Effect.tap(Effect.callback(resume => {
          // Uploads can complete out of order; the checkpoint only moves forward.
          const tx = db.transaction("remoteEntryId", "readwrite");
          advanceProgress(tx.objectStore("remoteEntryId"), remoteId, "sequence", () => sequence);
          onTransactionDone(tx, "withRemoteUncommited", resume, constVoid);
        }))));
      }));
    },
    writeRemoteAcks: ({
      acks,
      firstSequence,
      remoteId
    }) => Effect.callback(resume => {
      const tx = db.transaction("remoteEntryId", "readwrite");
      advanceProgress(tx.objectStore("remoteEntryId"), remoteId, "nextSequence", next => advanceSequence(next, acks, firstSequence));
      onTransactionDone(tx, "writeRemoteAcks", resume, constVoid);
      return Effect.sync(() => tx.abort());
    }),
    nextRemoteSequence: remoteId => Effect.callback(resume => {
      const tx = db.transaction("remoteEntryId", "readonly");
      const progress = tx.objectStore("remoteEntryId").get([remoteId]);
      onTransactionDone(tx, "nextRemoteSequence", resume, () => progress.result?.nextSequence ?? 0);
      return Effect.sync(() => tx.abort());
    }),
    changes: PubSub.subscribe(pubsub),
    externalChanges: external?.changes,
    destroy: Effect.sync(() => {
      indexedDB.deleteDatabase(database);
    }),
    withLock: yield* makeBrowserWithLock(database)
  });
});
/**
 * The sequence following every entry in a delivered batch.
 *
 * @internal
 */
export const nextSequenceAfter = (entries, next = 0) => {
  for (const remoteEntry of entries) {
    if (remoteEntry.remoteSequence >= next) next = remoteEntry.remoteSequence + 1;
  }
  return next;
};
/**
 * Advances across contiguous acknowledgements without skipping unseen entries.
 *
 * @internal
 */
export const advanceSequence = (next, acks, firstSequence = 0) => {
  next = Math.max(next, firstSequence);
  const sequences = acks.map(ack => ack.sequence).sort((a, b) => a - b);
  for (const sequence of sequences) {
    if (sequence === next) next++;else if (sequence > next) break;
  }
  return next;
};
// Tabs may run other app versions, so each message is validated whole.
const makeTabChannel = /*#__PURE__*/Effect.fnUntraced(function* (database) {
  if (typeof BroadcastChannel === "undefined") return undefined;
  const channel = yield* Effect.acquireRelease(Effect.sync(() => new BroadcastChannel(`effect/eventlog/EventJournal/${database}`)), channel => Effect.sync(() => channel.close()));
  const pubsub = yield* PubSub.unbounded();
  channel.onmessage = ({
    data
  }) => {
    const entries = decodeTabMessage(data);
    if (entries._tag === "Some") {
      for (const entry of entries.value) PubSub.publishUnsafe(pubsub, entry);
    }
  };
  return {
    post: entries => {
      try {
        channel.postMessage(entries);
      } catch {
        // Closed during teardown.
      }
    },
    changes: PubSub.subscribe(pubsub)
  };
});
const decodeTabMessage = /*#__PURE__*/Schema.decodeUnknownOption(/*#__PURE__*/Schema.Array(Entry));
const makeBrowserWithLock = /*#__PURE__*/Effect.fnUntraced(function* (key) {
  if (typeof navigator !== "undefined" && "locks" in navigator) {
    return storeId => self => Effect.callback((resume, signal) => {
      navigator.locks.request(`${key}/${storeId}`, {
        signal
      }, () => new Promise(resolve => {
        resume(Effect.onExit(self, () => {
          resolve();
          return Effect.void;
        }));
      })).catch(defect => resume(Effect.die(defect)));
    });
  }
  const semaphores = new Map();
  return storeId => {
    let semaphore = semaphores.get(storeId);
    if (!semaphore) {
      semaphore = Semaphore.makeUnsafe(1);
      semaphores.set(storeId, semaphore);
    }
    return semaphore.withPermit;
  };
});
// Raises one progress field within the store's transaction; progress only moves forward.
const advanceProgress = (store, remoteId, field, next) => {
  const request = store.get([remoteId]);
  request.onsuccess = () => {
    const current = request.result?.[field] ?? 0;
    const value = next(current);
    if (value > current) store.put({
      ...request.result,
      remoteId,
      [field]: value
    });
  };
};
const byEntryId = (a, b) => indexedDB.cmp(a.id, b.id);
// Greater than or equal to every entry id.
const entryIdUpperBound = /*#__PURE__*/new Uint8Array(16).fill(0xff);
// Rows are written by `encodeEntryIdb`, so they are not validated again.
const entryFromIdb = row => new Entry({
  id: row.id,
  event: row.event,
  primaryKey: row.primaryKey,
  payload: row.payload
}, {
  disableChecks: true
});
const encodeEntryIdb = /*#__PURE__*/Schema.encodeSync(Entry);
/**
 * Provides `EventJournal` using the IndexedDB-backed implementation created by
 * `makeIndexedDb`.
 *
 * @stability unstable
 * @category layers
 * @since 4.0.0
 */
export const layerIndexedDb = options => Layer.effect(EventJournal, makeIndexedDb(options));
// Resumes when the transaction commits, and fails if it errors or aborts. An
// abort, such as a failed commit, does not always dispatch an error first.
const onTransactionDone = (tx, method, resume, onComplete) => {
  tx.oncomplete = () => resume(Effect.succeed(onComplete()));
  tx.onerror = tx.onabort = () => resume(Effect.fail(new EventJournalError({
    method,
    cause: tx.error
  })));
};
const idbReq = (method, evaluate) => Effect.callback(resume => {
  const request = evaluate();
  if (request.readyState === "done") {
    resume(Effect.succeed(request.result));
    return;
  }
  request.onsuccess = () => resume(Effect.succeed(request.result));
  request.onerror = () => resume(Effect.fail(new EventJournalError({
    method,
    cause: request.error
  })));
});
//# sourceMappingURL=EventJournal.js.map