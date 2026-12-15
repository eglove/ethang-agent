import { Clock } from "../Clock.js";
import * as Context from "../Context.js";
import * as Effect from "../Effect.js";
import * as Effectable from "../Effectable.js";
import { constUndefined } from "../Function.js";
import * as internalEffect from "../internal/effect.js";
import * as InternalRecord from "../internal/record.js";
import { recordConnectionWait, waitClock } from "../internal/sql.js";
import { hasProperty } from "../Predicate.js";
import { TracerTimingEnabled } from "../References.js";
import * as Stream from "../Stream.js";
import * as Tracer from "../Tracer.js";
/**
 * Runtime type identifier for SQL `Fragment` values.
 *
 * @stability unstable
 * @category Type ID
 * @since 4.1.1
 */
export const FragmentTypeId = /*#__PURE__*/Symbol.for("~effect/sql/Statement/Fragment");
/**
 * Runtime type identifier for SQL `Segment` values.
 *
 * @stability unstable
 * @category Type ID
 * @since 4.1.1
 */
export const SegmentTypeId = /*#__PURE__*/Symbol.for("~effect/sql/Statement/Segment");
/**
 * Constructs a SQL `Fragment` from low-level statement segments.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const fragment = segments => ({
  [FragmentTypeId]: FragmentTypeId,
  segments
});
/**
 * Context reference for an optional current SQL statement transformer applied
 * before statement execution.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const CurrentTransformer = /*#__PURE__*/Context.Reference("effect/sql/CurrentTransformer", {
  defaultValue: constUndefined
});
/**
 * Parents driver spans under the statement span for every client in the current scope,
 * including acquisition and stream pulls, and records how long each statement
 * waited for a connection as `db.client.connection.wait_time_ms`. Defaults to
 * `false`; ignored when tracing is disabled.
 *
 * **Details**
 *
 * A top-level transaction also records how long it waited for its
 * connection on its `sql.transaction` span.
 *
 * @stability unstable
 * @category services
 * @since 4.0.0
 */
export const SpanPropagationEnabled = /*#__PURE__*/Context.Reference("effect/sql/SpanPropagationEnabled", {
  defaultValue: () => false
});
/**
 * Context reference for generating the span name used for SQL statement spans.
 *
 * **Details**
 *
 * Defaults to {@link spanName}. Resolved when each statement runs, leaving
 * span attributes such as `db.namespace` and `server.address` unchanged.
 *
 * **Example** (Using a stable statement span name)
 *
 * ```ts
 * import { Effect } from "effect"
 * import { Statement } from "effect/sql"
 *
 * const withStableSpanName = <A, E, R>(effect: Effect.Effect<A, E, R>) =>
 *   Effect.provideService(effect, Statement.SpanNameGenerator, () => "sql.execute")
 * ```
 *
 * @stability unstable
 * @category services
 * @since 4.1.7
 */
export const SpanNameGenerator = /*#__PURE__*/Context.Reference("effect/sql/Statement/SpanNameGenerator", {
  defaultValue: () => spanName
});
/**
 * Returns `true` when a value is a SQL `Fragment`.
 *
 * @stability unstable
 * @category guards
 * @since 4.0.0
 */
export const isFragment = u => hasProperty(u, FragmentTypeId);
/**
 * Creates a type guard for custom SQL segments with the specified custom kind.
 *
 * @stability unstable
 * @category guards
 * @since 4.0.0
 */
export const isCustom = kind => u => isSegment(u) && u._tag === "Custom" && u.kind === kind;
/**
 * Constructs a raw SQL literal segment. The literal text is not escaped, so use
 * bound parameters for untrusted values.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const literal = (value, params) => ({
  [SegmentTypeId]: SegmentTypeId,
  _tag: "Literal",
  value,
  params
});
/**
 * Constructs a SQL identifier segment that will be escaped by the active
 * compiler.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const identifier = value => ({
  [SegmentTypeId]: SegmentTypeId,
  _tag: "Identifier",
  value
});
/**
 * Constructs a bound parameter segment for a statement value.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const parameter = value => ({
  [SegmentTypeId]: SegmentTypeId,
  _tag: "Parameter",
  value
});
/**
 * Constructs an `ArrayHelper` segment for an array of values or fragments.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const arrayHelper = value => ({
  [SegmentTypeId]: SegmentTypeId,
  _tag: "ArrayHelper",
  value
});
const RecordInsertHelperProto = {
  [SegmentTypeId]: SegmentTypeId,
  _tag: "RecordInsertHelper",
  returning(sql) {
    const self = Object.create(Object.getPrototypeOf(this));
    Object.assign(self, this, {
      returningIdentifier: typeof sql === "string" || isFragment(sql) ? sql : fragment([sql])
    });
    return self;
  }
};
/**
 * Constructs a `RecordInsertHelper` from one or more row objects.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const recordInsertHelper = value => Object.assign(Object.create(RecordInsertHelperProto), {
  value,
  returningIdentifier: undefined
});
const RecordUpdateHelperProto = {
  ...RecordInsertHelperProto,
  _tag: "RecordUpdateHelper"
};
/**
 * Constructs a `RecordUpdateHelper` for multi-row update compilation using the
 * provided alias.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const recordUpdateHelper = (value, alias) => Object.assign(Object.create(RecordUpdateHelperProto), {
  value,
  alias,
  returningIdentifier: undefined
});
const RecordUpdateHelperSingleProto = {
  ...RecordInsertHelperProto,
  _tag: "RecordUpdateHelperSingle"
};
/**
 * Constructs a `RecordUpdateHelperSingle` from a record and a list of columns
 * to omit from the update.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const recordUpdateHelperSingle = (value, omit) => Object.assign(Object.create(RecordUpdateHelperSingleProto), {
  value,
  omit,
  returningIdentifier: undefined
});
/**
 * Creates a constructor for custom SQL segments of a specific kind handled by
 * the active compiler.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const custom = kind => (paramA, paramB, paramC) => ({
  [SegmentTypeId]: SegmentTypeId,
  _tag: "Custom",
  kind,
  paramA,
  paramB,
  paramC
});
/**
 * Creates a SQL statement constructor from a connection acquirer,
 * compiler, tracing attributes, and optional row transformation function.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const make = (acquirer, compiler, spanAttributes, transformRows, borrower) => {
  const self = Object.assign(function sql(strings, ...args) {
    if (typeof strings === "string") {
      return identifier(strings);
    } else if (Array.isArray(strings) && "raw" in strings) {
      return makeUnsafe(templateSegments(strings, args), acquirer, compiler, spanAttributes, transformRows, borrower, self);
    }
    throw "absurd";
  }, {
    unsafe(sql, params) {
      return makeUnsafe([literal(sql, params)], acquirer, compiler, spanAttributes, transformRows, borrower, self);
    },
    literal(sql) {
      return fragment([literal(sql)]);
    },
    in: in_,
    insert(value) {
      return recordInsertHelper(Array.isArray(value) ? value : [value]);
    },
    update(value, omit) {
      return recordUpdateHelperSingle(value, omit ?? []);
    },
    updateValues(value, alias) {
      return recordUpdateHelper(value, alias);
    },
    and,
    or,
    csv,
    join,
    onDialect(options) {
      return options[compiler.dialect]();
    },
    onDialectOrElse(options) {
      return options[compiler.dialect] !== undefined ? options[compiler.dialect]() : options.orElse();
    }
  });
  return self;
};
/**
 * Builds a `Statement` from template strings and arguments, preserving
 * fragments and helper segments while converting ordinary interpolated values
 * into bound parameters.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const statement = (acquirer, compiler, strings, args, spanAttributes, transformRows, borrower) => makeUnsafe(templateSegments(strings, args), acquirer, compiler, spanAttributes, transformRows, borrower, undefined);
const templateSegments = (strings, args) => {
  const segments = strings[0].length > 0 ? [literal(strings[0])] : [];
  for (let i = 0; i < args.length; i++) {
    const arg = args[i];
    if (isFragment(arg)) {
      segments.push(...arg.segments);
    } else if (isSegment(arg)) {
      segments.push(arg);
    } else {
      segments.push(parameter(arg));
    }
    if (strings[i + 1].length > 0) {
      segments.push(literal(strings[i + 1]));
    }
  }
  return segments;
};
/**
 * Creates a helper that joins SQL clauses with a literal separator, optionally
 * wrapping multiple clauses in parentheses and using a fallback for an empty
 * list.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export function join(lit, addParens = true, fallback = "") {
  const literalStatement = literal(lit);
  const fallbackFragment = fragment([literal(fallback)]);
  return clauses => {
    if (clauses.length === 0) {
      return fallbackFragment;
    } else if (clauses.length === 1) {
      return fragment(convertLiteralOrFragment(clauses[0]));
    }
    const segments = [];
    if (addParens) {
      segments.push(literal("("));
    }
    segments.push.apply(segments, convertLiteralOrFragment(clauses[0]));
    for (let i = 1; i < clauses.length; i++) {
      segments.push(literalStatement);
      segments.push.apply(segments, convertLiteralOrFragment(clauses[i]));
    }
    if (addParens) {
      segments.push(literal(")"));
    }
    return fragment(segments);
  };
}
/**
 * Combines clauses with `AND`, parenthesizing multiple clauses and returning
 * `1=1` when the list is empty.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const and = /*#__PURE__*/join(" AND ", true, "1=1");
/**
 * Combines clauses with `OR`, parenthesizing multiple clauses and returning
 * `1=1` when the list is empty.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const or = /*#__PURE__*/join(" OR ", true, "1=1");
/**
 * Creates a comma-separated SQL fragment from values, optionally adding a
 * prefix, and returns an empty fragment when no values are provided.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const csv = function (...args) {
  if (args[args.length - 1].length === 0) {
    return emptyFragment;
  }
  if (args.length === 1) {
    return csvRaw(args[0]);
  }
  return fragment([literal(`${args[0]} `), ...csvRaw(args[1]).segments]);
};
const csvRaw = /*#__PURE__*/join(",", false);
const emptyFragment = /*#__PURE__*/fragment([/*#__PURE__*/literal("")]);
/**
 * Creates a dialect-specific SQL `Compiler` from rendering callbacks.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const makeCompiler = options => {
  const self = Object.create(CompilerProto);
  self.options = options;
  self.dialect = options.dialect;
  self.disableTransforms = false;
  self.statementCache = new WeakMap();
  self.statementCacheNoTransform = new WeakMap();
  return self;
};
const CompilerProto = {
  compile(statement, withoutTransform = false, placeholderOverride) {
    const opts = this.options;
    withoutTransform = withoutTransform || this.disableTransforms;
    const cache = withoutTransform ? this.statementCacheNoTransform : this.statementCache;
    const cached = cache.get(statement);
    if (cached !== undefined && placeholderOverride === undefined) {
      return cached;
    }
    const segments = statement.segments;
    const len = segments.length;
    let sql = "";
    const binds = [];
    let placeholderCount = 0;
    const placeholder = placeholderOverride ?? (u => opts.placeholder(++placeholderCount, u));
    const placeholderNoIncrement = u => opts.placeholder(placeholderCount, u);
    const placeholders = makePlaceholdersArray(placeholder);
    for (let i = 0; i < len; i++) {
      const segment = segments[i];
      switch (segment._tag) {
        case "Literal":
          {
            sql += segment.value;
            if (segment.params) {
              binds.push.apply(binds, segment.params);
            }
            break;
          }
        case "Identifier":
          {
            sql += opts.onIdentifier(segment.value, withoutTransform);
            break;
          }
        case "Parameter":
          {
            sql += placeholder(segment.value);
            binds.push(segment.value);
            break;
          }
        case "ArrayHelper":
          {
            if (segment.value.length === 0) {
              const inKeyword = emptyInKeyword.exec(sql);
              if (inKeyword === null || isInLineComment(sql, inKeyword.index)) {
                sql += "()";
              } else if (this.dialect === "pg") {
                // an empty subquery is typed as text in postgres, so compare with an
                // empty array, which takes the type of the left operand instead
                sql = sql.slice(0, inKeyword.index) + (inKeyword[1] ? "<> ALL('{}')" : "= ANY('{}')");
              } else {
                sql += "(SELECT NULL WHERE 1=0)";
              }
              break;
            }
            sql += `(${placeholders(segment.value)})`;
            binds.push.apply(binds, segment.value);
            break;
          }
        case "RecordInsertHelper":
          {
            const keys = Object.keys(segment.value[0]);
            if (opts.onInsert) {
              const values = new Array(segment.value.length);
              let placeholders = "";
              for (let i = 0; i < segment.value.length; i++) {
                const row = new Array(keys.length);
                values[i] = row;
                placeholders += i === 0 ? "(" : ",(";
                for (let j = 0; j < keys.length; j++) {
                  const key = keys[j];
                  const value = segment.value[i][key];
                  const primitive = extractPrimitive(value, opts.onCustom, placeholderNoIncrement, withoutTransform);
                  row[j] = primitive;
                  placeholders += j === 0 ? placeholder(value) : `,${placeholder(value)}`;
                }
                placeholders += ")";
              }
              const [s, b] = opts.onInsert(keys.map(_ => opts.onIdentifier(_, withoutTransform)), placeholders, values, typeof segment.returningIdentifier === "string" ? [segment.returningIdentifier, []] : segment.returningIdentifier ? this.compile(segment.returningIdentifier, withoutTransform, placeholder) : undefined);
              sql += s;
              binds.push.apply(binds, b);
            } else {
              let placeholders = "";
              for (let i = 0; i < segment.value.length; i++) {
                placeholders += i === 0 ? "(" : ",(";
                for (let j = 0; j < keys.length; j++) {
                  const value = segment.value[i][keys[j]];
                  const primitive = extractPrimitive(value, opts.onCustom, placeholderNoIncrement, withoutTransform);
                  binds.push(primitive);
                  placeholders += j === 0 ? placeholder(value) : `,${placeholder(value)}`;
                }
                placeholders += ")";
              }
              sql += `${generateColumns(keys, opts.onIdentifier, withoutTransform)} VALUES ${placeholders}`;
              if (typeof segment.returningIdentifier === "string") {
                sql += ` RETURNING ${segment.returningIdentifier}`;
              } else if (segment.returningIdentifier) {
                sql += " RETURNING ";
                const [s, b] = this.compile(segment.returningIdentifier, withoutTransform, placeholder);
                sql += s;
                binds.push.apply(binds, b);
              }
            }
            break;
          }
        case "RecordUpdateHelperSingle":
          {
            let keys = Object.keys(segment.value);
            if (segment.omit.length > 0) {
              keys = keys.filter(key => !segment.omit.includes(key));
            }
            if (opts.onRecordUpdateSingle) {
              const [s, b] = opts.onRecordUpdateSingle(keys.map(_ => opts.onIdentifier(_, withoutTransform)), keys.map(key => extractPrimitive(segment.value[key], opts.onCustom, placeholderNoIncrement, withoutTransform)), typeof segment.returningIdentifier === "string" ? [segment.returningIdentifier, []] : segment.returningIdentifier ? this.compile(segment.returningIdentifier, withoutTransform, placeholder) : undefined);
              sql += s;
              binds.push.apply(binds, b);
            } else {
              for (let i = 0, len = keys.length; i < len; i++) {
                const column = opts.onIdentifier(keys[i], withoutTransform);
                if (i === 0) {
                  sql += `${column} = ${placeholder(segment.value[keys[i]])}`;
                } else {
                  sql += `, ${column} = ${placeholder(segment.value[keys[i]])}`;
                }
                binds.push(extractPrimitive(segment.value[keys[i]], opts.onCustom, placeholderNoIncrement, withoutTransform));
              }
              if (typeof segment.returningIdentifier === "string") {
                if (this.dialect === "mssql") {
                  sql += ` OUTPUT ${segment.returningIdentifier === "*" ? "INSERTED.*" : segment.returningIdentifier}`;
                } else {
                  sql += ` RETURNING ${segment.returningIdentifier}`;
                }
              } else if (segment.returningIdentifier) {
                sql += this.dialect === "mssql" ? " OUTPUT " : " RETURNING ";
                const [s, b] = this.compile(segment.returningIdentifier, withoutTransform, placeholder);
                sql += s;
                binds.push.apply(binds, b);
              }
            }
            break;
          }
        case "RecordUpdateHelper":
          {
            const keys = Object.keys(segment.value[0]);
            const values = new Array(segment.value.length);
            let placeholders = "";
            for (let i = 0; i < segment.value.length; i++) {
              const row = new Array(keys.length);
              values[i] = row;
              placeholders += i === 0 ? "(" : ",(";
              for (let j = 0; j < keys.length; j++) {
                const key = keys[j];
                const value = segment.value[i][key];
                row[j] = extractPrimitive(value, opts.onCustom, placeholderNoIncrement, withoutTransform);
                placeholders += j === 0 ? placeholder(value) : `,${placeholder(value)}`;
              }
              placeholders += ")";
            }
            const [s, b] = opts.onRecordUpdate(placeholders, opts.onIdentifier(segment.alias, true), generateColumns(keys, opts.onIdentifier, withoutTransform), values, typeof segment.returningIdentifier === "string" ? [segment.returningIdentifier, []] : segment.returningIdentifier ? this.compile(segment.returningIdentifier, withoutTransform, placeholder) : undefined);
            sql += s;
            binds.push.apply(binds, b);
            break;
          }
        case "Custom":
          {
            const [s, b] = opts.onCustom(segment, placeholder, withoutTransform);
            sql += s;
            binds.push.apply(binds, b);
            break;
          }
      }
    }
    const result = [sql, binds];
    if (placeholderOverride !== undefined) {
      return result;
    }
    cache.set(statement, result);
    return result;
  },
  get withoutTransform() {
    const self = Object.create(CompilerProto);
    Object.assign(self, this, {
      disableTransforms: true
    });
    return self;
  }
};
/**
 * Creates a SQLite compiler that uses `?` placeholders and quoted identifiers,
 * optionally transforming identifier names before escaping.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export const makeCompilerSqlite = transform => makeCompiler({
  dialect: "sqlite",
  placeholder(_) {
    return "?";
  },
  onIdentifier: transform ? function (value, withoutTransform) {
    return withoutTransform ? escapeSqlite(value) : escapeSqlite(transform(value));
  } : escapeSqlite,
  onRecordUpdate() {
    return ["", []];
  },
  onCustom() {
    return ["", []];
  }
});
/**
 * Creates an identifier escaping function that wraps names in the given
 * delimiter, doubles delimiter characters, and escapes dots between identifier
 * parts.
 *
 * @stability unstable
 * @category constructors
 * @since 4.0.0
 */
export function defaultEscape(c) {
  const re = new RegExp(c, "g");
  const double = c + c;
  const dot = c + "." + c;
  return function (str) {
    return c + str.replace(re, double).replace(/\./g, dot) + c;
  };
}
/**
 * Classifies a JavaScript value as a SQL primitive kind, treating `undefined`
 * as `null` and defaulting unrecognized objects to `string`.
 *
 * @stability unstable
 * @category converting
 * @since 4.0.0
 */
export const primitiveKind = value => {
  switch (typeof value) {
    case "string":
      return "string";
    case "number":
      return "number";
    case "boolean":
      return "boolean";
    case "bigint":
      return "bigint";
    case "undefined":
      return "null";
  }
  if (value === null) {
    return "null";
  } else if (value instanceof Date) {
    return "Date";
  } else if (value instanceof Uint8Array) {
    return "Uint8Array";
  } else if (value instanceof Int8Array) {
    return "Int8Array";
  }
  return "string";
};
/**
 * Builds value, object, and row-array transformers that rename object keys with
 * the supplied function and optionally recurse into nested object arrays.
 *
 * @stability unstable
 * @category transforming
 * @since 4.0.0
 */
export const defaultTransforms = (transformer, nested = true) => {
  const transformValue = value => {
    if (Array.isArray(value)) {
      if (value.length === 0 || value[0]?.constructor !== Object) {
        return value;
      }
      return array(value);
    } else if (value?.constructor === Object) {
      return transformObject(value);
    }
    return value;
  };
  const transformObject = obj => {
    const newObj = {};
    for (const key of Object.keys(obj)) {
      InternalRecord.assignProperty(newObj, transformer(key), transformValue(obj[key]));
    }
    return newObj;
  };
  const transformArrayNested = rows => {
    const newRows = new Array(rows.length);
    for (let i = 0, len = rows.length; i < len; i++) {
      const row = rows[i];
      if (Array.isArray(row)) {
        newRows[i] = transformArrayNested(row);
      } else if (row === null || typeof row !== "object") {
        newRows[i] = row;
      } else {
        const obj = {};
        for (const [key, value] of Object.entries(row)) {
          InternalRecord.assignProperty(obj, transformer(key), transformValue(value));
        }
        newRows[i] = obj;
      }
    }
    return newRows;
  };
  const transformArray = rows => {
    const newRows = new Array(rows.length);
    for (let i = 0, len = rows.length; i < len; i++) {
      const row = rows[i];
      if (Array.isArray(row)) {
        newRows[i] = transformArray(row);
      } else if (row === null || typeof row !== "object") {
        newRows[i] = row;
      } else {
        const obj = {};
        for (const [key, value] of Object.entries(row)) {
          InternalRecord.assignProperty(obj, transformer(key), value);
        }
        newRows[i] = obj;
      }
    }
    return newRows;
  };
  const array = nested ? transformArrayNested : transformArray;
  return {
    value: transformValue,
    object: transformObject,
    array
  };
};
/**
 * Returns the OpenTelemetry database span target for a client with the given
 * span attributes: `db.namespace`, then `server.address[:server.port]`, or
 * `undefined` when neither is set.
 *
 * @stability unstable
 * @category tracing
 * @since 4.0.1
 */
export const spanTarget = spanAttributes => {
  const namespace = spanAttribute(spanAttributes, "db.namespace");
  if (isNonEmptyString(namespace)) {
    return namespace;
  }
  const address = spanAttribute(spanAttributes, "server.address");
  if (isNonEmptyString(address)) {
    const port = spanAttribute(spanAttributes, "server.port");
    return port === undefined ? address : `${address}:${port}`;
  }
  return undefined;
};
/**
 * Returns the span name for statements run by a client with the given span
 * attributes, following the OpenTelemetry database span conventions: the
 * {@link spanTarget}, then `db.system.name`, falling back to `sql.execute`.
 *
 * @stability unstable
 * @category tracing
 * @since 4.0.1
 */
export const spanName = spanAttributes => {
  const target = spanTarget(spanAttributes);
  if (target !== undefined) {
    return target;
  }
  const system = spanAttribute(spanAttributes, "db.system.name");
  return isNonEmptyString(system) ? system : "sql.execute";
};
// internal
const ATTR_DB_QUERY_TEXT = "db.query.text";
const ATTR_SQL_METHOD = "effect.sql.method";
const ATTR_DB_OPERATION_NAME = "db.operation.name";
const ATTR_DB_OPERATION_BATCH_SIZE = "db.operation.batch.size";
// the last value wins, matching the order the attributes are applied to spans
const spanAttribute = (spanAttributes, key) => {
  for (let i = spanAttributes.length - 1; i >= 0; i--) {
    if (spanAttributes[i][0] === key) {
      return spanAttributes[i][1];
    }
  }
  return undefined;
};
const isNonEmptyString = u => typeof u === "string" && u.length > 0;
const makeUnsafe = (segments, acquirer, compiler, spanAttributes, transformRows, borrower, sql) => {
  const self = Object.create(StatementProto);
  self.segments = segments;
  self.acquirer = acquirer;
  self.compiler = compiler;
  self.spanAttributes = spanAttributes;
  self.transformRows = transformRows;
  self.borrower = borrower;
  self.sql = sql;
  return self;
};
// TODO: figure out why these diagnostics are emitted
const StatementProto = {
  [FragmentTypeId]: FragmentTypeId,
  withConnection(operation, f, withoutTransform = false) {
    return Effect.withFiber(fiber => Effect.useSpan(fiber.getRef(SpanNameGenerator)(this.spanAttributes), {
      kind: "client"
    }, span => this.withConnectionSpan(operation, f, withoutTransform, span)));
  },
  withConnectionSpan(operation, f, withoutTransform, span) {
    return withStatement(this, span, (statement, fiber) => {
      const [sql, params] = statement.compile(withoutTransform);
      for (const [key, value] of this.spanAttributes) {
        span.attribute(key, value);
      }
      span.attribute(ATTR_SQL_METHOD, operation);
      span.attribute(ATTR_DB_QUERY_TEXT, sql);
      return runOnConnection(fiber, span, this.acquirer, this.borrower, connection => f(connection, sql, params));
    });
  },
  get withoutTransform() {
    return this.withConnection("executeWithoutTransform", (connection, sql, params) => connection.execute(sql, params, undefined), true);
  },
  get raw() {
    return this.withConnection("executeRaw", (connection, sql, params) => connection.executeRaw(sql, params), true);
  },
  get stream() {
    const self = this;
    return Stream.unwrap(Effect.flatMap(Effect.withFiber(fiber => Effect.makeSpanScoped(fiber.getRef(SpanNameGenerator)(self.spanAttributes), {
      kind: "client"
    })), span => withStatement(self, span, (statement, fiber) => {
      const [sql, params] = statement.compile();
      for (const [key, value] of self.spanAttributes) {
        span.attribute(key, value);
      }
      span.attribute(ATTR_SQL_METHOD, "executeStream");
      span.attribute(ATTR_DB_QUERY_TEXT, sql);
      const propagate = fiber.cache.tracerEnabled && fiber.getRef(SpanPropagationEnabled);
      const clock = propagate ? waitClock(fiber) : undefined;
      const acquire = Effect.map(self.acquirer, connection => {
        if (clock !== undefined) recordConnectionWait(span, clock);
        return connection.executeStream(sql, params, self.transformRows);
      });
      return propagate ? Effect.succeed(Stream.provideService(Stream.unwrap(acquire), Tracer.ParentSpan, span)) : acquire;
    })));
  },
  get values() {
    return this.withConnection("executeValues", (connection, sql, params) => connection.executeValues(sql, params));
  },
  get valuesUnprepared() {
    return this.withConnection("executeValuesUnprepared", (connection, sql, params) => connection.executeValuesUnprepared(sql, params));
  },
  get unprepared() {
    const self = this;
    return self.withConnection("executeUnprepared", (connection, sql, params) => connection.executeUnprepared(sql, params, self.transformRows));
  },
  ... /*#__PURE__*/Effectable.Prototype({
    label: "Statement",
    evaluate(fiber) {
      const span = internalEffect.makeSpanUnsafe(fiber, fiber.getRef(SpanNameGenerator)(this.spanAttributes), {
        kind: "client"
      });
      const clock = fiber.getRef(Clock);
      const timingEnabled = fiber.getRef(TracerTimingEnabled);
      return Effect.onExit(this.withConnectionSpan("execute", (connection, sql, params) => connection.execute(sql, params, this.transformRows), false, span), exit => internalEffect.endSpan(span, exit, clock, timingEnabled));
    }
  }),
  compile(withoutTransform) {
    return this.compiler.compile(this, withoutTransform ?? false);
  },
  toJSON() {
    const [sql, params] = this.compile();
    return {
      _id: "Statement",
      segments: this.segments,
      sql,
      params
    };
  }
};
/**
 * Runs `f` on a connection from the borrower, or one acquired for the call.
 * With span propagation on, the connection wait is recorded on `span` and
 * driver spans are parented under it.
 */
const runOnConnection = (fiber, span, acquirer, borrower, f) => {
  const propagate = fiber.cache.tracerEnabled && fiber.getRef(SpanPropagationEnabled);
  // Measured from the span's start, so the wait also covers compiling the
  // statement and any `CurrentTransformer` run first.
  const clock = propagate ? waitClock(fiber) : undefined;
  const run = clock === undefined ? f : connection => Effect.suspend(() => {
    recordConnectionWait(span, clock);
    return f(connection);
  });
  const execute = borrower === undefined ? Effect.scoped(Effect.flatMap(acquirer, run)) : borrower(run);
  return propagate ? Effect.provideService(execute, Tracer.ParentSpan, span) : execute;
};
const applyTransformer = (self, transform, fiber, span) => transform(self, self.sql ?? make(self.acquirer, self.compiler, self.spanAttributes, self.transformRows, self.borrower), fiber, span);
const withStatement = (self, span, f) => Effect.withFiber(fiber => {
  const transform = fiber.getRef(CurrentTransformer);
  if (transform === undefined) {
    return f(self, fiber);
  }
  return Effect.flatMap(applyTransformer(self, transform, fiber, span), statement => f(statement, fiber));
});
/**
 * Backs `SqlClient.batch`: runs the statements on one connection under one
 * span, with each statement's compiler and row transform and the current
 * transformer.
 *
 * @internal
 */
export const executeBatch = (statements, acquirer, borrower, spanAttributes) => {
  if (statements.length === 0) return Effect.succeed([]);
  // OpenTelemetry names multi-statement batches `BATCH <target>`.
  const isBatch = statements.length > 1;
  const target = spanTarget(spanAttributes);
  const name = !isBatch ? spanName(spanAttributes) : target === undefined ? "BATCH" : `BATCH ${target}`;
  return Effect.useSpan(name, {
    kind: "client"
  }, span => Effect.withFiber(fiber => {
    const transform = fiber.getRef(CurrentTransformer);
    const impls = statements;
    const resolved = transform === undefined ? Effect.succeed(impls) : Effect.forEach(impls, statement => applyTransformer(statement, transform, fiber, span));
    return Effect.flatMap(resolved, statements => {
      const compiled = statements.map(statement => statement.compile());
      for (const [key, value] of spanAttributes) {
        span.attribute(key, value);
      }
      span.attribute(ATTR_SQL_METHOD, "executeBatch");
      if (isBatch) {
        span.attribute(ATTR_DB_OPERATION_NAME, "BATCH");
        span.attribute(ATTR_DB_OPERATION_BATCH_SIZE, statements.length);
      }
      span.attribute(ATTR_DB_QUERY_TEXT, compiled.map(([sql]) => sql).join("; "));
      return runOnConnection(fiber, span, acquirer, borrower, connection => connection.executeBatch === undefined ? Effect.forEach(compiled, ([sql, params], index) => connection.execute(sql, params, statements[index].transformRows)) : Effect.map(connection.executeBatch(compiled), results => results.map((rows, index) => {
        const transformRows = statements[index].transformRows;
        return transformRows === undefined ? rows : transformRows(rows);
      })));
    });
  }));
};
const isSegment = u => hasProperty(u, SegmentTypeId);
function convertLiteralOrFragment(clause) {
  if (typeof clause === "string") {
    return [literal(clause)];
  }
  return clause.segments;
}
const makePlaceholdersArray = evaluate => values => {
  if (values.length === 0) {
    return "";
  }
  let result = evaluate(values[0]);
  for (let i = 1; i < values.length; i++) {
    result += `,${evaluate(values[i])}`;
  }
  return result;
};
const generateColumns = (keys, escape, withoutTransform) => {
  if (keys.length === 0) {
    return "()";
  }
  let str = `(${escape(keys[0], withoutTransform)}`;
  for (let i = 1; i < keys.length; i++) {
    str += `,${escape(keys[i], withoutTransform)}`;
  }
  return str + ")";
};
const extractPrimitive = (value, onCustom, placeholder, withoutTransform) => {
  if (value === undefined) {
    return null;
  } else if (isFragment(value)) {
    const head = value.segments[0];
    if (head._tag === "Custom") {
      const compiled = onCustom(head, placeholder, withoutTransform);
      return compiled[1][0] ?? null;
    } else if (head._tag === "Parameter") {
      return head.value;
    }
    return null;
  }
  return value;
};
const escapeSqlite = /*#__PURE__*/defaultEscape("\"");
function in_() {
  if (arguments.length === 1) {
    return arrayHelper(arguments[0]);
  }
  const column = arguments[0];
  const values = arguments[1];
  return values.length === 0 ? neverFragment : fragment([identifier(column), literal(" IN "), arrayHelper(values)]);
}
const neverFragment = /*#__PURE__*/fragment([/*#__PURE__*/literal("1=0")]);
const emptyInKeyword = /\b(NOT\s+)?IN\s*$/i;
const isInLineComment = (sql, index) => sql.lastIndexOf("--", index) > sql.lastIndexOf("\n", index);
//# sourceMappingURL=Statement.js.map