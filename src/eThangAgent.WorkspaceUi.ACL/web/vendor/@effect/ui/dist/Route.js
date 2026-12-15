/**
 * Route definitions: a flat union of routes, each a path template with
 * `params` and `search` Schemas, plus a parser and a printer that agree.
 *
 * A route union is a `Schema.TaggedUnion`, so a route value such as
 * `{ _tag: "Person", params: { id: 1 }, search: {} }` can be a root's props and
 * a page's props. Parsing decodes path and search strings through each route's
 * Schemas with `Schema.toCodecStringTree`, so `params: { id: Schema.Number }`
 * works directly, and printing encodes through the same Schemas.
 *
 * **Matching**
 *
 * - A template has literal segments, `:name` params and an optional trailing
 *   `*`, which captures the rest of the path as the `"*"` param.
 * - A literal segment beats a param and a param beats a rest, whatever the
 *   declaration order. Between equal templates, the first declared wins.
 * - If a path param fails to decode, matching falls through to the next
 *   route, so `/people/:id` with a Number and `/people/:slug` with a String
 *   can coexist. If a required search field fails to decode, the URL is a 404:
 *   the result is the catch-all `"/*"` route, with no fall-through.
 * - A trailing slash is stripped, a printed path never has one, and matching
 *   is case-sensitive.
 * - Redirects take part in the ranking like routes, and `parse` resolves
 *   them, so the server and the client agree.
 *
 * **Search**
 *
 * - A search field that decodes when its key is absent, such as
 *   `Schema.optional(Schema.String)` or a field with
 *   `Schema.withDecodingDefaultKey`, is treated as absent when its value
 *   fails to decode or its key is repeated. `resolve` names such keys in
 *   `invalid`, and the Router replaces the URL with one without them.
 * - A lone value decodes into an array field, so `?tag=x` is `["x"]`.
 * - A field with a decoding default holds it when its key is absent, `make`
 *   fills it in, and `print` leaves out a param equal to it.
 * - `print` encodes search like `URLSearchParams` and GET forms: a space is
 *   `+`, a literal plus is `%2B`. Parsing accepts both `+` and `%20` as spaces.
 *
 * **Base path**
 *
 * Templates are relative to the union's base path, which a Router Layer sets
 * at startup. `parse` only accepts URLs under the base and `print` adds it
 * back, so printed links are always absolute. A trailing slash on the base is
 * kept for Home only: under `"/docs/"` Home prints as `"/docs/"`, and under
 * `"/en"` as `"/en"`. A relative or full-URL base, such as Vite's `"./"`,
 * keeps the routes at the root. The base `"#"` puts the URL in the fragment,
 * as `"#/people/1"`, for static hosting.
 *
 * **Example** (A route table)
 *
 * ```ts import.meta.vitest
 * import { Option, Schema } from "effect"
 * import { Route } from "@effect/ui"
 *
 * const AppRoute = Route.union(
 *   {
 *     Home: Route.make("/"),
 *     Person: Route.make("/people/:id", {
 *       params: { id: Schema.Number },
 *       search: { tab: Schema.optional(Schema.String) }
 *     }),
 *     NotFound: Route.make("/*")
 *   },
 *   Route.redirect("/old/:id", (params) => ({ _tag: "Person", params: { id: Number(params.id) }, search: {} }))
 * )
 *
 * Option.getOrThrow(AppRoute.parse("/people/1?tab=posts")).search // => { tab: "posts" }
 * AppRoute.Person.href({ params: { id: 2 } }) // => "/people/2"
 * Option.getOrThrow(AppRoute.parse("/old/3")).params // => { id: 3 }
 * Option.getOrThrow(AppRoute.parse("/nope"))._tag // => "NotFound"
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Effect from "effect/Effect";
import * as Option from "effect/Option";
import * as Schema from "effect/Schema";
import { setters } from "./internal/base.js";
import { decodeComponent, decodeSearchComponent, encodeSearchComponent } from "./internal/url.js";
/**
 * Marks a route definition.
 *
 * @stability experimental
 * @category type IDs
 * @since 0.1.0
 */
export const TypeId = "~@effect/ui/Route";
const parseTemplate = path => {
  if (!path.startsWith("/")) {
    throw new Error(`Route template "${path}" must start with "/"`);
  }
  const parts = path === "/" ? [] : path.replace(/\/$/, "").slice(1).split("/");
  return parts.map((part, index) => {
    if (part === "*") {
      if (index !== parts.length - 1) {
        throw new Error(`Route template "${path}": "*" must be the last segment`);
      }
      return {
        _tag: "Rest"
      };
    }
    if (part.startsWith(":")) {
      if (part.length === 1) {
        throw new Error(`Route template "${path}": a param needs a name`);
      }
      return {
        _tag: "Param",
        name: part.slice(1)
      };
    }
    return {
      _tag: "Static",
      value: part
    };
  });
};
/**
 * Defines a route from a path template and the Schemas of its params and
 * search.
 *
 * **Details**
 *
 * Every `:name` in the template must have a Schema in `params`, which is a
 * compile error otherwise. A trailing `*` captures the rest of the path, as
 * the `"*"` param. Params and search decode from URL strings through
 * `Schema.toCodecStringTree`, so a `Schema.Number` param parses `"42"`. A
 * search field that is neither optional nor defaulted makes the route a 404
 * when it's missing or fails to decode.
 *
 * Give a search field a default with the Schema API, as
 * `Schema.Number.pipe(Schema.withDecodingDefaultKey(Effect.succeed(1)))`:
 * its type is then `number`, an absent or invalid param decodes to the
 * default, `print` leaves the param out while it holds the default, and the
 * union's `make` fills it in.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (path, ...[options]) => {
  const params = options?.params ?? {};
  for (const segment of parseTemplate(path)) {
    if (segment._tag === "Param" && !(segment.name in params)) {
      throw new Error(`Route "${path}" has no Schema for its :${segment.name} param`);
    }
  }
  return {
    [TypeId]: TypeId,
    path,
    params,
    search: options?.search ?? {}
  };
};
/**
 * A redirect for a route union: a template whose raw string params and search
 * map to a route value.
 *
 * **Details**
 *
 * A redirect is ranked with the routes, and `parse` returns the route it
 * maps to. `resolve` reports it as `redirected`, which the server answers
 * with a 301.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const redirect = (path, to) => {
  parseTemplate(path);
  return {
    _tag: "Redirect",
    path,
    to: to
  };
};
const parseSearch = input => {
  // No prototype, so keys such as `constructor` or `__proto__` are plain search keys.
  const search = Object.create(null);
  if (input === "") return search;
  for (const pair of input.split("&")) {
    if (pair === "") continue;
    const at = pair.indexOf("=");
    const key = decodeSearchComponent(at < 0 ? pair : pair.slice(0, at));
    const value = decodeSearchComponent(at < 0 ? "" : pair.slice(at + 1));
    if (key === undefined || value === undefined) return undefined;
    const found = Object.hasOwn(search, key) ? search[key] : undefined;
    search[key] = found === undefined ? value : typeof found === "string" ? [found, value] : [...found, value];
  }
  return search;
};
const printSearch = search => {
  if (typeof search !== "object" || search === null) return "";
  const parts = [];
  for (const [key, value] of Object.entries(search)) {
    for (const item of Array.isArray(value) ? value : [value]) {
      if (typeof item === "string") {
        parts.push(`${encodeSearchComponent(key)}=${encodeSearchComponent(item)}`);
      }
    }
  }
  return parts.length === 0 ? "" : `?${parts.join("&")}`;
};
const normaliseBase = base => {
  if (/^(\/?$|\.|\/\/|[a-z][\w+.-]*:)/i.test(base)) return "";
  if (base.startsWith("#")) return "#";
  return base.startsWith("/") ? base : `/${base}`;
};
const prefixOf = base => base.endsWith("/") ? base.slice(0, -1) : base;
const rankOf = segments => segments.map(segment => segment._tag === "Static" ? 0 : segment._tag === "Param" ? 1 : 2);
const compareRank = (a, b) => {
  const length = Math.max(a.rank.length, b.rank.length);
  for (let index = 0; index < length; index++) {
    const x = a.rank[index] ?? -1;
    const y = b.rank[index] ?? -1;
    if (x !== y) return x - y;
  }
  return a.order - b.order;
};
const matchShape = (segments, input) => {
  const params = {};
  for (let index = 0; index < segments.length; index++) {
    const segment = segments[index];
    if (segment._tag === "Rest") {
      params["*"] = input.slice(index).join("/");
      return params;
    }
    const part = input[index];
    if (part === undefined) return undefined;
    if (segment._tag === "Static") {
      if (part !== segment.value) return undefined;
    } else {
      if (part === "") return undefined;
      params[segment.name] = part;
    }
  }
  return input.length === segments.length ? params : undefined;
};
/** Whether the codec decodes `{}`, and what to. */
const decodeAbsent = codec => Schema.decodeUnknownOption(codec)({});
/** Gives a field with a decoding default that default as its constructor default too, so `make` fills it in. */
const makeField = (key, field) => {
  if (field.ast.context?.constructorDefault !== undefined) return field;
  const absent = decodeAbsent(Schema.Struct({
    [key]: field
  }));
  if (Option.isNone(absent) || !Object.hasOwn(absent.value, key)) return field;
  const value = absent.value[key];
  return field.pipe(Schema.withConstructorDefault(Effect.succeed(value)));
};
const fieldsSchema = fields => {
  const struct = Schema.Struct(Object.fromEntries(Object.entries(fields).map(([key, field]) => [key, makeField(key, field)])));
  const empty = struct.makeOption({});
  return Option.isSome(empty) ? struct.pipe(Schema.withConstructorDefault(Effect.succeed(empty.value))) : struct;
};
const paramFieldsOf = route => route.path.endsWith("*") ? {
  ...route.params,
  "*": Schema.String
} : route.params;
const searchFieldOf = (key, field) => {
  const codec = Schema.toCodecStringTree(Schema.Struct({
    [key]: field
  }));
  // The default as it is now, once: `print` leaves out a param equal to this one.
  const absent = decodeAbsent(codec);
  let omit = undefined;
  if (Option.isSome(absent) && Object.hasOwn(absent.value, key)) {
    try {
      omit = Schema.encodeUnknownSync(codec)(absent.value)[key];
    } catch {
      // A default that doesn't encode is always printed.
    }
  }
  return {
    key,
    decode: Schema.decodeUnknownOption(codec),
    omit
  };
};
const sameEncoded = (a, b) => a === b || Array.isArray(a) && Array.isArray(b) && a.length === b.length && a.every((item, index) => item === b[index]);
/**
 * Decodes the declared fields one by one: each from its raw value, or from a lone value wrapped
 * for an array field. A value that fails, or a repeated key on a single-valued field, is treated
 * as absent when the field is optional or defaulted, and makes the URL a 404 otherwise. Absence is
 * decoded for each URL, since a default is an Effect.
 */
const decodeSearch = (fields, search) => {
  const entries = [];
  const invalid = [];
  for (const field of fields) {
    const raw = Object.hasOwn(search, field.key) ? search[field.key] : undefined;
    let decoded = field.decode(raw === undefined ? {} : {
      [field.key]: raw
    });
    if (Option.isNone(decoded) && typeof raw === "string") {
      decoded = field.decode({
        [field.key]: [raw]
      });
    }
    if (Option.isNone(decoded) && raw !== undefined) {
      decoded = field.decode({});
      invalid.push(field.key);
    }
    if (Option.isNone(decoded)) return Option.none();
    entries.push(...Object.entries(decoded.value));
  }
  return Option.some({
    value: Object.fromEntries(entries),
    invalid
  });
};
const printerOf = (printers, route) => {
  const printer = printers[route._tag];
  if (printer === undefined) throw new Error(`No route for ${route._tag}`);
  return printer;
};
const build = (routes, redirects, baseRef,
// Subsets share this setter so scoped base changes use the same identity.
setBase = base => {
  baseRef.value = normaliseBase(base);
}) => {
  const cases = {};
  const entries = [];
  const pathPrinters = {};
  const searchPrinters = {};
  let notFound;
  let order = 0;
  for (const [tag, route] of Object.entries(routes)) {
    const paramFields = paramFieldsOf(route);
    cases[tag] = {
      params: fieldsSchema(paramFields),
      search: fieldsSchema(route.search)
    };
    const segments = parseTemplate(route.path);
    if (route.path === "/*" && notFound === undefined) notFound = tag;
    const paramsCodec = Schema.toCodecStringTree(Schema.Struct(paramFields));
    const searchCodec = Schema.toCodecStringTree(Schema.Struct(route.search));
    const searchFields = Object.entries(route.search).map(([key, field]) => searchFieldOf(key, field));
    entries.push({
      segments,
      rank: rankOf(segments),
      order: order++,
      route: {
        tag,
        decodeParams: Schema.decodeUnknownOption(paramsCodec),
        decodeSearch: search => decodeSearch(searchFields, search)
      },
      redirect: undefined
    });
    const encodeParams = Schema.encodeUnknownSync(paramsCodec);
    const encodeSearch = Schema.encodeUnknownSync(searchCodec);
    pathPrinters[tag] = value => {
      const params = encodeParams(value.params ?? {});
      const path = segments.map(segment => segment._tag === "Static" ? segment.value : segment._tag === "Param" ? encodeURIComponent(params[segment.name]) : (params["*"] ?? "").split("/").map(encodeURIComponent).join("/")).filter((part, index, all) => !(part === "" && index === all.length - 1 && index > 0)).join("/");
      const base = baseRef.value;
      if (base === "#") return `#/${path}`;
      if (path === "") return base || "/";
      return `${prefixOf(base)}/${path}`.replace(/\/$/, "");
    };
    searchPrinters[tag] = value => {
      const encoded = encodeSearch(value.search ?? {});
      for (const field of searchFields) {
        if (field.omit !== undefined && sameEncoded(encoded[field.key], field.omit)) delete encoded[field.key];
      }
      return printSearch(encoded);
    };
  }
  for (const redirect of redirects) {
    const segments = parseTemplate(redirect.path);
    entries.push({
      segments,
      rank: rankOf(segments),
      order: order++,
      route: undefined,
      redirect
    });
  }
  entries.sort(compareRank);
  const union = Schema.TaggedUnion(cases);
  const resolve = href => {
    // With the `#` base, the URL lives in the fragment.
    const inFragment = baseRef.value === "#";
    if (inFragment && !href.startsWith("#")) return Option.none();
    const url = inFragment ? href.slice(1) : href;
    const hashAt = url.indexOf("#");
    const withoutHash = hashAt < 0 ? url : url.slice(0, hashAt);
    const searchAt = withoutHash.indexOf("?");
    let path = searchAt < 0 ? withoutHash : withoutHash.slice(0, searchAt);
    const searchString = searchAt < 0 ? "" : withoutHash.slice(searchAt + 1);
    const base = inFragment ? "" : baseRef.value;
    const prefix = prefixOf(base);
    // Home must match the base's trailing slash to avoid a redirect.
    let atBase = true;
    if (prefix !== "") {
      if (path !== prefix && !path.startsWith(`${prefix}/`)) {
        return Option.none();
      }
      atBase = path === base;
      path = path.slice(prefix.length);
    }
    if (!path.startsWith("/")) path = `/${path}`;
    const trimmed = path.length > 1 && path.endsWith("/") ? path.replace(/\/+$/, "") || "/" : path;
    const input = [];
    if (trimmed !== "/") {
      for (const part of trimmed.slice(1).split("/")) {
        const decoded = decodeComponent(part);
        if (decoded === undefined) return Option.none();
        input.push(decoded);
      }
    }
    const search = parseSearch(searchString);
    const fallback = () => notFound === undefined ? Option.none() : Option.some({
      route: union.make({
        _tag: notFound,
        params: {
          "*": input.join("/")
        },
        search: {}
      }),
      redirected: false,
      notFound: true,
      invalid: []
    });
    if (search === undefined) return fallback();
    for (const entry of entries) {
      const raw = matchShape(entry.segments, input);
      if (raw === undefined) continue;
      if (entry.redirect !== undefined) {
        const route = entry.redirect.to(raw, search);
        return Option.some({
          route,
          redirected: true,
          notFound: route._tag === notFound,
          invalid: []
        });
      }
      const route = entry.route;
      const params = route.decodeParams(raw);
      if (Option.isNone(params)) continue;
      const decodedSearch = route.decodeSearch(search);
      if (Option.isNone(decodedSearch)) return fallback();
      return Option.some({
        route: {
          _tag: route.tag,
          params: params.value,
          search: decodedSearch.value.value
        },
        redirected: trimmed !== path || trimmed === "/" && !atBase,
        notFound: route.tag === notFound,
        invalid: decodedSearch.value.invalid
      });
    }
    return Option.none();
  };
  const result = Object.assign(union, {
    routes,
    catchAll: notFound,
    resolve,
    parse: url => Option.map(resolve(url), resolved => resolved.route),
    print: route => printerOf(pathPrinters, route)(route) + searchPrinters[route._tag](route),
    printPath: route => printerOf(pathPrinters, route)(route),
    subset: tags => build(Object.fromEntries(tags.map(tag => [tag, routes[tag]])), [], baseRef, setBase),
    base: () => baseRef.value,
    setBase
  });
  for (const tag of Object.keys(routes)) {
    if (tag in result || tag === "then") {
      throw new Error(`Route tag "${tag}" is reserved`);
    }
    const make = union.cases[tag].make;
    const constructor = args => make(args ?? {});
    constructor.href = args => result.print(constructor(args));
    result[tag] = constructor;
  }
  return result;
};
/**
 * Builds a route union from routes by tag, and redirects.
 *
 * **Details**
 *
 * The result is a `Schema.TaggedUnion` whose values are
 * `{ _tag, params, search }`, with `make`, `match`, `guards` and `isAnyOf`,
 * plus `parse`, `resolve`, `print`, `printPath`, `subset` and `catchAll`,
 * and one constructor per route: `AppRoute.Home()`,
 * `AppRoute.Person({ params: { id: 1 } })`. A constructor is `make` with the
 * tag filled in, and `make` stays for a tag held in a variable. Both fill in
 * `params` and `search` when no field needs a value, and a field's decoding
 * default when it's left out. Each constructor also has `href`, which takes the
 * same argument and prints a link: `AppRoute.Person.href({ params: { id: 1 }
 * })`. `Router.navigable` wraps the union to add `push` and `replace`.
 *
 * Declare a catch-all `"/*"` route, conventionally `NotFound`, whose tag is
 * `catchAll`: it ranks last, and a required search field that fails to
 * decode resolves to it, so `parse` returns a route for every URL under the
 * base and the Model never holds an `Option`. Without one, `parse` returns
 * `Option.none()` for such URLs and `catchAll` is `undefined`.
 *
 * **Gotchas**
 *
 * - A tag in {@link Union.ReservedTag} (`parse`, `print`, `make`, `match`,
 *   `name`, `Type`, ...) is a type error, and throws when the union is built
 *   if it names a member the union has at runtime.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const union = (routes, ...redirects) => {
  const union = build(routes, redirects, {
    value: ""
  });
  setters.add(union.setBase);
  return union;
};
//# sourceMappingURL=Route.js.map