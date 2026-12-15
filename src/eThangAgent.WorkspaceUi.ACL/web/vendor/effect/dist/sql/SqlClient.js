/**
 * Main SQL client service for tagged-template queries.
 *
 * `SqlClient` combines the tagged-template statement constructor with
 * connection acquisition, dialect compilation, transactions, row transforms,
 * tracing, and reactive query helpers. Driver integrations build this service
 * from their connection and compiler pieces.
 *
 * @stability unstable
 * @since 4.0.0
 */
import * as Cause from "../Cause.js";
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as Exit from "../Exit.js";
import { identity } from "../Function.js";
import { CurrentTransactionService, recordConnectionWait, waitClock } from "../internal/sql.js";
import * as Option from "../Option.js";
import { hasProperty } from "../Predicate.js";
import { Reactivity } from "../reactivity/Reactivity.js";
import * as Scope from "../Scope.js";
import * as Semaphore from "../Semaphore.js";
import * as Stream from "../Stream.js";
import * as Tracer from "../Tracer.js";
import { ConnectionError, SqlError, UnknownError } from "./SqlError.js";
import * as Statement from "./Statement.js";
const TypeId = "~effect/sql/SqlClient";
/**
 * Service tag for the active SQL client service.
 *
 * **When to use**
 *
 * Use to access or provide the SQL client used to build statements, stream
 * rows, reserve connections, and run transactions.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const SqlClient = /*#__PURE__*/Context.Service("effect/sql/SqlClient");
let clientIdCounter = 0;
let transactionSemaphoreIdCounter = 0;
const ATTR_DB_OPERATION_NAME = "db.operation.name";
/**
 * Constructs a `SqlClient` from connection acquirers, a compiler, transaction
 * commands, tracing attributes, optional row transforms, and reactive query
 * integration.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = /*#__PURE__*/Effect.fnUntraced(function* (options) {
  const transactionService = options.transactionService ?? TransactionConnection(clientIdCounter++);
  const isTransaction = options.isTransaction;
  const endedByDatabase = conn => isTransaction !== undefined && !isTransaction(conn);
  // Check Effect's transaction lifetime before asking the driver: the connection may already be closed.
  const transactionConnection = transaction => hasEnded(afterCommitBuffers.get(transaction)) || endedByDatabase(transaction[0]) ? transactionEnded : Effect.succeed(transaction[0]);
  const getConnection = Effect.flatMap(Effect.serviceOption(transactionService), Option.match({
    onNone: () => options.acquirer,
    onSome: transactionConnection
  }));
  const beginTransaction = options.beginTransaction ?? "BEGIN";
  const commit = options.commit ?? "COMMIT";
  const savepoint = options.savepoint ?? (name => `SAVEPOINT ${name}`);
  const releaseSavepoint = options.releaseSavepoint;
  const rollback = options.rollback ?? "ROLLBACK";
  const rollbackSavepoint = options.rollbackSavepoint ?? (name => `ROLLBACK TO SAVEPOINT ${name}`);
  const transactionAcquirer = options.transactionAcquirer ?? options.acquirer;
  const unprepared = (conn, sql) => conn.executeUnprepared(sql, [], undefined);
  const control = options.prepareTransactionControls === true ? (conn, sql) => conn.execute(sql, [], undefined) : unprepared;
  const cleanup = isTransaction ? (conn, sql) => isTransaction(conn) ? unprepared(conn, sql) : Effect.void : unprepared;
  const withTransaction = makeWithTransaction({
    transactionService,
    spanAttributes: options.spanAttributes,
    acquireConnection: restore => restore(transactionAcquirer),
    // Unlike the client's own, a provided statement isn't fixed, so it isn't prepared.
    begin: options.begin ?? ((conn, statement) => statement === undefined ? control(conn, beginTransaction) : unprepared(conn, statement)),
    // In SQLite, SAVEPOINT outside a transaction starts a new transaction.
    savepoint: (conn, id) => endedByDatabase(conn) ? transactionEnded : control(conn, savepoint(`effect_sql_${id}`)),
    releaseSavepoint: releaseSavepoint ? (conn, id) => cleanup(conn, releaseSavepoint(`effect_sql_${id}`)) : undefined,
    commit: typeof commit === "string" ? conn => control(conn, commit) : commit,
    onCommitFailure: options.onCommitFailure,
    rollback: conn => cleanup(conn, rollback),
    rollbackSavepoint: (conn, id) => cleanup(conn, rollbackSavepoint(`effect_sql_${id}`))
  });
  const afterCommit = makeAfterCommit(transactionService);
  const reactivity = yield* Reactivity;
  // A statement inside a transaction has to run on that transaction's
  // connection, so borrowing is only for statements that reach the pool.
  const borrower = options.borrower === undefined ? undefined : f => Effect.flatMap(Effect.serviceOption(transactionService), Option.match({
    onNone: () => options.borrower(f),
    onSome: transaction => Effect.flatMap(transactionConnection(transaction), f)
  }));
  const client = Object.assign(Statement.make(getConnection, options.compiler, options.spanAttributes, options.transformRows, borrower), {
    [TypeId]: TypeId,
    safe: undefined,
    withTransaction,
    transactionService,
    afterCommit,
    batch: statements => Statement.executeBatch(statements, getConnection, borrower, options.spanAttributes),
    reserve: transactionAcquirer,
    driver: options.driver,
    withoutTransforms() {
      const statement = Statement.make(getConnection, options.compiler.withoutTransform, options.spanAttributes, undefined, borrower);
      const client = Object.assign(statement, {
        ...this,
        ...statement
      });
      client.safe = client;
      client.withoutTransforms = () => client;
      return client;
    },
    reactive: options.reactiveQueue ? (keys, effect) => options.reactiveQueue(keys, effect).pipe(Effect.map(Stream.fromQueue), Stream.unwrap) : reactivity.stream,
    reactiveMailbox: options.reactiveQueue ?? reactivity.query
  });
  client.safe = client;
  return client;
});
/**
 * Builds the acquirers, borrower and failed-COMMIT cleanup for a SQLite client that
 * shares one connection through a semaphore.
 *
 * **Details**
 *
 * Both acquirers lease the connection into the current scope and hold the
 * semaphore until that scope closes. The borrower holds the same semaphore
 * until the statement finishes without creating a scope. Another fiber cannot
 * begin a transaction underneath either. Effects that use the connection directly,
 * such as an export, have to run inside `Effect.scoped`.
 *
 * SQLite can keep a transaction open after COMMIT fails, for example on a
 * deferred foreign key violation. `onCommitFailure` rolls it back before the
 * connection is reused. If that ROLLBACK fails, the connection is rejected, and
 * each acquisition or borrow retries the ROLLBACK once while holding the semaphore
 * until it succeeds. The database is never reopened, and transactions started with a
 * plain `BEGIN` are only touched after a failed cleanup.
 *
 * Pass `isTransaction` when the driver can report whether a transaction is
 * open. Without it, ROLLBACK always runs and SQLite's "no transaction is
 * active" error counts as clean.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const makeSqliteAcquirers = options => {
  const {
    isTransaction,
    semaphore
  } = options;
  let poisoned;
  const poison = cause => poisoned = new SqlError({
    reason: new ConnectionError({
      message: "SQLite connection cannot be reused after failed COMMIT cleanup",
      operation: "rollback",
      cause
    })
  });
  const rollback = conn => {
    if (isTransaction) {
      return isTransaction(conn) ? Effect.asVoid(conn.executeUnprepared("ROLLBACK", [], undefined)) : Effect.void;
    }
    return conn.executeUnprepared("ROLLBACK", [], undefined).pipe(Effect.asVoid, Effect.catchIf(isNoTransactionError, () => Effect.void));
  };
  const available = Effect.flatMap(options.connection, conn => {
    if (poisoned === undefined) return Effect.succeed(conn);
    return Effect.matchCauseEffect(rollback(conn), {
      onFailure: cause => Effect.fail(poison(cause)),
      onSuccess: () => {
        poisoned = undefined;
        return Effect.succeed(conn);
      }
    });
  });
  const lease = Effect.uninterruptibleMask(restore => Effect.andThen(restore(semaphore.takeScoped(1)), available));
  return {
    acquirer: lease,
    borrower: f => semaphore.withPermit(Effect.flatMap(available, f)),
    transactionAcquirer: lease,
    onCommitFailure: conn => Effect.tapCause(rollback(conn), cause => Effect.sync(() => poison(cause))),
    isTransaction: isTransaction && (conn => isTransaction(conn))
  };
};
const isNoTransactionError = error => {
  const cause = error.reason.cause;
  const message = typeof cause === "string" ? cause : hasProperty(cause, "message") && typeof cause.message === "string" ? cause.message : "";
  return /no transaction is active/i.test(message);
};
/**
 * A failed COMMIT cleanup leaves the connection in an unsafe state, so both the
 * COMMIT error and the cleanup error are promoted to defects: typed recovery
 * must not be able to hide them.
 */
const failuresToDefects = cause => Cause.fromReasons(cause.reasons.map(reason => Cause.isFailReason(reason) ? Cause.makeDieReason(reason.error).annotate(Cause.reasonAnnotations(reason)) : reason));
/**
 * Keyed by the transaction service value of each level, so removing the
 * transaction service also hides its buffer, and a transaction that
 * `makeWithTransaction` didn't start has none.
 */
const afterCommitBuffers = /*#__PURE__*/new WeakMap();
/**
 * Whether a level or one of its parents has ended. Forked fibers keep a level
 * in their context after it ends.
 */
const hasEnded = buffer => {
  for (; buffer !== undefined; buffer = buffer.parent) {
    if (!buffer.open) {
      return true;
    }
  }
  return false;
};
const transactionEnded = /*#__PURE__*/Effect.suspend(() => Effect.fail(new SqlError({
  reason: new UnknownError({
    cause: undefined,
    message: "SqlClient: the transaction has already ended"
  })
})));
/**
 * Returns the connection from a transaction tuple, or fails with a `SqlError`
 * if that transaction level or one of its parents has ended.
 *
 * **When to use**
 *
 * Use when a driver reads its transaction service directly and needs to reject
 * connections from transactions that have ended.
 *
 * **Gotchas**
 *
 * - The check runs when this function is called, not when the returned effect
 *   runs. Call it immediately before using the connection.
 * - Tuples not created by `makeWithTransaction` are untracked, so their
 *   connections are always returned.
 * - Holding the returned connection does not keep the transaction open.
 *
 * @stability unstable
 * @category transactions
 * @since 4.1.3
 */
export const activeTransactionConnection = transaction => hasEnded(afterCommitBuffers.get(transaction)) ? transactionEnded : Effect.succeed(transaction[0]);
const runAfterCommit = effect => Effect.ignoreCause(effect, {
  log: "Unhandled",
  message: "Unhandled error in SqlClient.afterCommit callback"
});
const makeAfterCommit = transactionService => effect => Effect.withFiber(fiber => {
  const transaction = Context.getOrUndefined(fiber.context, transactionService);
  const buffer = transaction && afterCommitBuffers.get(transaction);
  // Outside a transaction, or in one that doesn't buffer callbacks.
  if (buffer === undefined) {
    return runAfterCommit(effect);
  }
  if (hasEnded(buffer)) {
    return Effect.die(new Error("SqlClient.afterCommit: the transaction has already ended"));
  }
  // Runs later with the services in scope now, without the transaction.
  buffer.callbacks.push(Effect.provideContext(effect, Context.omit(transactionService)(fiber.context)));
  return Effect.void;
});
/**
 * Builds a transaction wrapper that begins top-level transactions, uses
 * savepoints for nested transactions, commits on success, and rolls back on
 * failure or interruption. Releases nested savepoints when `releaseSavepoint`
 * is provided.
 *
 * **Details**
 *
 * Transactions started this way are also recognized by `SqlResolver` when the
 * caller's context has no `SqlClient`, so their requests don't share a batch
 * with requests outside the transaction.
 *
 * Each callback below except `acquireConnection` is traced like a statement,
 * in its own client span under the `sql.transaction` span, named after the
 * operation and the target derived from `spanAttributes`, such as
 * `COMMIT mydb`. With `Statement.SpanPropagationEnabled`, a top-level
 * transaction also records how long `acquireConnection` took as
 * `db.client.connection.wait_time_ms`, so work a driver does there, such as
 * starting the transaction, counts as waiting for the connection.
 *
 * @stability unstable
 * @category transactions
 * @since 4.0.0
 */
export const makeWithTransaction = options => {
  const transactionSemaphore = Context.Service(`effect/sql/SqlClient/TransactionSemaphore/${transactionSemaphoreIdCounter++}`);
  const afterCommit = makeAfterCommit(options.transactionService);
  const target = Statement.spanTarget(options.spanAttributes);
  const deferInvalidations = reactivity => {
    const invalidate = keys => afterCommit(Effect.sync(() => reactivity.invalidateUnsafe(keys)));
    return {
      ...reactivity,
      invalidate,
      mutation: (keys, effect) => Effect.tap(effect, invalidate(keys))
    };
  };
  return effect => Effect.uninterruptibleMask(restore => Effect.useSpan("sql.transaction", {
    kind: "internal"
  }, span => Effect.withFiber(fiber => {
    for (const [key, value] of options.spanAttributes) {
      span.attribute(key, value);
    }
    const services = fiber.context;
    const reactivity = Context.getOrUndefined(services, Reactivity);
    const propagate = fiber.cache.tracerEnabled && fiber.getRef(Statement.SpanPropagationEnabled);
    const waitedClock = propagate ? waitClock(fiber) : undefined;
    // Runs a transaction control in a span of its own, so a failure ends
    // that span with the control's own exit.
    const control = (operation, effect) => Effect.useSpan(target === undefined ? operation : `${operation} ${target}`, {
      kind: "client",
      parent: span
    }, controlSpan => {
      for (const [key, value] of options.spanAttributes) {
        controlSpan.attribute(key, value);
      }
      controlSpan.attribute(ATTR_DB_OPERATION_NAME, operation);
      return effect;
    });
    const connOption = Context.getOption(services, options.transactionService);
    const conn = connOption._tag === "Some"
    // Checked under the savepoint permit: the parent can end while we wait.
    ? Effect.map(Effect.suspend(() => activeTransactionConnection(connOption.value)), conn => [undefined, conn]) : Effect.flatMap(Scope.make(), scope => Scope.provide(options.acquireConnection(restore), scope).pipe(Effect.provideService(Tracer.ParentSpan, span), Effect.map(conn => {
      if (waitedClock !== undefined) recordConnectionWait(span, waitedClock);
      return [scope, conn];
    }), Effect.onError(cause => Scope.close(scope, Exit.failCause(cause)))));
    const id = connOption._tag === "Some" ? connOption.value[1] + 1 : 0;
    const buffer = {
      callbacks: [],
      parent: connOption._tag === "Some" ? afterCommitBuffers.get(connOption.value) : undefined,
      open: true
    };
    let committed = false;
    const start = conn => id === 0 ? control("BEGIN", options.begin(conn, fiber.getRef(BeginTransaction))) : control("SAVEPOINT", options.savepoint(conn, id));
    const transaction = Effect.flatMap(conn, ([scope, conn]) => start(conn).pipe(Effect.flatMap(() => {
      const level = [conn, id];
      afterCommitBuffers.set(level, buffer);
      const transactionContext = services.pipe(Context.add(options.transactionService, level), Context.add(CurrentTransactionService, options.transactionService), reactivity ? Context.add(Reactivity, deferInvalidations(reactivity)) : identity, Context.add(transactionSemaphore, Semaphore.makeUnsafe(1)), Context.add(Tracer.ParentSpan, span));
      return Effect.onExitPrimitive(Effect.updateContext(restore(effect),
      // `transactionContext` already extends `services`, so merging it
      // into an unchanged fiber context would only copy every service.
      current => current === services ? transactionContext : Context.merge(current, transactionContext)), exit => {
        buffer.open = false;
        // The savepoint ended with its parent, and the connection
        // may already be in another transaction.
        if (hasEnded(buffer.parent)) {
          return Exit.isSuccess(exit) ? transactionEnded : exit;
        }
        let effect;
        if (Exit.isSuccess(exit)) {
          if (id === 0) {
            const onCommitFailure = options.onCommitFailure;
            const commit = control("COMMIT", options.commit(conn));
            effect = onCommitFailure ? Effect.catchCause(commit, commitCause => Effect.matchCauseEffect(control("ROLLBACK", onCommitFailure(conn)), {
              onFailure: cleanupCause => Effect.failCause(failuresToDefects(Cause.combine(commitCause, cleanupCause))),
              onSuccess: () => Effect.failCause(commitCause)
            })) : commit;
          } else {
            effect = Effect.void;
          }
        } else {
          effect = Effect.orDie(id > 0 ? control("ROLLBACK TO SAVEPOINT", options.rollbackSavepoint(conn, id)) : control("ROLLBACK", options.rollback(conn)));
        }
        if (id > 0 && options.releaseSavepoint) {
          const release = Effect.orDie(control("RELEASE SAVEPOINT", options.releaseSavepoint(conn, id)));
          // An ancestor can end while the savepoint rollback is in flight.
          effect = Effect.flatMap(effect, () => hasEnded(buffer.parent) ? Effect.void : release);
        }
        return Effect.flatMap(effect, () => {
          committed = Exit.isSuccess(exit);
          return exit;
        });
      }, true);
    }), scope ? eff => Effect.onExitPrimitive(eff, exit => Scope.close(scope, exit), true) : identity));
    // Runs once the connection is released, whether or not that succeeded.
    const settled = Effect.onExitPrimitive(transaction, () => {
      if (!committed || buffer.callbacks.length === 0) {
        return undefined;
      }
      if (buffer.parent !== undefined) {
        buffer.parent.callbacks.push(...buffer.callbacks);
        return undefined;
      }
      return Effect.forEach(buffer.callbacks, runAfterCommit, {
        discard: true
      });
    }, true);
    // The savepoint wait is interruptible; the savepoint and its cleanup are not.
    return id === 0 ? settled : restore(Context.getUnsafe(services, transactionSemaphore).withPermit(Effect.uninterruptible(settled)));
  })));
};
/**
 * Creates a unique context service tag for the active transaction connection of
 * a specific SQL client.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const TransactionConnection = clientId => Context.Service(`effect/sql/SqlClient/TransactionConnection/${clientId}`);
/**
 * Context reference used by SQL integrations to opt in to safe integer
 * handling; defaults to `false`.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const SafeIntegers = /*#__PURE__*/Context.Reference("effect/sql/SqlClient/SafeIntegers", {
  defaultValue: () => false
});
/**
 * Context reference holding the statement that starts a top-level
 * transaction in place of the client's `BEGIN`; defaults to `undefined`, which
 * keeps the client's.
 *
 * **When to use**
 *
 * Use when one transaction needs its own isolation level or access mode, as
 * in `BEGIN ISOLATION LEVEL SERIALIZABLE` on PostgreSQL, rather than following
 * the client's `BEGIN` with a `SET TRANSACTION`, which costs another round
 * trip.
 *
 * **Details**
 *
 * The statement runs unprepared. Nested transactions ignore it and keep their
 * savepoints.
 *
 * **Gotchas**
 *
 * It applies to every top-level transaction started while it is provided,
 * including in forked fibers, so provide it around the single
 * `withTransaction` it is meant for. `@effect/sql-libsql`, `@effect/sql-mssql`
 * and `@effect/sql-sqlite-do` don't start transactions with a SQL statement
 * and ignore it. MySQL can't set an isolation level in `START TRANSACTION`,
 * so `@effect/sql-mysql2` runs a `SET TRANSACTION` statement before its
 * `BEGIN`. The statement is sent as raw SQL, so never build it from untrusted
 * input.
 *
 * **Example** (Starting a serializable transaction)
 *
 * ```ts
 * import { Effect } from "effect"
 * import { SqlClient } from "effect/sql"
 *
 * const program = Effect.gen(function*() {
 *   const sql = yield* SqlClient.SqlClient
 *   return yield* sql.withTransaction(sql`SELECT 1`).pipe(
 *     Effect.provideService(SqlClient.BeginTransaction, "BEGIN ISOLATION LEVEL SERIALIZABLE")
 *   )
 * })
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.0.6
 */
export const BeginTransaction = /*#__PURE__*/Context.Reference("effect/sql/SqlClient/BeginTransaction", {
  defaultValue: () => undefined
});
//# sourceMappingURL=SqlClient.js.map