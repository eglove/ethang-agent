/**
 * The HTML vocabulary's head: meta and link tags, JSON-LD blocks, and the
 * `lang`, `dir`, `class` and `data-*` attributes of `<html>` and
 * `<body>`, on top of the host-neutral `Head.title` and
 * `Head.titleTemplate`.
 *
 * A component on `Html` returns these entries from its `head` option, next to
 * `Head`'s. Importing this module registers `merge` as `Html`'s fold and
 * installs the document head sync, so the runtime folds the placed tree into
 * one `HtmlHead`, which the browser host diffs against the document and the
 * server prints. An app that never imports `HtmlHead` folds and syncs only
 * the title and doesn't carry this module.
 *
 * **Merge rules**
 *
 * - A node's value is its own entries followed by its children's values, so
 *   a descendant overrides its ancestors. Children are taken in the order of
 *   their paths, never in document order. The node's `reduce` entries
 *   then map the value, in written order.
 * - The title, `lang`, `dir` and `<link rel="canonical">` each have one entry.
 *   A meta tag is identified by its `key`, else its `name` or `property`; a
 *   link by its `key`, else `rel` plus `href`; a JSON-LD block by its `key`,
 *   else its canonical form. `data-*` attributes have one entry per name.
 * - Siblings that set one of these to the same value pass it up once. When
 *   they set different values it's left unset, and reported as a
 *   `Head.Conflict` unless a `reduce` above them sets it.
 * - `class` tokens are unioned in the order they were first contributed.
 * - Titles follow `Head`'s template rule.
 *
 * **Example** (A layout template and a page)
 *
 * ```ts import.meta.vitest
 * import { Head } from "@effect/ui"
 * import { HtmlHead } from "@effect/ui/html"
 *
 * const head = HtmlHead.merge({
 *   entries: [Head.titleTemplate((title) => `${title} · App`), HtmlHead.lang("en")],
 *   children: [{
 *     entries: [Head.title("Ada"), HtmlHead.meta({ name: "description", content: "Ada's page" })],
 *     children: []
 *   }]
 * })
 *
 * head.title // => "Ada · App"
 * head.html.lang // => "en"
 * head.meta.map((meta) => meta.content) // => ["Ada's page"]
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Head from "../Head.js";
import * as headFold from "../internal/headFold.js";
import * as heads from "../internal/heads.js";
import * as documentHead from "./internal/documentHead.js";
import * as headSync from "./internal/head.js";
import * as headAttributes from "./internal/headAttributes.js";
/**
 * The marker attribute on every head tag the framework writes.
 *
 * @stability experimental
 * @category constants
 * @since 0.1.0
 */
export const marker = headAttributes.marker;
/**
 * Adds a `<meta>` tag, named by `name` or by `property`.
 *
 * **Details**
 *
 * Its identity is `key`, else the `name` or `property`. `http-equiv` meta tags
 * and `<meta charset>` belong to the shell and aren't entries.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const meta = options => ({
  _tag: "Meta",
  name: "name" in options ? options.name : undefined,
  property: "property" in options ? options.property : undefined,
  content: options.content,
  key: options.key
});
/**
 * Adds a `<link>` tag.
 *
 * **Details**
 *
 * `rel="canonical"` has one entry. Other links are identified by `key`,
 * else by `rel` plus `href`.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const link = options => {
  const {
    key,
    ...attributes
  } = options;
  return {
    _tag: "Link",
    attributes,
    key
  };
};
/**
 * Sets the `lang` attribute of `<html>`.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const lang = code => ({
  _tag: "Lang",
  code
});
/**
 * Sets the `dir` attribute of `<html>`.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const dir = dir => ({
  _tag: "Dir",
  dir
});
/**
 * Adds a JSON-LD block.
 *
 * **Details**
 *
 * The value is an object, never a top-level array: use `@graph` for several
 * nodes. It's identified by `key`, else by its canonical form, and the host
 * rewrites a block only when its canonical form changes.
 *
 * The type rejects functions, dates, bigints and symbols one level deep. When
 * the entry is built, deeper levels are checked too: an object whose prototype
 * isn't `Object.prototype` or `null` (a `Date`, `Map`, `Option` or class
 * instance), or an array holding `NaN`, `Infinity` or `undefined`, throws an
 * error naming its JSON path. In a `head` option that fails the instance.
 * The check runs in every build, not only in development: `effect` has no
 * development switch, and it shares the walk the canonical serialisation
 * makes anyway.
 *
 * **Example** (Describing a person)
 *
 * ```ts import.meta.vitest
 * import { HtmlHead } from "@effect/ui/html"
 *
 * const entry = HtmlHead.jsonLd({ "@context": "https://schema.org", "@type": "Person", name: "Ada <Lovelace>" })
 *
 * entry.json // => '{"@context":"https://schema.org","@type":"Person","name":"Ada \\u003cLovelace>"}'
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const jsonLd = (value, options) => {
  if (Array.isArray(value)) {
    throw new Error("HtmlHead.jsonLd takes an object, not an array. Use @graph for several nodes.");
  }
  return {
    _tag: "JsonLd",
    value,
    json: canonicalJson(value),
    key: options?.key
  };
};
const splitTokens = tokens => (typeof tokens === "string" ? [tokens] : tokens).flatMap(token => token.split(/[\t\n\f\r ]+/)).filter(t => t !== "");
/**
 * Adds class tokens to `<html>`. Strings are split on ASCII whitespace.
 *
 * **Details**
 *
 * A token becomes the framework's once any entry contributes it, and the
 * browser host removes it once no entry does, even if it was in the shell.
 * Tokens no entry ever contributed are never touched.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const htmlClass = tokens => ({
  _tag: "HtmlClass",
  tokens: splitTokens(tokens)
});
/**
 * Adds class tokens to `<body>`. Strings are split on ASCII whitespace.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const bodyClass = tokens => ({
  _tag: "BodyClass",
  tokens: splitTokens(tokens)
});
const checkDataName = name => {
  if (name === marker) {
    throw new Error(`${marker} is the framework's marker and can't be set from head`);
  }
};
/**
 * Sets a `data-*` attribute of `<html>`. `""` means present and empty.
 *
 * **Details**
 *
 * When the last entry for a name goes away, the browser host removes the
 * attribute, or restores the value the shell had.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const htmlData = (name, value) => {
  checkDataName(name);
  return {
    _tag: "HtmlData",
    name: name,
    value
  };
};
/**
 * Sets a `data-*` attribute of `<body>`. `""` means present and empty.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const bodyData = (name, value) => {
  checkDataName(name);
  return {
    _tag: "BodyData",
    name: name,
    value
  };
};
// ---------------------------------------------------------------------------
// JSON-LD
// ---------------------------------------------------------------------------
const pathOf = (path, key) => typeof key === "number" ? `${path}[${key}]` : /^[A-Za-z_$][\w$]*$/.test(key) ? `${path}.${key}` : `${path}[${JSON.stringify(key)}]`;
const canonical = (value, path) => {
  if (value === null || typeof value === "string" || typeof value === "boolean") return value;
  if (typeof value === "number") return value;
  if (Array.isArray(value)) {
    return value.map((item, index) => {
      if (item === undefined || typeof item === "number" && !Number.isFinite(item)) {
        throw new Error(`HtmlHead.jsonLd: ${pathOf(path, index)} is ${String(item)}, which JSON can't hold`);
      }
      return canonical(item, pathOf(path, index));
    });
  }
  if (typeof value === "object") {
    const proto = Object.getPrototypeOf(value);
    if (proto !== Object.prototype && proto !== null) {
      const name = proto?.constructor?.name;
      throw new Error(`HtmlHead.jsonLd: ${path} is a${name === undefined ? "n object" : ` ${name}`}, not a plain object`);
    }
    const out = {};
    for (const key of Object.keys(value).sort()) {
      const item = value[key];
      if (item === undefined) continue;
      out[key] = canonical(item, pathOf(path, key));
    }
    return out;
  }
  throw new Error(`HtmlHead.jsonLd: ${path} is a ${typeof value}, which JSON can't hold`);
};
/**
 * The canonical JSON of a value: keys sorted recursively, undefined
 * properties dropped and `<` escaped as `\u003c`.
 *
 * @stability experimental
 * @category utils
 * @since 0.1.0
 */
export const canonicalJson = value => JSON.stringify(canonical(value, "$")).replaceAll("<", "\\u003c");
/**
 * Maps the folded head of the instance and everything its view placed, such
 * as deriving `og:title` from the title that won.
 *
 * **Details**
 *
 * It runs with the node's other reduce entries, `Head.reduce`'s included,
 * in written order, after its own entries and its children's values are
 * merged. `Head.merge` ignores it.
 *
 * **Example** (Deriving og:title)
 *
 * ```ts import.meta.vitest
 * import { Head } from "@effect/ui"
 * import { HtmlHead } from "@effect/ui/html"
 *
 * const ogTitle = HtmlHead.reduce((below) => ({
 *   ...below,
 *   meta: [...below.meta, HtmlHead.meta({ property: "og:title", content: below.title ?? "App" })]
 * }))
 *
 * const head = HtmlHead.merge({
 *   entries: [Head.titleTemplate((title) => `${title} · App`), ogTitle],
 *   children: [{ entries: [Head.title("Ada")], children: [] }]
 * })
 *
 * head.meta.map((meta) => meta.content) // => ["Ada · App"]
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const reduce = apply => ({
  _tag: "HtmlHeadReduce",
  apply
});
/**
 * The head with no entries.
 *
 * @stability experimental
 * @category constants
 * @since 0.1.0
 */
export const empty = headAttributes.empty;
/**
 * The identity of a meta, link or JSON-LD entry: two entries with the same
 * identity are the same entry. In one node's entries the later one wins.
 *
 * @stability experimental
 * @category utils
 * @since 0.1.0
 */
export const identity = entry => {
  switch (entry._tag) {
    case "Meta":
      return entry.key !== undefined ? `meta key:${entry.key}` : entry.name !== undefined ? `meta name:${entry.name}` : `meta property:${entry.property}`;
    case "Link":
      {
        const normalized = new Map(headAttributes.normalize(attributes(entry)));
        return normalized.get("rel") === "canonical" ? "link canonical" : entry.key !== undefined ? `link key:${entry.key}` : `link ${normalized.get("rel")} ${normalized.get("href")}`;
      }
    case "JsonLd":
      return entry.key !== undefined ? `jsonld key:${entry.key}` : `jsonld ${entry.json}`;
  }
};
/**
 * The attributes of a meta or link tag, in a stable order, without the
 * marker.
 *
 * @stability experimental
 * @category utils
 * @since 0.1.0
 */
export const attributes = headAttributes.attributes;
const linkSignature = entry => headAttributes.normalize(attributes(entry)).map(pair => JSON.stringify(pair)).sort().join();
const dataSlot = (element, name) => `${element} ${name}`;
const slotsOf = head => {
  const out = new Map();
  if (head.title !== undefined) out.set("title", head.title);
  if (head.html.lang !== undefined) out.set("lang", head.html.lang);
  if (head.html.dir !== undefined) out.set("dir", head.html.dir);
  for (const entry of head.meta) {
    out.set(identity(entry), entry.key === undefined ? entry.content : JSON.stringify(attributes(entry)));
  }
  for (const entry of head.links) out.set(identity(entry), linkSignature(entry));
  for (const entry of head.jsonLd) out.set(identity(entry), entry.json);
  for (const name in head.html.data) {
    out.set(dataSlot("html", name), head.html.data[name]);
  }
  for (const name in head.body.data) {
    out.set(dataSlot("body", name), head.body.data[name]);
  }
  return out;
};
const combine = (node, children, conflicted) => {
  const meta = new Map();
  const links = new Map();
  const json = new Map();
  let lang;
  let dirValue;
  const htmlClasses = new Set();
  const bodyClasses = new Set();
  const htmlDataMap = new Map();
  const bodyDataMap = new Map();
  for (const entry of node.entries) {
    switch (entry._tag) {
      case "Meta":
        meta.set(identity(entry), entry);
        break;
      case "Link":
        links.set(identity(entry), entry);
        break;
      case "JsonLd":
        json.set(identity(entry), entry);
        break;
      case "Lang":
        lang = entry.code;
        break;
      case "Dir":
        dirValue = entry.dir;
        break;
      case "HtmlClass":
        for (const token of entry.tokens) htmlClasses.add(token);
        break;
      case "BodyClass":
        for (const token of entry.tokens) bodyClasses.add(token);
        break;
      case "HtmlData":
        {
          const name = headAttributes.name(entry.name);
          if (name !== undefined) htmlDataMap.set(name, entry.value);
          break;
        }
      case "BodyData":
        {
          const name = headAttributes.name(entry.name);
          if (name !== undefined) bodyDataMap.set(name, entry.value);
          break;
        }
    }
  }
  let below;
  for (const child of children) {
    if (child.title !== undefined) below = child.title;
    for (const entry of child.meta) meta.set(identity(entry), entry);
    for (const entry of child.links) links.set(identity(entry), entry);
    for (const entry of child.jsonLd) json.set(identity(entry), entry);
    if (child.html.lang !== undefined) lang = child.html.lang;
    if (child.html.dir !== undefined) dirValue = child.html.dir;
    for (const token of child.html.class) htmlClasses.add(token);
    for (const token of child.body.class) bodyClasses.add(token);
    for (const [name, value] of Object.entries(child.html.data)) {
      htmlDataMap.set(name, value);
    }
    for (const [name, value] of Object.entries(child.body.data)) {
      bodyDataMap.set(name, value);
    }
  }
  if (conflicted.has("lang")) lang = undefined;
  if (conflicted.has("dir")) dirValue = undefined;
  for (const slot of conflicted) {
    meta.delete(slot);
    links.delete(slot);
    json.delete(slot);
  }
  for (const name of htmlDataMap.keys()) {
    if (conflicted.has(dataSlot("html", name))) htmlDataMap.delete(name);
  }
  for (const name of bodyDataMap.keys()) {
    if (conflicted.has(dataSlot("body", name))) bodyDataMap.delete(name);
  }
  return {
    title: conflicted.has("title") ? undefined : Head.resolveTitle(node, below),
    meta: [...meta.values()],
    links: [...links.values()],
    jsonLd: [...json.values()],
    html: {
      lang,
      dir: dirValue,
      class: [...htmlClasses],
      data: Object.fromEntries(htmlDataMap)
    },
    body: {
      class: [...bodyClasses],
      data: Object.fromEntries(bodyDataMap)
    }
  };
};
const reducer = entry => entry._tag === "Reduce" || entry._tag === "HtmlHeadReduce" ? entry.apply : undefined;
/**
 * Folds a tree's entries into one `HtmlHead`, applying each node's `reduce`
 * entries bottom up. The `Html` vocabulary installs it as its merge.
 *
 * **Details**
 *
 * A node's value is its own entries, then its children's values ordered by
 * path, so a descendant's entry wins over its ancestor's per identity. The
 * title passes through the `titleTemplate` of each ancestor of the node that
 * set it, nearest first, as `Head.resolveTitle` says. A node's
 * `HtmlHead.reduce` and `Head.reduce` entries then map its value, in
 * written order. A template or a reduce that throws is reported to its
 * node's `onError` and skipped.
 *
 * When siblings set the title, `lang`, `dir`, a `data-*` attribute or a
 * meta, link or JSON-LD entry of one identity to different values, it's left
 * unset. A `reduce` above them that sets it settles it, under its own node's
 * path. Otherwise `onConflict` gets a `Head.Conflict` with every path that
 * set it, sorted.
 *
 * @stability experimental
 * @category combinators
 * @since 0.1.0
 */
export const merge = /* @__PURE__ */headFold.plain((tree, options) => {
  const onConflict = options?.onConflict;
  return headFold.fold(tree, {
    combine,
    slots: slotsOf,
    reducer
  }, onConflict === undefined ? undefined : (slot, paths) => onConflict(Head.conflict(slot, paths)));
});
/**
 * How the `Html` vocabulary folds its head: `merge`, with the title read from
 * the folded `HtmlHead`.
 *
 * @stability experimental
 * @category vocabulary
 * @since 0.1.0
 */
export const head = {
  merge,
  title: head => head.title
};
heads.loadHtml(head);
documentHead.load(headSync.makeSync);
//# sourceMappingURL=HtmlHead.js.map