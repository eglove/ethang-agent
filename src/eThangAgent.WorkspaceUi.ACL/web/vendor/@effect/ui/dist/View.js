/**
 * Views are values: a tree of element, text and child nodes that a component's
 * `view` returns and a host renders.
 *
 * The core `h` has only `el` and `text`. A child component is declared by
 * calling it with `h`, and a feature by its `render`. An element vocabulary
 * such as the HTML one adds element names and its own element class, supplied
 * through a vocabulary constructor such as `Html.component` or by passing
 * `elements` to `Component.define`.
 *
 * An element is written as a chain: `h.el("form").on("submit", msg).children(...)`.
 * `children` returns the builder, so the chain goes on, and a second call
 * adds after the first. `h.el(tag, ...children)` is shorthand for it. A
 * builder is itself a valid child or view, with the children it holds.
 * Arrays of children are flattened, and `false`, `null` and
 * `undefined` render nothing. Adjacent text merges into one text node when
 * the view is built, and empty text is dropped. Key an element when a
 * conditional sibling before it has the same tag; otherwise it can take
 * that sibling's node.
 *
 * **Example** (A host-neutral view)
 *
 * ```ts import.meta.vitest
 * import type { View } from "@effect/ui"
 * import { UiSchema } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({ ClickedIncrement: {} })
 *
 * const view = (count: number, h: View.Helper<typeof Message.Type, {}>) =>
 *   h.el("div", h.el("button").on("click", Message.ClickedIncrement()).children("+"), String(count))
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import { dev } from "#dev";
import * as Pipeable from "effect/Pipeable";
import * as Command from "./Command.js";
/**
 * The attributes whose value is a space-separated list, which a part adds
 * its tokens to rather than replacing: `class`, `rel` and the ARIA
 * attributes that list ids.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export const tokenListAttributes = /*#__PURE__*/new Set(["class", "rel", "aria-controls", "aria-describedby", "aria-flowto", "aria-labelledby", "aria-owns"]);
const noOwned = [];
// What an element built without children holds: one frozen array for all of them.
const noChildren = /*#__PURE__*/Object.freeze([]);
/**
 * The attributes, properties, handlers and event options of a builder that
 * has set none. One frozen record that every such builder shares, so the
 * runtime and a host know an empty one by looking at it, without reading it.
 *
 * @internal
 */
export const noFields = /*#__PURE__*/Object.freeze({});
/**
 * Builds a text node.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const text = text => ({
  _tag: "Text",
  text
});
/**
 * Normalises element children: holes are dropped, arrays are flattened,
 * element builders become elements with no children, and adjacent text
 * merges into one node with empty text dropped.
 *
 * **Details**
 *
 * The view value never holds two text nodes side by side, so server HTML
 * hydrates without separator comments.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const children = inputs => {
  const out = [];
  for (let i = 0; i < inputs.length; i++) {
    const input = inputs[i];
    if (Array.isArray(input)) {
      for (let j = 0; j < input.length; j++) pushChild(out, input[j]);
    } else {
      pushChild(out, input);
    }
  }
  return out;
};
const pushChild = (out, input) => {
  if (input === false || input === null || input === undefined) return;
  if (typeof input === "string") {
    if (input === "") return;
    const last = out.length === 0 ? undefined : out[out.length - 1];
    if (last !== undefined && last._tag === "Text") {
      out[out.length - 1] = text(last.text + input);
    } else out.push(text(input));
    return;
  }
  const node = toNode(input);
  if (node._tag === "Text") {
    if (node.text === "") return;
    const last = out.length === 0 ? undefined : out[out.length - 1];
    if (last !== undefined && last._tag === "Text") {
      out[out.length - 1] = text(last.text + node.text);
      return;
    }
  }
  out.push(node);
};
/**
 * Whether a value is an element builder.
 *
 * @stability experimental
 * @category guards
 * @since 0.1.0
 */
export const isElementBuilder = u => u instanceof ElementBuilder;
/**
 * Turns view content into a node: an element builder becomes its element,
 * with the children it holds, and a node is returned as it is.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const toNode = content => content instanceof ElementBuilder ? buildWith(content, noChildren) : content;
/**
 * Builds the element node a builder describes: the children it holds, then
 * the given ones, normalised as `children` does.
 *
 * **When to use**
 *
 * Use when a finished node is needed, such as in a function declared to
 * return a `View.Element`. A view, a child and a fallback take the builder
 * as it is.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const build = (builder, inputs) => buildWith(builder, inputs.length === 0 ? noChildren : children(inputs));
const buildWith = (builder, given) => {
  // What the builder holds from `children` comes first, and what it is
  // given now comes after.
  const content = builder.content;
  const all = content === undefined ? given : given.length === 0 ? content : children([...content, ...given]);
  const hooks = builder.hooks;
  return hooks === undefined ? elementOf(builder, all) : forwardTo(builder, hooks, all);
};
const elementOf = (builder, children) => ({
  _tag: "Element",
  tag: builder.tag,
  elementKey: builder.elementKey,
  attrs: builder.owned.length === 0 ? builder.elementAttrs : withTokens(builder.elementAttrs, builder.owned),
  props: builder.elementProps,
  handlers: builder.handlers,
  eventOptions: builder.eventOptions,
  refKey: builder.refKey,
  mount: builder.mount,
  owned: builder.owned,
  children
});
const partForwardLayer = /*#__PURE__*/Symbol("partForwardLayer");
const forwardInPart = (place, layer) => Object.assign(node => place(node), {
  [partForwardLayer]: layer
});
/**
 * Selects the fields for handlers, event options, refs and mounts. Inside a
 * part's forward hook, these belong to the part, not the consumer.
 *
 * @internal
 */
export const ownFields = builder => {
  const index = builder[partForwardLayer];
  return index === undefined ? builder : builder.owned[index];
};
/**
 * Copies the builder and updates the fields selected by `ownFields`.
 *
 * @internal
 */
export const withOwnFields = (builder, fields) => {
  const index = builder[partForwardLayer];
  if (index === undefined) return withFields(builder, fields);
  const owned = builder.owned.slice();
  owned[index] = {
    ...owned[index],
    ...fields
  };
  return withFields(builder, {
    owned
  });
};
// Builds a builder that holds hooks. The last hook set runs first. It gets
// the finished builder: this one without that hook and without its key,
// holding every child. Building that runs the hooks set before it. The key
// goes on what the hook returns, as siblings are matched by the outermost
// node.
const forwardTo = (builder, hooks, content) => {
  const finished = copyBuilder(builder);
  finished.hooks = hooks.length === 1 ? undefined : hooks.slice(0, -1);
  finished.content = content;
  finished.elementKey = undefined;
  const hook = hooks[hooks.length - 1];
  finished[partForwardLayer] = hook[partForwardLayer];
  const out = toNode(hook(finished));
  if (out._tag !== "Element") {
    throw new Error(`forward: the <${builder.tag}> was built into a ${out._tag}, and its hook has to return an element`);
  }
  return builder.elementKey === undefined ? out : {
    ...out,
    elementKey: builder.elementKey
  };
};
/**
 * A copy of `builder` with `place` added after the hooks it already holds.
 * What a builder's `forward` calls.
 *
 * @internal
 */
export const withForward = (builder, place) => {
  const out = copyBuilder(builder);
  const layer = builder[partForwardLayer];
  const hook = layer === undefined ? place : forwardInPart(place, layer);
  out.hooks = builder.hooks === undefined ? [hook] : [...builder.hooks, hook];
  return out;
};
/**
 * A copy of `builder` with `inputs` after the children it already holds,
 * normalised as `children` does. What a builder's `children` calls, with
 * its rest arguments: the array is reused for the first children.
 *
 * @stability experimental
 * @category vocabularies
 * @since 0.1.0
 */
export const withContent = (builder, inputs) => {
  const out = copyBuilder(builder);
  const content = builder.content;
  out.content = content === undefined ? inputs.length === 0 ? noChildren : childrenOf(inputs) : inputs.length === 0 ? content : children([...content, ...inputs]);
  return out;
};
/**
 * Like {@link withContent}, for a container element that cannot hold text
 * directly. Throws if any child is text and marks slot `Outlet` nodes so
 * the runtime rejects text passed through them. `vocabulary` is the
 * vocabulary of `builder`: the error names it, and its `textParents` as
 * where text goes.
 *
 * @stability experimental
 * @category vocabularies
 * @since 0.1.0
 */
export const withNoTextContent = (builder, inputs, vocabulary) => {
  const out = withContent(builder, inputs);
  let message;
  let updated;
  const content = out.content ?? noChildren;
  for (let index = 0; index < content.length; index++) {
    const child = content[index];
    if (child._tag === "Text") {
      throw new Error(noTextMessage(builder.tag, vocabulary));
    }
    if (child._tag === "Outlet") {
      updated ??= [...content];
      updated[index] = {
        _tag: "Outlet",
        name: child.name,
        noText: message ??= noTextMessage(builder.tag, vocabulary)
      };
    }
  }
  if (updated !== undefined) out.content = updated;
  return out;
};
const noTextMessage = (tag, vocabulary) => `<${tag}> can't hold text in the ${vocabulary.name} vocabulary; text goes inside ${(vocabulary.textParents ?? []).join(", ")}`;
/**
 * `children`, for an array the caller owns, such as a method's rest
 * arguments. While the inputs are nodes, builders and text that stands
 * alone, each is turned into its node where it is, and the array itself is
 * the result: no second array, and none with room to spare. The first input
 * that needs more, a hole, a nested array or text to join, hands what's left
 * to `children`.
 */
const childrenOf = inputs => {
  let afterText = false;
  for (let i = 0; i < inputs.length; i++) {
    const input = inputs[i];
    if (typeof input === "string") {
      if (input === "" || afterText) return children(inputs);
      inputs[i] = text(input);
      afterText = true;
    } else if (input === false || input === null || input === undefined || Array.isArray(input)) {
      return children(inputs);
    } else {
      const node = toNode(input);
      if (node._tag === "Text") {
        if (node.text === "" || afterText) return children(inputs);
        afterText = true;
      } else {
        afterText = false;
      }
      inputs[i] = node;
    }
  }
  return inputs;
};
const withTokens = (attrs, owned) => {
  let out;
  for (let index = 0; index < owned.length; index++) {
    const tokens = owned[index].tokens;
    if (tokens === noFields) continue;
    for (const name in tokens) {
      out ??= {
        ...attrs
      };
      out[name] = joinTokens(out[name], tokens[name]);
    }
  }
  return out ?? attrs;
};
const joinTokens = (current, added) => {
  const tokens = current === undefined ? [] : current.split(/\s+/).filter(token => token !== "");
  for (const token of added.split(/\s+/)) {
    if (token !== "" && !tokens.includes(token)) tokens.push(token);
  }
  return tokens.join(" ");
};
/**
 * Copies a builder with some of its fields replaced, keeping its class. Every
 * chain method is written with it, so a builder stays a value.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const withFields = (builder, fields) => Object.assign(copyBuilder(builder), fields);
/**
 * A copy of a builder, with its class and every field it holds.
 *
 * A view copies a builder for each chain call, so the copy is what building a
 * view costs most. A builder that holds only the base class's fields is
 * copied by a constructor made for its class, which stores them one by one:
 * several times faster than a generic copy. A builder that holds another
 * field under a string key, from its class or added to it, is copied
 * generically. The only field under a symbol, `partForwardLayer`, is copied
 * by name, as asking for a builder's symbols on every copy costs about as
 * much as the rest of building a view.
 */
const copyBuilder = builder => {
  // Counted in place: `Object.keys` would make an array for every copy.
  let fields = 0;
  for (const _ in builder) fields++;
  if (fields === builderFields.length) {
    const proto = Object.getPrototypeOf(builder);
    let copier = proto === lastProto ? lastCopier : copiers.get(proto);
    if (copier === undefined) {
      copiers.set(proto, copier = makeCopier(proto, builder));
    }
    lastProto = proto;
    lastCopier = copier;
    if (copier !== null) return new copier(builder);
  }
  return Object.assign(Object.create(Object.getPrototypeOf(builder)), builder);
};
const builderFields = ["elementKey", "elementAttrs", "elementProps", "handlers", "eventOptions", "refKey", "mount", "owned", "content", "hooks", "removals", "tag"];
/** A class's copier by its prototype, or `null` for a class whose builders are copied generically. */
const copiers = /*#__PURE__*/new WeakMap();
let lastProto;
let lastCopier = null;
/**
 * A constructor that copies the base fields of a builder of the class with
 * `proto`. `null` when `first`, the first builder of the class to be copied,
 * lacks a base field, which a count of its keys doesn't show.
 */
const makeCopier = (proto, first) => {
  for (const field of builderFields) {
    if (!Object.hasOwn(first, field)) return null;
  }
  const copier = function (from) {
    this.elementKey = from.elementKey;
    this.elementAttrs = from.elementAttrs;
    this.elementProps = from.elementProps;
    this.handlers = from.handlers;
    this.eventOptions = from.eventOptions;
    this.refKey = from.refKey;
    this.mount = from.mount;
    this.owned = from.owned;
    this.content = from.content;
    this.hooks = from.hooks;
    this[partForwardLayer] = from[partForwardLayer];
    this.removals = from.removals;
    this.tag = from.tag;
  };
  copier.prototype = proto;
  return copier;
};
/**
 * Keeps a part's requirements on a wrapper function returned from a headless
 * component's `parts`.
 *
 * **Details**
 *
 * Returns `wrapper` unchanged, preserving its parameters, generics and return
 * type. Use it when adapting a part to an options object or adding markup.
 * The wrapper must apply `part`; this only carries that part's requirements,
 * not requirements of any other parts or effects the wrapper uses.
 *
 * **Example** (A part with an options object)
 *
 * ```ts import.meta.vitest
 * import { View } from "@effect/ui"
 *
 * const withOptions = <R>(part: View.Part<"button", [], R>) =>
 *   View.wrapPart(part, <B extends View.PartTarget<"button">>(
 *     { element }: { element: B }
 *   ): ReturnType<B["attr"]> => part(element))
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const wrapPart = (_part, wrapper) => wrapper;
/**
 * Makes a part for one owner. `decorate` gets an empty builder of the
 * consumer's class and tag, so it never sees what the consumer set. Its
 * attributes and properties are written over the consumer's, except token
 * lists, and its handlers, event options, ref, mount and token lists become
 * one owned layer. The children it adds go after the ones the consumer's
 * builder holds, and what it sets with `forward` after the builder's. The
 * handlers, ref and mount its `forward` sets join its layer too.
 *
 * @internal
 */
export const makePart = (owner, tags, decorate) => (target, ...args) => {
  const builder = target;
  if (!(builder instanceof ElementBuilder)) {
    throw new Error(owner.path + ": a part takes an element builder, such as h.button");
  }
  if (tags !== undefined && !tags.includes(builder.tag)) {
    throw new Error(owner.path + ": a part for <" + tags.join("> or <") + "> was given <" + builder.tag + ">");
  }
  const blank = Object.assign(Object.create(Object.getPrototypeOf(builder)), blankFields, {
    tag: builder.tag,
    removals: []
  });
  const patch = decorate(blank, ...args);
  if (!(patch instanceof ElementBuilder)) {
    throw new Error(owner.path + ": a part returns the builder it was given");
  }
  if (patch.elementKey !== undefined) {
    throw new Error(owner.path + ": a part can't set an element's key");
  }
  if (patch.owned.length > 0) {
    throw new Error(owner.path + ": a part can't apply another part");
  }
  const attrs = {
    ...builder.elementAttrs
  };
  let tokens;
  for (const name of patch.removals ?? []) {
    // Token lists are additive: a part can omit its own tokens, not the consumer's.
    if (!tokenListAttributes.has(name)) delete attrs[name];
  }
  for (const name in patch.elementAttrs) {
    if (tokenListAttributes.has(name)) {
      ;
      (tokens ??= {})[name] = patch.elementAttrs[name];
    } else attrs[name] = patch.elementAttrs[name];
  }
  const layer = {
    owner,
    handlers: patch.handlers,
    eventOptions: patch.eventOptions,
    refKey: patch.refKey,
    mount: patch.mount,
    tokens: tokens ?? noFields
  };
  const out = withFields(builder, {
    elementAttrs: attrs,
    elementProps: patch.elementProps === noFields ? builder.elementProps : builder.elementProps === noFields ? patch.elementProps : {
      ...builder.elementProps,
      ...patch.elementProps
    },
    owned: [...builder.owned, layer]
  });
  // The part's children come after the ones the builder came with, and its
  // hooks are set after the builder's.
  if (patch.content !== undefined) {
    ;
    out.content = builder.content === undefined ? patch.content : children([...builder.content, ...patch.content]);
  }
  if (patch.hooks !== undefined) {
    const hooks = patch.hooks.map(hook => forwardInPart(hook, builder.owned.length));
    out.hooks = builder.hooks === undefined ? hooks : [...builder.hooks, ...hooks];
  }
  return out;
};
/**
 * `record` with `name` set to `value` as its last entry, or without `name`
 * when `value` is `undefined`.
 */
const withEntry = (record, name, value) => {
  if (!Object.hasOwn(record, name)) {
    return value === undefined ? record : assoc(record, name, value);
  }
  const out = {};
  for (const key in record) {
    if (key !== name) put(out, key, record[key]);
  }
  if (value !== undefined) put(out, name, value);
  return out;
};
/**
 * `{ ...record, [name]: value }`, written as a copy and a store: an object
 * literal with a computed key is several times slower.
 */
const assoc = (record, name, value) => {
  // The first entry of most records: nothing to copy.
  if (record === noFields) return firstEntry(name, value);
  const out = {
    ...record
  };
  put(out, name, value);
  return out;
};
/**
 * A record holding one entry. The names set most often are written as literals, which hold their
 * one entry in place, where `{}` keeps room for four. A literal is also faster to build than a
 * store under a name a view chose.
 */
const firstEntry = (name, value) => {
  switch (name) {
    case "class":
      return {
        class: value
      };
    case "id":
      return {
        id: value
      };
    case "click":
      return {
        click: value
      };
    case "input":
      return {
        input: value
      };
  }
  const out = {};
  put(out, name, value);
  return out;
};
/** Sets an own entry, `__proto__` included, which a plain store would take as the prototype. */
const put = (record, name, value) => {
  if (name === "__proto__") {
    Object.defineProperty(record, name, {
      value,
      writable: true,
      enumerable: true,
      configurable: true
    });
  } else {
    record[name] = value;
  }
};
/** Calls `set` once per own entry, for a subclass that overrides it. */
const eachOwn = (builder, record, set) => {
  let out;
  for (const name in record) {
    if (Object.hasOwn(record, name)) {
      out = (out ?? builder)[set](name, record[name]);
    }
  }
  return out ?? copyBuilder(builder);
};
const blankFields = {
  elementKey: undefined,
  elementAttrs: noFields,
  elementProps: noFields,
  handlers: noFields,
  eventOptions: noFields,
  refKey: undefined,
  mount: undefined,
  owned: noOwned,
  content: undefined,
  hooks: undefined,
  [partForwardLayer]: undefined,
  removals: undefined
};
let lastPath = "";
let lastEscaped = "";
/**
 * An id for an element of the instance at `path`, the same on the server and
 * the client. The path, the name and the key are each escaped down to
 * `[A-Za-z0-9]` and joined with a hyphen, which no escaped field contains:
 * two ids are equal only when all three are. The result is safe in a
 * space-separated list such as `aria-labelledby`, and in a selector.
 *
 * @internal
 */
export const idOf = (path, name, key) => {
  if (path !== lastPath) {
    lastPath = path;
    lastEscaped = escapeId(path);
  }
  return lastEscaped + "-" + escapeId(name) + (key === undefined ? "" : "-" + escapeId(String(key)));
};
// The underscore that opens and closes an escape is escaped too, so the escaping can be undone.
const escapeId = value => value.replace(/[^A-Za-z0-9]/g, char => "_" + char.codePointAt(0).toString(36) + "_");
/**
 * The element builder: `h.el(tag)` and a vocabulary's element names. It
 * holds attributes, properties, handlers, a key, a ref, a mount and the
 * children given so far.
 *
 * **Details**
 *
 * Every method returns a copy, so a view stays a value. `Handlers` maps an
 * event name to its payload; a vocabulary's element class fixes it and adds
 * its own helpers. The core builder leaves payloads untyped.
 *
 * This base class has no `children`, so it's the shape of a void element.
 * `ContainerBuilder` adds it, and a vocabulary does the same for the tags
 * that take children. A builder is itself valid content: as a child or a
 * view it renders as its element with no children.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export class ElementBuilder {
  /**
   * Passes the builder through functions in turn: `.pipe(f, g)` is
   * `pipe(builder, f, g)`, so a combinator chains like a method and the
   * builder keeps its class. On a callable root such as `h.div`, the
   * functions get its builder.
   *
   * @since 0.1.0
   */
  get pipe() {
    return pipe;
  }
  /**
   * The key set with `key`, if any.
   *
   * @since 0.1.0
   */
  elementKey = undefined;
  /**
   * The attributes set with `attr` or `attrs`.
   *
   * @since 0.1.0
   */
  elementAttrs = noFields;
  /**
   * The properties set with `prop` or `props`.
   *
   * @since 0.1.0
   */
  elementProps = noFields;
  /**
   * The handlers set with `on`, by event name.
   *
   * @since 0.1.0
   */
  handlers = noFields;
  /**
   * The options set with `on`, by event name.
   *
   * @since 0.1.0
   */
  eventOptions = noFields;
  /**
   * The ref set with `ref`, if any.
   *
   * @since 0.1.0
   */
  refKey = undefined;
  /**
   * The work set with `onMount`, if any.
   *
   * @since 0.1.0
   */
  mount = undefined;
  /**
   * The layers added by the parts of headless components.
   *
   * @since 0.1.0
   */
  owned = noOwned;
  /**
   * The children given with `children` so far, as nodes, or `undefined`
   * before the first call. Read the element's children off the node,
   * `View.build(builder, []).children`, which also runs `forward`.
   *
   * @since 0.1.0
   */
  content = undefined;
  /**
   * The functions set with `forward`, in the order they were set.
   *
   * @since 0.1.0
   */
  hooks = undefined;
  /**
   * While a part's forward hook runs, the index of that part's owned layer.
   *
   * @internal
   */
  [partForwardLayer] = undefined;
  /**
   * On the blank builder a part decorates, the attributes the part
   * removed. `undefined` on every other builder.
   *
   * @since 0.1.0
   */
  removals = undefined;
  /**
   * The element's tag.
   *
   * @since 0.1.0
   */
  tag;
  constructor(tag) {
    this.tag = tag;
  }
  /**
   * Sends a message when `event` fires: a value, or a function of the payload.
   * `options` sets how the host treats the event, such as `preventDefault`.
   * Setting `event` again replaces its handler and its options.
   *
   * @since 0.1.0
   */
  on(event, handler, options) {
    const own = ownFields(this);
    let eventOptions = own.eventOptions;
    if (eventOptions === noFields) {
      if (options !== undefined) {
        eventOptions = assoc(eventOptions, event, options);
      }
    } else if (options !== undefined || Object.hasOwn(eventOptions, event)) {
      eventOptions = withEntry(eventOptions, event, options);
    }
    return withOwnFields(this, {
      handlers: assoc(own.handlers, event, handler),
      eventOptions
    });
  }
  /**
   * Keeps this element's node when its siblings move. Unique among siblings.
   *
   * @since 0.1.0
   */
  key(key) {
    const out = copyBuilder(this);
    out.elementKey = key;
    return out;
  }
  /**
   * Sets an attribute, or removes it with `undefined`. The HTML renderers omit
   * a URL attribute holding a `javascript:` or `vbscript:` URL; see `Html`.
   *
   * @since 0.1.0
   */
  attr(name, value) {
    const attrs = this.elementAttrs;
    const removals = this.removals;
    // A `shorthand` is a function whose chain methods must return a plain builder.
    if (value === undefined && removals === undefined && (attrs === noFields || !Object.hasOwn(attrs, name)) && typeof this !== "function") return this;
    const out = copyBuilder(this);
    if (value === undefined && removals !== undefined) {
      out.removals = [...removals, name];
    }
    if (attrs === noFields) {
      if (value !== undefined) out.elementAttrs = assoc(attrs, name, value);
      // Removing an attribute that isn't set leaves the record as it is.
    } else if (value !== undefined || Object.hasOwn(attrs, name)) {
      out.elementAttrs = withEntry(attrs, name, value);
    }
    return out;
  }
  /**
   * Sets multiple attributes, removing any whose value is `undefined`.
   *
   * @since 0.1.0
   */
  attrs(attributes) {
    if (this.attr !== ElementBuilder.prototype.attr) {
      return eachOwn(this, attributes, "attr");
    }
    const out = copyBuilder(this);
    const current = this.elementAttrs;
    let removals;
    let next;
    for (const name in attributes) {
      if (!Object.hasOwn(attributes, name)) continue;
      const value = attributes[name];
      if (value === undefined) {
        if (this.removals !== undefined) {
          removals ??= this.removals.slice();
          removals.push(name);
        }
        if (current !== noFields && Object.hasOwn(next ?? current, name)) {
          next ??= {
            ...current
          };
          delete next[name];
        }
      } else {
        next ??= current === noFields ? {} : {
          ...current
        };
        if (Object.hasOwn(next, name)) delete next[name];
        put(next, name, value);
      }
    }
    if (removals !== undefined) out.removals = removals;
    if (next !== undefined) out.elementAttrs = next;
    return out;
  }
  /**
   * Sets a property. The host decides what it means. For built-in elements,
   * the HTML host removes the reflected attribute when a URL property is set
   * to a `javascript:` or `vbscript:` URL; see `Html`. The HTML server
   * renders only the controlled properties, so set what the served HTML needs,
   * such as `hidden` or `disabled`, with `attr`.
   *
   * @since 0.1.0
   */
  prop(name, value) {
    const out = copyBuilder(this);
    out.elementProps = assoc(this.elementProps, name, value);
    return out;
  }
  /**
   * Sets multiple properties, as one `prop` call per own key in order.
   *
   * @since 0.1.0
   */
  props(properties) {
    if (this.prop !== ElementBuilder.prototype.prop) {
      return eachOwn(this, properties, "prop");
    }
    const out = copyBuilder(this);
    let next;
    for (const name in properties) {
      if (Object.hasOwn(properties, name)) {
        put(next ??= {
          ...this.elementProps
        }, name, properties[name]);
      }
    }
    if (next !== undefined) out.elementProps = next;
    return out;
  }
  /**
   * Names this element for ref Commands, which reach it through
   * `Renderer.Refs` within the instance that renders it. A ref declared for
   * another kind of node doesn't compile.
   *
   * @since 0.1.0
   */
  ref(ref) {
    return withOwnFields(this, {
      refKey: ref.key
    });
  }
  onMount(mount) {
    const current = ownFields(this).mount;
    if (current !== undefined) {
      throw new Error(`onMount(${mount.name}): this element already has the mount ${current.name}, and an element takes one`);
    }
    return withOwnFields(this, {
      mount
    });
  }
  forward(place) {
    return withForward(this, place);
  }
}
// A getter on the class, so it isn't enumerable and `copyBuilder` still
// counts only the fields.
const pipe = function () {
  return Pipeable.pipeArguments(this, arguments);
};
/**
 * The builder of an element that takes children: what `h.el` returns.
 *
 * **Details**
 *
 * `children` returns the builder with the children added after the ones it
 * holds. So a function that takes a builder can add children of its own and
 * still return a builder, for its caller to add more.
 *
 * @stability experimental
 * @category models
 * @since 0.1.0
 */
export class ContainerBuilder extends ElementBuilder {
  children(...inputs) {
    return withContent(this, inputs);
  }
}
/**
 * Makes a builder callable as `Shorthand` describes, for a vocabulary's
 * `tags`. Make one per tag, once: `h` shares it across renders.
 *
 * **Details**
 *
 * The result is a function with the builder's class and fields. Its chain
 * methods copy only the builder's fields, so the function's own `name` and
 * `length` never reach a node.
 *
 * @stability experimental
 * @category vocabularies
 * @since 0.1.0
 */
export const shorthand = builder => {
  const root = (...inputs) => root.children(...inputs);
  Object.setPrototypeOf(root, Object.getPrototypeOf(builder));
  return Object.assign(root, builder);
};
/**
 * What `h.lazy` keeps between one instance's renders: for each first
 * argument, the last call's function, arguments and node.
 *
 * @internal
 */
export class Lazies {
  entries = /*#__PURE__*/new Map();
  /** The render the entries were last used in, and how many were. */
  round = 1;
  used = 0;
  begin() {
    this.round++;
    this.used = 0;
  }
  /** Drops the entries this render didn't use, such as a removed row's. */
  end() {
    const entries = this.entries;
    const round = this.round;
    if (this.used === entries.size) return;
    // When most go, the rest move to a new Map: a Map keeps its size after deletes.
    if (this.used * 4 <= entries.size) {
      const kept = new Map();
      for (const [key, entry] of entries) {
        if (entry.round === round) kept.set(key, entry);
      }
      this.entries = kept;
      return;
    }
    for (const [key, entry] of entries) {
      if (entry.round !== round) entries.delete(key);
    }
  }
}
const sameArgs = (a, b) => {
  if (a.length !== b.length) return false;
  for (let i = 0; i < a.length; i++) {
    if (a[i] !== b[i]) return false;
  }
  return true;
};
const notRunning = () => false;
class HelperImpl {
  props;
  elements;
  runningFn;
  /** The instance's path, or the instance, whose path is read only when `id` is called. */
  at;
  store;
  constructor(props, elements, running, at, store) {
    this.props = props;
    this.elements = elements;
    this.runningFn = running ?? notRunning;
    this.at = at;
    this.store = store;
  }
  lazy(fn, ...args) {
    const store = this.store;
    if (store === undefined) return toNode(fn(this, ...args));
    const lazies = store.lazy ??= new Lazies();
    const key = args.length === 0 ? fn : args[0];
    const entry = lazies.entries.get(key);
    const round = lazies.round;
    if (entry !== undefined && entry.fn === fn && sameArgs(entry.args, args)) {
      if (entry.round !== round) {
        entry.round = round;
        lazies.used++;
      }
      return entry.node;
    }
    if (dev) lazies.missed?.(entry, fn, args);
    const node = toNode(fn(this, ...args));
    // A key an earlier call of this render took stays theirs.
    if (entry !== undefined && entry.round === round) return node;
    if (entry === undefined) lazies.entries.set(key, {
      fn,
      args,
      node,
      round
    });else {
      entry.fn = fn;
      entry.args = args;
      entry.node = node;
      entry.round = round;
    }
    lazies.used++;
    return node;
  }
  keepAlive(alive, content) {
    const s = Object.create(this);
    s["~alive"] = content ? alive : true;
    return (content ?? alive)(s);
  }
  isRunning(command, group) {
    return this.runningFn(Command.nameOf(command), Command.groupKeyOf(command, group));
  }
  id(name, key) {
    const at = this.at;
    return idOf(typeof at === "string" ? at : at.path, name, key);
  }
  el(tag, ...inputs) {
    const textParents = this.elements?.textParents;
    const builder = textParents === undefined || textParents.includes(tag) ? new ContainerBuilder(tag) : new NoTextBuilder(tag, this.elements);
    return inputs.length === 0 ? builder : builder.children(...inputs);
  }
  text(value) {
    return text(value);
  }
}
/** `h.el` of a tag that can't hold text in the helper's vocabulary. */
class NoTextBuilder extends ContainerBuilder {
  vocabulary;
  constructor(tag, vocabulary) {
    super(tag);
    this.vocabulary = vocabulary;
  }
  children(...inputs) {
    return withNoTextContent(this, inputs, this.vocabulary);
  }
}
const helperClasses = /*#__PURE__*/new WeakMap();
let lastElements;
let lastHelperClass;
const lazyPathViews = /*#__PURE__*/new WeakSet();
/**
 * Marks `view` as taking a `PathSource` for its path. Only views that
 * `make` builds are marked: a view written or wrapped by hand is given the
 * path as a string, as its type says.
 *
 * @internal
 */
export const readsPathLazily = view => {
  lazyPathViews.add(view);
  return view;
};
/**
 * Whether `view` takes a `PathSource` for its path.
 *
 * @internal
 */
export const takesPathSource = view => lazyPathViews.has(view);
/**
 * Builds the view helper for one render, with a vocabulary's element names
 * mixed in when one is given.
 *
 * @internal
 */
export const makeHelper = (props, elements, running, path, store) => {
  if (elements === undefined) {
    return new HelperImpl(props, undefined, running, path ?? "", store);
  }
  let Class = elements === lastElements ? lastHelperClass : helperClasses.get(elements);
  if (Class === undefined) {
    const Made = class extends HelperImpl {};
    Object.assign(Made.prototype, elements.tags);
    helperClasses.set(elements, Class = Made);
  }
  lastElements = elements;
  lastHelperClass = Class;
  return new Class(props, elements, running, path ?? "", store);
};
/**
 * The text of a view, with the text of every element concatenated in order.
 * A child contributes the text of what its parent passed for its slots, in
 * the order they were passed, and nothing of its own view.
 *
 * @stability experimental
 * @category queries
 * @since 0.1.0
 */
export const textOf = node => {
  switch (node._tag) {
    case "Text":
      return node.text;
    case "Element":
      return node.children.map(textOf).join("");
    case "Child":
      return slotNodes(node).map(textOf).join("");
    case "Outlet":
      return "";
  }
};
/**
 * Every node of a view in document order, the root first. A child is
 * followed by what its parent passed for its slots, in the order they were
 * passed.
 *
 * @stability experimental
 * @category queries
 * @since 0.1.0
 */
export const nodes = function* (node) {
  yield node;
  if (node._tag === "Element") {
    for (const child of node.children) yield* nodes(child);
  } else if (node._tag === "Child") {
    for (const child of slotNodes(node)) yield* nodes(child);
  }
};
const noNodes = [];
/**
 * The nodes a child's parent passed for its slots, in the order they were
 * passed.
 *
 * @internal
 */
export const slotNodes = child => {
  if (child.slots === undefined) return noNodes;
  const out = [];
  for (const name in child.slots) {
    out.push(...children([child.slots[name]]));
  }
  return out;
};
//# sourceMappingURL=View.js.map