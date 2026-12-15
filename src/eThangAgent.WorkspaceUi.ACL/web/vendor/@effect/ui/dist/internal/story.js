/**
 * The engine behind `Story`: the record of one instance between steps, and
 * the pure dispatch, Command, query and event logic the steps run on it.
 * Errors name the step they come from, as the calling module passes it, such
 * as `Story.resolve`.
 *
 * @internal
 */
import * as Cause from "effect/Cause";
import * as Duration from "effect/Duration";
import * as Equal from "effect/Equal";
import * as Option from "effect/Option";
import * as AsyncResult from "effect/reactivity/AsyncResult";
import * as Schema from "effect/Schema";
import * as Command from "../Command.js";
import * as Feature from "../Feature.js";
import * as MessageLog from "../MessageLog.js";
import * as Query from "../Query.js";
import * as Locator from "../testing/Locator.js";
import * as View from "../View.js";
import * as childOf from "./child.js";
import { sharedEqual } from "./equal.js";
import { handle } from "./handler.js";
import { isNoop } from "./noop.js";
import { checkAuthorPlacements, checkAuthorWrites, checkChildPaths, checkContentPaths, childName, segment, slotSegment } from "./paths.js";
import * as componentQueries from "./queries.js";
import * as schedule from "./schedule.js";
import * as sharedReads from "./shared.js";
import * as subscriptionKeys from "./subscriptions.js";
/** @internal */
export const noAck = {
  kept: [],
  keptQueries: [],
  keptMore: [],
  interaction: undefined,
  ignored: false,
  acted: false,
  mounts: [],
  tree: undefined,
  spanSeq: 0
};
// What a failed slot without a `fallback` shows.
const emptyText = {
  _tag: "Text",
  text: ""
};
// -- headless children ------------------------------------------------------
// A story shows a headless child expanded: the closure it was declared with, run against the parts of the
// child's `init` Model or of the Model `givenChild` set. No runtime is involved.
/**
 * The Models `givenChild` set, by the path of the headless child each one is for.
 *
 * @internal
 */
export const childModels = /*#__PURE__*/new WeakMap();
/**
 * The slots `childPending` and `childFailure` recorded, by the child's path: each shows its `fallback` of
 * that result in place of the child, as the runtime's slot does.
 *
 * @internal
 */
export const childStatuses = /*#__PURE__*/new WeakMap();
/**
 * The path a story gives `found`: the expansion's, or, in a view it left as it was, where every child is
 * the root's own, the root's path and the child's segment.
 *
 * @internal
 */
export const pathOf = (story, found) => found.path ?? "/" + story.component.definition.name + "/" + segment(found.child);
// Every child an expansion placed, by the expanded root, in the order it placed them.
const occurrences = /*#__PURE__*/new WeakMap();
// The children an expansion replaced, by the expanded root: `childEmit` and `childFailure` still find them.
const expandedChildren = /*#__PURE__*/new WeakMap();
/**
 * Tracks the declaring children of an expanded root, outermost first. Scene uses
 * this identity rather than the rendered root to match headless siblings.
 *
 * @internal
 */
export const expansionOf = /*#__PURE__*/new WeakMap();
/**
 * Each slot a slotted child's `children` shows, with how many nodes it placed, in order: the runtime
 * matches each slot's content on its own.
 *
 * @internal
 */
export const slotLengths = /*#__PURE__*/new WeakMap();
// A copy per render: a closure may return a node it cached, and the identities are this render's.
const standsFor = (child, fallback, inner) => {
  const out = {
    ...inner
  };
  expansionOf.set(out, [{
    child,
    fallback
  }, ...(expansionOf.get(inner) ?? [])]);
  const lengths = slotLengths.get(inner);
  if (lengths !== undefined) slotLengths.set(out, lengths);
  return out;
};
// What a story of a slotted component passed for its slots, by the component `withSlots` made.
const storySlots = /*#__PURE__*/new WeakMap();
// The values `shared` gave, by owner definition: definitions, since `withView` copies components.
/** @internal */
export const sharedGiven = /*#__PURE__*/new WeakMap();
const noOwners = /*#__PURE__*/new Map();
/** The owners the readers below `component` see: `owners`, and `component` nearest when it's an owner. */
const ownersBelow = (given, owners, component, model, props, collected) => {
  const definition = component.definition;
  return definition.shares === undefined ? owners : new Map(owners).set(sharedReads.keyOf(definition), sharedReads.ownerValue(definition, model, props, sharedLookup(given, owners), collected));
};
/**
 * What the story's component itself reads: only given values, as nothing is above it. A component that
 * reads its own kind doesn't read itself.
 *
 * @internal
 */
export const rootShared = given => sharedLookup(given, noOwners);
// A reader's owner has no value in the story: a render that a `shared` step could still fix may miss it.
class MissingShared extends Error {}
/**
 * Renders `story`, letting a missing shared value through: another `shared` step may give it.
 *
 * @internal
 */
export const renderSharing = story => {
  try {
    story.view();
    return true;
  } catch (error) {
    if (!(error instanceof MissingShared)) throw error;
    return false;
  }
};
/**
 * The values `story` was given, with `entries` set over them.
 *
 * @internal
 */
export const withShared = (story, entries, step) => {
  const before = sharedGiven.get(story);
  if (entries.length === 0) return before;
  const given = new Map(before);
  for (const [owner, value] of entries) {
    if (typeof owner === "function" && owner.definition.shares === undefined) {
      throw new Error(`${step}: ${owner.definition.name} shares nothing: it has no shares`);
    }
    given.set(sharedReads.keyOf(owner), value);
  }
  return given;
};
/**
 * What `owner` shares with no instance of it in the story: from `init` with no props, if it takes none.
 * It stands above the story, so it reads only the given values.
 */
const sharedDefault = (owner, given) => {
  const name = sharedReads.keyOf(owner).name;
  const props = {};
  if (typeof owner !== "function") {
    throw new MissingShared(`Scene: the scene reads the shared state of ${name} by its key, so there is no owner to start and no default. Give it with .shared(key, value)`);
  }
  if (!Schema.is(owner.props)(props)) {
    throw new MissingShared(`Scene: the scene reads the shared state of ${name}, whose props aren't all optional, so it has no default. Give it with .shared(${name}, value)`);
  }
  return sharedReads.ownerValue(owner.definition, owner.init(props).model, props, rootShared(given));
};
/**
 * `h.reads` and `p.reads` in a story: a given value, else the nearest owner above, else `undefined`
 * for an optional read and the default for a required one.
 *
 * @internal
 */
export const sharedLookup = (given, owners) => (owner, optional) => {
  const key = sharedReads.keyOf(owner);
  if (given?.has(key)) return given.get(key);
  if (owners.has(key)) return owners.get(key);
  return optional === true ? undefined : sharedDefault(owner, given);
};
/** What the story's component reads of `owner`: a given value, or the default of a required read. */
const sharedBefore = (story, read) => {
  const given = sharedGiven.get(story);
  if (given?.has(read.key)) return {
    value: given.get(read.key)
  };
  if (read.optional) return undefined;
  try {
    return {
      value: sharedDefault(read.owner, given)
    };
  } catch (error) {
    if (error instanceof MissingShared) return undefined;
    throw error;
  }
};
/**
 * The `onChange` messages a new value of `owner` sends: one for each entry of the story's component
 * that reads it with an `onChange`, when the value it read before differs. A first value of an
 * optional owner sends nothing, since the runtime never sees an owner appear.
 *
 * @internal
 */
export const sharedMessages = (story, owner, value) => {
  const messages = [];
  const key = sharedReads.keyOf(owner);
  for (const read of sharedReads.readsOf(story.component.definition)) {
    if (read.onChange === undefined || read.key !== key) continue;
    const before = sharedBefore(story, read);
    if (before !== undefined && !sharedEqual(before.value, value)) {
      messages.push(read.onChange(value));
    }
  }
  return messages;
};
const collectedGiven = /*#__PURE__*/new WeakMap();
/** @internal */
export const collectedOf = story => collectedGiven.get(story);
/** @internal */
export const heldBy = /*#__PURE__*/new WeakMap();
/**
 * Gives the story's component `reports` as `collected`, and sends its `collects.onChange` message when
 * they differ from the last ones, starting from none.
 *
 * @internal
 */
export const withReports = (story, reports, step) => {
  const definition = story.component.definition;
  if (definition.collects === undefined) {
    throw new Error(`${step}: ${definition.name} collects no reports: its shares has no collects`);
  }
  if (sharedEqual(collectedGiven.get(story) ?? sharedReads.noReports, reports)) {
    return story;
  }
  const next = update(story, {
    collected: reports
  });
  const onChange = definition.collects.onChange;
  return onChange === undefined ? next : dispatch(next, onChange(reports));
};
/**
 * What the story's component reports to each owner it reads, by the name `reads` lists it under. An
 * optional owner with no value given is absent, and gets no report.
 *
 * @internal
 */
export const reportsOf = story => {
  const out = {};
  const given = sharedGiven.get(story);
  const own = "/" + story.component.definition.name;
  for (const read of sharedReads.readsOf(story.component.definition)) {
    if (read.report === undefined || read.optional && !given?.has(read.key)) continue;
    out[read.name] = read.report(story.model, story.props, (name, key) => View.idOf(own, name, key));
  }
  return out;
};
/** A send to an owner the component reads as optional, with no value given for it, is dropped, as with no owner above. */
const delivered = (story, send) => {
  if (send.owner === undefined) return true;
  const key = sharedReads.keyOf(send.owner);
  if (sharedGiven.get(story)?.has(key)) return true;
  return !sharedReads.readsOf(story.component.definition).some(read => read.optional && read.key === key);
};
const expandRoot = (view, name, given, filled, shared, root, status, slotStatus, author) => {
  const replaced = [];
  const placed = [];
  // As the runtime does: two children at one path fail the view or the closure that holds them, and the
  // view and the closures it gives its headless children can't place one slot twice between them.
  const written = [checkChildPaths("/" + name, view)];
  // Content is shown under `children`, where a query looks, at the path the runtime gives it.
  // `own`: the story's component wrote it, so its slots count with the component's. Content the story
  // passed for its slots was written by a parent, and so were the closures in it.
  // `reads`: what the feature slots there read, if their services aren't ready. See `Fields.slotStatus`.
  const content = (input, path, depth, own, owners, reads) => {
    const nodes = View.children([input]);
    const paths = checkContentPaths(path, nodes);
    if (own) written.push(paths);
    const scope = label => checkContentPaths(label, nodes);
    return nodes.map(child => expand(child, path, depth, own, owners, scope, reads));
  };
  const expand = (node, path, depth, own, owners, scope, reads) => {
    switch (node._tag) {
      case "Text":
        return node;
      case "Outlet":
        {
          // The story's component placing a slot: it shows what the story passed. Mounted under the slot,
          // the content reads the owners above the story, not those around the outlet.
          const input = filled?.[node.name];
          if (input === undefined) return node;
          return {
            ...node,
            children: content(input, "/" + name + "/" + slotSegment(node.name), 1, false, root, undefined)
          };
        }
      case "Element":
        {
          let changed = false;
          const children = node.children.map(child => {
            const next = expand(child, path, depth, own, owners, scope, reads);
            if (next !== child) changed = true;
            return next;
          });
          return changed ? {
            ...node,
            children
          } : node;
        }
      case "Child":
        {
          const component = node.component;
          const childPath = path + "/" + segment(node);
          if (own && typeof node.alive === "function" && !node.alive({
            key: node.key,
            model: author.model,
            props: author.props,
            queries: author.results
          })) return emptyText;
          placed.push({
            child: node,
            path: childPath,
            scope
          });
          const result = status?.get(childPath) ?? (reads !== undefined && Feature.isService(node.component) ? reads : undefined);
          if (result !== undefined) {
            // The slot shows its `fallback`, whose children share the paths of the content that declared it.
            // It renders against settled services, so the feature slots in it show.
            replaced.push(node);
            const shown = node.fallback === undefined ? emptyText : View.toNode(node.fallback(result));
            return standsFor(node, true, expand(shown, path, depth, own, owners, scope, undefined));
          }
          if (node.slots !== undefined) {
            // A child's view isn't run, but what the parent passed for its slots is the parent's.
            const shown = [];
            const lengths = [];
            for (const slot in node.slots) {
              const placed = content(node.slots[slot], childPath + "/" + slotSegment(slot), depth + 1, own, owners, reads);
              shown.push(...placed);
              lengths.push([slot, placed.length]);
            }
            const out = {
              ...node,
              children: shown
            };
            slotLengths.set(out, lengths);
            return out;
          }
          if (node.view === undefined || component.parts === undefined) {
            return node;
          }
          replaced.push(node);
          const model = given?.has(childPath) ? given.get(childPath) : component.init(node.props).model;
          const parts = component.parts(model, node.props, {
            owner: {
              path: childPath,
              depth: depth + 1
            },
            shared: sharedLookup(shared, owners)
          });
          const tree = View.toNode(childOf.expand(parts, node.view));
          const paths = checkChildPaths(childPath, tree);
          if (own) written.push(paths);
          // An owner expanded here is the nearest one for the readers in its closure.
          const inner = expand(tree, childPath, depth + 1, own, ownersBelow(shared, owners, component, model, node.props), label => checkChildPaths(label, tree), reads);
          return standsFor(node, false, inner);
        }
    }
  };
  const expanded = expand(view, "/" + name, 0, true, root, label => checkChildPaths(label, view), slotStatus);
  checkAuthorPlacements("/" + name, written);
  checkAuthorWrites("/" + name, written);
  if (replaced.length > 0) expandedChildren.set(expanded, replaced);
  // A root the expansion left as it was may be a node the component cached and another story shows,
  // and its children are all declared by the view itself, so it keeps nothing.
  if (expanded !== view) occurrences.set(expanded, placed);
  return expanded;
};
/**
 * Defers rendering until the view is first read, after the step's keyed
 * prunes settle. This skips intermediate records the runtime wouldn't render.
 * `render` gives the expanded view.
 *
 * @internal
 */
export const record = (fields, render) => {
  let rendered;
  const view = () => rendered ??= render();
  // A view value is a `Locator.Node` tree; a child is a node with no tag or text.
  const root = () => view();
  const context = () => boundOf(fields.component)?.context(fields.model, fields.props, fields.results);
  const declared = () => {
    const keys = new Set();
    const out = [];
    for (const sub of fields.component.subscriptions?.(fields.model, fields.props, fields.results) ?? []) {
      // The runtime fails the instance for it, so a test that reads the keys fails too.
      if (keys.has(sub.key)) {
        throw subscriptionKeys.duplicateKey("/" + fields.component.definition.name, sub.key);
      }
      keys.add(sub.key);
      out.push(sub);
    }
    return out;
  };
  const story = {
    component: fields.component,
    props: fields.props,
    model: fields.model,
    results: fields.results,
    queries: () => context()?.queries ?? {},
    pending: fields.pending,
    emitted: fields.emitted,
    sent: fields.sent,
    interrupted: fields.interrupted,
    loadingMore: fields.loadingMore,
    defaultPrevented: fields.defaultPrevented,
    ack: fields.ack,
    view,
    declared,
    subscriptions: () => declared().map(sub => sub.key),
    queryInfo: () => {
      const bound = boundOf(fields.component);
      if (bound === undefined) return [];
      const current = context();
      return bound.entries.map(entry => ({
        name: entry.name,
        query: Query.defOf(entry.query).name,
        args: current.argsOf(entry.name).args
      }));
    },
    get root() {
      return root();
    },
    get: locator => Locator.get(root(), locator),
    query: locator => Locator.query(root(), locator),
    all: locator => Locator.all(root(), locator)
  };
  if (fields.childModels !== undefined) {
    childModels.set(story, fields.childModels);
  }
  if (fields.childStatus !== undefined) {
    childStatuses.set(story, fields.childStatus);
  }
  if (fields.shared !== undefined) sharedGiven.set(story, fields.shared);
  if (fields.collected !== undefined) {
    collectedGiven.set(story, fields.collected);
  }
  if (fields.held !== undefined) heldBy.set(story, fields.held);
  return story;
};
/** @internal */
export const update = (story, patch) => {
  const fields = {
    component: story.component,
    props: story.props,
    model: story.model,
    results: story.results,
    pending: story.pending,
    emitted: story.emitted,
    sent: story.sent,
    interrupted: story.interrupted,
    loadingMore: story.loadingMore,
    // A step sets it last, once it has settled: an interaction to what it did, any other step to `false`.
    defaultPrevented: story.defaultPrevented,
    ack: story.ack,
    childModels: childModels.get(story),
    childStatus: childStatuses.get(story),
    shared: sharedGiven.get(story),
    collected: collectedGiven.get(story),
    held: heldBy.get(story),
    ...patch
  };
  // A defect in `view` fails the step that changed the Model, the query results, the props or what's pending.
  // An unchanged view is kept as expanded: expanding it again would rebuild slot content without the
  // owners whose nodes the first expansion replaced.
  const view = fields.model === story.model && fields.results === story.results && fields.props === story.props && fields.pending === story.pending && fields.loadingMore === story.loadingMore && fields.childModels === childModels.get(story) && fields.childStatus === childStatuses.get(story) && fields.shared === sharedGiven.get(story) && fields.collected === collectedGiven.get(story) ? story.view : () => expandedView(fields);
  return record(fields, view);
};
/**
 * The story's view: the component's own, with its headless children and slot content expanded.
 *
 * @internal
 */
export const expandedView = fields => expandRoot(viewOfFields(fields, rootShared(fields.shared), undefined, fields.collected), fields.component.definition.name, fields.childModels, storySlots.get(fields.component), fields.shared, ownersBelow(fields.shared, noOwners, fields.component, fields.model, fields.props, fields.collected), fields.childStatus, fields.slotStatus, fields);
/**
 * The story's component's own view, before its headless children are expanded.
 *
 * @internal
 */
export const viewOfFields = (fields, shared, lazy, collected) => fields.component.view(fields.model, fields.props, fields.running ?? runningOf(fields.pending), fields.results, undefined, shared, lazy, collected);
/**
 * Memoizes required shared defaults per owner across back-to-back renders.
 *
 * @internal
 */
export const stableRootShared = story => {
  const lookup = rootShared(sharedGiven.get(story));
  const cached = new Map();
  return (owner, optional) => {
    if (optional === true) return lookup(owner, true);
    if (cached.has(owner)) return cached.get(owner);
    const value = lookup(owner, false);
    cached.set(owner, value);
    return value;
  };
};
const boundOf = componentQueries.boundOf;
/** @internal */
export const isKeyed = (story, name) => boundOf(story.component)?.byName.get(name)?.keyed === true;
/** The query called `name`, or a throw naming the step. */
const queryOf = (story, step, name) => {
  const entry = boundOf(story.component)?.byName.get(name);
  if (entry === undefined) {
    throw new Error(`${step}: "${name}" is not a query of ${story.component.definition.name}`);
  }
  return entry;
};
/** A query's args for the story's Model, props and results. */
const argsAt = (story, name) => boundOf(story.component).context(story.model, story.props, story.results).argsOf(name);
/**
 * Writes a query's result, then sends the message of its `onChange`, if any, as the runtime does.
 * A keyed query's `onChange` also gets `changes`.
 */
const writeResult = (story, entry, result, changes) => {
  const bound = boundOf(story.component);
  // As in the runtime, the same snapshot writes nothing.
  if (Equal.equals((story.results ?? bound.empty)[entry.name], result)) {
    return story;
  }
  const out = update(story, {
    results: {
      ...(story.results ?? bound.empty),
      [entry.name]: result
    }
  });
  return dispatch(out, bound.context(out.model, out.props, out.results).changed(entry.name, changes));
};
/** Writes `result` to a single or infinite query's result at its current args. */
const loadStep = (story, step, name, build, patched, more) => {
  const entry = queryOf(story, step, name);
  const current = argsAt(story, name);
  if (current.argsKey === undefined) {
    throw new Error(`${step}: the query "${name}" is disabled for the current Model and props`);
  }
  const result = build(storedAt(story, name, current.argsKey));
  const def = Query.defOf(entry.query);
  const snapshot = boundOf(story.component).snapshot(entry, {
    args: current.args,
    argsKey: current.argsKey
  }, result, patched, more ?? (def.list !== undefined && result._tag === "Success" ? moreOfPages(def, result.value) : undefined));
  return writeResult(story, entry, snapshot, []);
};
/** The result's last Success at `argsKey`: its value, or a Failure's previous one. */
const storedAt = (story, name, argsKey) => {
  const data = Query.snapshotData(story.results?.[name]);
  const stored = data?.argsKey === argsKey ? data.result : undefined;
  return stored === undefined ? Option.none() : stored._tag === "Success" ? Option.some(stored) : stored.previousSuccess;
};
/**
 * The results `given` starts from, written with no `onChange` message. Each
 * named query holds its given results at the args it returns, and a keyed
 * query that isn't named keeps the keys it held before that it still returns. Args can
 * read other queries' results, so the writes repeat until none changes: the
 * result doesn't depend on the order of the names or on the results held before.
 *
 * @internal
 */
export const givenResults = (story, given, step) => {
  for (const name of Object.keys(given)) queryOf(story, step, name);
  const bound = boundOf(story.component);
  if (bound === undefined) return story.results;
  const before = story.results ?? bound.empty;
  const results = {
    ...before
  };
  // The result a query should hold for the current results, or undefined while a named query is
  // disabled or doesn't return the given args.
  const target = entry => {
    const current = bound.context(story.model, story.props, {
      ...results
    }).argsOf(entry.name);
    if (!Object.hasOwn(given, entry.name)) {
      // From the results held before: a key an earlier round dropped can come back once the args settle.
      const held = Query.snapshotMapData(before[entry.name])?.entries;
      return bound.snapshotMany(entry, current.entries.flatMap(key => {
        const stored = held?.get(key.argsKey);
        return stored === undefined ? [] : [stored];
      }));
    }
    const def = Query.defOf(entry.query);
    if (entry.keyed) {
      const keys = current.entries;
      const snapshots = [];
      for (const load of given[entry.name]) {
        const key = keys.find(key => key.argsKey === def.argsKey(load.args));
        if (key === undefined) return undefined;
        const result = "value" in load ? AsyncResult.success(load.value, {
          waiting: load.waiting,
          timestamp: 0
        }) : AsyncResult.failure(Cause.fail(load.error), {
          waiting: load.waiting
        });
        snapshots.push(bound.snapshot(entry, key, result, false, undefined));
      }
      return bound.snapshotMany(entry, snapshots);
    }
    if (current.argsKey === undefined) return undefined;
    const value = given[entry.name];
    return bound.snapshot(entry, {
      args: current.args,
      argsKey: current.argsKey
    }, AsyncResult.success(value, {
      timestamp: 0
    }), false, def.list !== undefined ? moreOfPages(def, value) : undefined);
  };
  const written = bound.entries.filter(entry => entry.keyed || Object.hasOwn(given, entry.name));
  // Each round settles at least one more level of queries whose args read another's result, so a
  // write still due after a round per query never settles.
  for (let round = 0, changed = true; changed; round++) {
    changed = false;
    for (const entry of written) {
      const next = target(entry);
      if (next === undefined || Equal.equals(results[entry.name], next)) {
        continue;
      }
      if (round > written.length) {
        throw new Error(`${step}: the query "${entry.name}" doesn't settle: its args keep changing with the given results`);
      }
      results[entry.name] = next;
      changed = true;
    }
  }
  const unmet = written.find(entry => target(entry) === undefined);
  if (unmet !== undefined) {
    throw new Error(`${step}: the query "${unmet.name}" is disabled, or doesn't return the given args, for the Model and props`);
  }
  return results;
};
/** Whether a page array has a next page, by the definition's `next`. */
const moreOfPages = (def, pages) => pages.length > 0 && Option.isSome(def.list.next(pages[pages.length - 1], pages)) ? {
  _tag: "Available"
} : {
  _tag: "End"
};
const listQuery = (story, step, name) => {
  if (boundOf(story.component)?.byName.get(name)?.list !== true) {
    throw new Error(`${step}: "${name}" is not an infinite query of ${story.component.definition.name}`);
  }
};
/**
 * Settles a query's pending load more with `result`, written at its pages. A live patch makes it throw.
 *
 * @internal
 */
export const settleMore = (story, step, name, pagesOf, more) => {
  listQuery(story, step, name);
  const argsKey = argsAt(story, name).argsKey;
  if (argsKey !== undefined) checkUnpatched(story, step, name, argsKey);
  if (!story.loadingMore.includes(name)) {
    throw new Error(`${step}: no load more of "${name}" is pending`);
  }
  return loadStep(settlePending(story, name), step, name, previous => {
    if (Option.isNone(previous)) {
      throw new Error(`${step}: "${name}" holds no pages at its args`);
    }
    return AsyncResult.success(pagesOf(previous.value.value), {
      timestamp: previous.value.timestamp
    });
  }, false, more);
};
/**
 * A `$.loadMore` or `$.reset` from `update`, as the runtime runs it at the query's
 * current args: a load more is pending, and writes `Loading`; a reset writes the
 * first page, waiting, and ends a pending load more.
 */
const applyList = (story, list) => {
  const entry = boundOf(story.component)?.byName.get(list.name);
  if (entry === undefined || !entry.list) return story;
  const argsKey = argsAt(story, list.name).argsKey;
  if (argsKey === undefined) return story;
  const previous = storedAt(story, list.name, argsKey);
  const def = Query.defOf(entry.query);
  const data = Query.snapshotData(story.results?.[list.name]);
  if (list.op === "loadMore") {
    if (story.loadingMore.includes(list.name)) return story;
    // At the end, or with nothing held at these args, nothing is written and nothing waits.
    if (Option.isNone(previous) || moreOfPages(def, previous.value.value)._tag === "End") return story;
    const loading = update(story, {
      loadingMore: [...story.loadingMore, list.name]
    });
    if (data?.result?._tag !== "Success") return loading;
    return loadStep(loading, "$.loadMore", list.name, () => data.result, data.patched, {
      _tag: "Loading"
    });
  }
  const reset = settlePending(story, list.name);
  if (Option.isNone(previous)) return reset;
  const first = AsyncResult.success(previous.value.value.slice(0, 1), {
    timestamp: previous.value.timestamp
  });
  return loadStep(reset, "$.reset", list.name,
  // A Failure stays one, over the first page only, while the walk runs.
  () => data?.result?._tag === "Failure" ? AsyncResult.failure(data.result.cause, {
    previousSuccess: Option.some(first),
    waiting: true
  }) : AsyncResult.success(first.value, {
    timestamp: first.timestamp,
    waiting: true
  }), false);
};
/** Ends an infinite query's pending load more: a settle, Success or Failure, ends the walk it waits on. */
const settlePending = (story, name) => story.loadingMore.includes(name) ? update(story, {
  loadingMore: story.loadingMore.filter(other => other !== name),
  ack: {
    ...story.ack,
    keptMore: story.ack.keptMore.filter(other => other !== name)
  }
}) : story;
/** A `queryMany` query and its unique args, or a throw naming the step. */
const keyedQuery = (story, step, name) => {
  const entry = boundOf(story.component)?.byName.get(name);
  if (entry === undefined || !entry.keyed) {
    throw new Error(`${step}: "${name}" is not a queryMany query of ${story.component.definition.name}`);
  }
  return {
    entry,
    keys: argsAt(story, name).entries
  };
};
/**
 * Writes a keyed query's result as the runtime does: the stored keys the
 * query still returns, with `loads` over them, and `changes` holds
 * `loads`.
 */
const writeKeyed = (story, entry, keys, loads) => {
  const bound = boundOf(story.component);
  const held = Query.snapshotMapData(story.results?.[entry.name])?.entries;
  const byKey = new Map(loads.map(load => [load.argsKey, load]));
  const snapshot = bound.snapshotMany(entry, keys.flatMap(key => {
    const load = byKey.get(key.argsKey);
    if (load !== undefined) {
      return [bound.snapshot(entry, key, load.result, load.patched, undefined)];
    }
    const stored = held?.get(key.argsKey);
    return stored === undefined ? [] : [stored];
  }));
  const changes = keys.flatMap(key => {
    const load = byKey.get(key.argsKey);
    return load === undefined ? [] : [{
      args: key.args,
      result: load.result
    }];
  });
  return writeResult(story, entry, snapshot, changes);
};
/**
 * Loads keys of a keyed query: each args must be one the query currently returns.
 *
 * @internal
 */
export const loadKeyedStep = (story, step, name, loads) => {
  const {
    entry,
    keys
  } = keyedQuery(story, step, name);
  const def = Query.defOf(entry.query);
  const held = Query.snapshotMapData(story.results?.[name])?.entries;
  const settled = new Set();
  const written = writeKeyed(story, entry, keys, loads.map(load => {
    const argsKey = def.argsKey(load.args);
    if (!keys.some(key => key.argsKey === argsKey)) {
      throw new Error(`${step}: the query "${name}" doesn't return the args ${def.logKey(load.args, argsKey)}`);
    }
    const patched = "value" in load && load.patched === true;
    if (!patched) checkUnpatched(story, step, name, argsKey);
    if (!patched && load.waiting !== true) settled.add(argsKey);
    return {
      argsKey,
      result: "value" in load ? AsyncResult.success(load.value, {
        waiting: load.waiting,
        timestamp: 0
      }) : AsyncResult.failWithPrevious(load.error, {
        previous: Option.fromUndefinedOr(Query.snapshotData(held?.get(argsKey))?.result),
        waiting: load.waiting
      }),
      patched
    };
  }));
  // After the result's write: the wait's own message comes second.
  return settleWaits(written, awaited => awaited.name === name && settled.has(def.argsKey(awaited.args)));
};
/** How many rounds of prunes one step may write before it throws. */
const pruneRounds = 100;
/**
 * After a step: a keyed query whose result holds a key it no longer returns
 * gets the result pruned, with no changes, as the runtime's drain writes it. A
 * prune's `onChange` can change the key set again, so rounds run until none
 * is due, at most one write per query per round. The runtime doesn't bound
 * them; a step throws after `pruneRounds`.
 *
 * @internal
 */
export const pruneKeyed = (story, module) => {
  const bound = boundOf(story.component);
  if (bound === undefined) return story;
  let out = story;
  for (let round = 0;; round++) {
    let pruned = false;
    for (const entry of bound.entries) {
      if (!entry.keyed) continue;
      const held = Query.snapshotMapData(out.results?.[entry.name]);
      if (held === undefined || held.entries.size === 0) continue;
      const keys = argsAt(out, entry.name).entries;
      const declared = new Set(keys.map(key => key.argsKey));
      if (Array.from(held.entries.keys()).every(key => declared.has(key))) {
        continue;
      }
      if (round === pruneRounds) {
        throw new Error(`${module}: ${story.component.definition.name}'s query "${entry.name}" was still pruned after ${pruneRounds} rounds in one step. Each prune's onChange changes its key set again, and the runtime would prune without limit.`);
      }
      out = writeKeyed(out, entry, keys, []);
      pruned = true;
    }
    if (!pruned) return out;
  }
};
/**
 * `h.isRunning` in a story: derived from what's pending.
 *
 * @internal
 */
const runningOf = pending => (name, groupKey) => pending.some(entry => entry.command.name === name && (groupKey === undefined || entry.command.groupKey === groupKey));
const toEntries = pending => pending.map(entry => ({
  name: entry.command.name,
  key: entry.command.groupKey,
  mode: entry.command.mode,
  status: entry.status,
  value: entry
}));
/**
 * Applies what `init` or `update` returned: the Model, the Commands through `schedule`, and the events.
 * As in the runtime, a cut run that awaits delivers its message inside this `update`, before the
 * Command that cut it is added. A story runs no fiber, so a cut run has no cleanup: it leaves at once,
 * and a run queued behind it starts.
 *
 * @internal
 */
export const apply = (story, next) => {
  let out = update(story, {
    model: next.model
  });
  for (const command of next.commands) {
    const decision = schedule.schedule(toEntries(out.pending), command);
    if (decision.interrupt.length > 0) {
      const gone = new Set(decision.interrupt.map(entry => entry.value));
      out = update(out, {
        pending: out.pending.filter(entry => !gone.has(entry)),
        interrupted: [...out.interrupted, ...decision.interrupt.flatMap(entry => entry.value.status === "awaiting" ? [] : [entry.value.command])]
      });
      for (const entry of decision.interrupt) {
        if (entry.value.status === "awaiting") {
          out = dispatch(out, entry.value.message);
        }
      }
    }
    if (command._tag === "Interrupt") continue;
    switch (decision.action) {
      case "start":
      case "queue":
        {
          const entry = {
            command,
            status: decision.action === "start" ? "running" : "queued"
          };
          const spanSeq = out.ack.spanSeq + 1;
          livePatches.set(entry, registeredPatches(out, command));
          spans.set(entry, makeSpan(command, spanSeq));
          out = update(out, {
            pending: [...out.pending, entry],
            ack: {
              ...out.ack,
              spanSeq
            }
          });
          if (entry.status === "queued") out = startNext(out, entry);
          break;
        }
      case "none":
        break;
    }
  }
  out = update(out, {
    emitted: [...out.emitted, ...next.events]
  });
  const sends = next.sends?.filter(send => delivered(out, send)) ?? [];
  if (sends.length > 0) out = update(out, {
    sent: [...out.sent, ...sends]
  });
  for (const list of next.lists ?? []) out = applyList(out, list);
  return out;
};
/** A run that one entry replaces, such as a queued run that starts, keeps its `keepPending` mark. */
const carryKept = (ack, replaced) => replaced.size === 0 || !ack.kept.some(entry => replaced.has(entry)) ? ack : {
  ...ack,
  kept: ack.kept.map(entry => replaced.get(entry) ?? entry)
};
/** Starts the next queued run of `entry`'s group, once nothing in the group runs. */
const startNext = (story, entry) => {
  const next = schedule.next(toEntries(story.pending), toEntries([entry])[0])?.value;
  if (next === undefined) return story;
  const running = {
    command: next.command,
    status: "running"
  };
  livePatches.set(running, livePatches.get(next) ?? []);
  carrySpan(next, running);
  return update(story, {
    pending: story.pending.map(other => other === next ? running : other),
    ack: carryKept(story.ack, new Map([[next, running]]))
  });
};
/**
 * A run's fiber exited: with a message it is awaiting, on `awaiting` or behind an earlier message of
 * its queue, and without one it leaves. The next queued run of its group starts either way.
 *
 * @internal
 */
export const exited = (story, entry, held) => {
  const awaiting = held === undefined ? undefined : {
    command: entry.command,
    status: "awaiting",
    message: held.message,
    awaiting: held.awaiting
  };
  if (awaiting !== undefined) carrySpan(entry, awaiting);
  const pending = story.pending.flatMap(other => other !== entry ? [other] : awaiting === undefined ? [] : [awaiting]);
  const out = startNext(update(story, {
    pending
  }), entry);
  return awaiting === undefined ? out : release(out, awaiting);
};
/** Delivers the messages of `entry`'s group that can go now, in the order `schedule.deliverable` gives. */
const release = (story, entry) => {
  let out = story;
  for (;;) {
    const next = schedule.deliverable(toEntries(out.pending), toEntries([entry])[0], other => other.awaiting === undefined || other.awaiting.length === 0);
    if (next === undefined) return out;
    out = dispatch(update(out, {
      pending: out.pending.filter(other => other !== next.value)
    }), next.value.message);
  }
};
/**
 * Takes awaited queries off the awaiting runs, delivering what a wait that ends lets go.
 *
 * @internal
 */
export const settleWaits = (story, settled) => {
  let out = story;
  for (const entry of story.pending) {
    if (entry.awaiting === undefined || !entry.awaiting.some(settled) || !out.pending.includes(entry)) continue;
    const rest = {
      ...entry,
      awaiting: entry.awaiting.filter(awaited => !settled(awaited))
    };
    carrySpan(entry, rest);
    out = update(out, {
      pending: out.pending.map(other => other === entry ? rest : other),
      ack: carryKept(out.ack, new Map([[entry, rest]]))
    });
    if (rest.awaiting.length === 0) out = release(out, rest);
  }
  return out;
};
/**
 * A single or infinite query's `loaded` or `loadFailed`: unless `patched`, a live patch makes it throw,
 * and unless `waiting` too, it settles the query's entry for the waits on it, after its write.
 *
 * @internal
 */
export const settleStep = (story, step, name, patched, waiting, build) => {
  const entry = queryOf(story, step, name);
  const argsKey = argsAt(story, name).argsKey;
  if (!patched && argsKey !== undefined) {
    checkUnpatched(story, step, name, argsKey);
  }
  // A settle ends the walk a list's pending load more waits on, unless a walk is still running.
  const loaded = loadStep(waiting ? story : settlePending(story, name), step, name, build, patched);
  return patched || waiting ? loaded : settleWaits(loaded, awaited => awaited.name === name && Query.defOf(entry.query).argsKey(awaited.args) === argsKey);
};
/** The component's own queries, each with the entries it is at: one per args it returns now. */
function* currentEntries(story) {
  const bound = boundOf(story.component);
  if (bound === undefined) return;
  const context = bound.context(story.model, story.props, story.results);
  for (const query of bound.entries) {
    const current = context.argsOf(query.name);
    yield {
      query,
      entries: current.entries ?? (current.argsKey === undefined ? [] : [{
        args: current.args,
        argsKey: current.argsKey
      }])
    };
  }
}
/**
 * What a `Command.afterRefetch` run resolved with `result` waits for: the component's own queries,
 * at their current args, that its declared targets match, less the entries its `writes` store.
 *
 * @internal
 */
export const awaitedLoaders = (story, command, result) => {
  const budget = command.afterRefetch;
  if (command._tag !== "Effect" || budget === undefined || Duration.isZero(budget)) return [];
  if (boundOf(story.component) === undefined) return [];
  const written = (command.writes?.(result) ?? []).map(write => ({
    name: Query.defOf(write.query).name,
    argsKey: Query.defOf(write.query).argsKey(write.args)
  }));
  const out = [];
  for (const {
    entries,
    query
  } of currentEntries(story)) {
    const queryName = Query.defOf(query.query).name;
    for (const {
      args,
      argsKey
    } of entries) {
      if (!Query.invalidatesEntry(command, query.query, args)) continue;
      if (written.some(write => write.name === queryName && write.argsKey === argsKey)) continue;
      out.push({
        name: query.name,
        args
      });
    }
  }
  return out;
};
/**
 * Patches registered at issue, by query name and args key. As in the cache, only entries that
 * held a Success then register a patch; cold or failed entries don't delay settling.
 */
const livePatches = /*#__PURE__*/new WeakMap();
/** The component's own queries, at their current args, that `command`'s patches register on. */
const registeredPatches = (story, command) => {
  if (command.optimistic.length === 0) return [];
  const out = [];
  for (const {
    entries,
    query
  } of currentEntries(story)) {
    const result = story.results?.[query.name];
    const held = query.keyed ? Query.snapshotMapData(result)?.entries : undefined;
    for (const {
      args,
      argsKey
    } of entries) {
      const data = Query.snapshotData(held !== undefined ? held.get(argsKey) : result);
      if (data?.argsKey !== argsKey || data.result?._tag !== "Success") continue;
      if (!Query.invalidatesEntry({
        invalidates: [],
        optimistic: command.optimistic
      }, query.query, args)) continue;
      out.push({
        name: query.name,
        argsKey
      });
    }
  }
  return out;
};
/**
 * The running or queued Command whose optimistic patch is live on the entry of query `name` at
 * `argsKey`, if any.
 */
const patcherOf = (story, name, argsKey) => story.pending.find(entry => entry.status !== "awaiting" && livePatches.get(entry)?.some(patch => patch.name === name && patch.argsKey === argsKey) === true);
/**
 * Throws when a running or queued Command's optimistic patch is live on the entry of query `name`
 * at `argsKey`: the runtime settles no fetch there, so only a patched value can be written.
 */
const checkUnpatched = (story, step, name, argsKey) => {
  const patcher = patcherOf(story, name, argsKey);
  if (patcher !== undefined) {
    throw new Error(`${step}: "${name}" is under the optimistic patch of ${describe(patcher.command)} [${patcher.status}], and no fetch settles under a live patch. Resolve or fail it first, or write the patched value with \`{ patched: true }\`.`);
  }
};
/** @internal */
export const describe = command => `${command.name}(${JSON.stringify(MessageLog.encodeArgs(command.argsSchema, command.args))})`;
/** @internal */
export const isWaiting = entry => entry.awaiting !== undefined && entry.awaiting.length > 0;
/** @internal */
export const describePending = pending => pending.length === 0 ? "nothing" : pending.map(entry => `${describe(entry.command)} [${entry.status}${isWaiting(entry) ? ` on ${entry.awaiting.map(awaited => awaited.name).join(", ")}` : ""}]`).join(", ");
/** @internal */
export const matches = (target, entry) => {
  if (Command.isDefinition(target)) {
    return entry.command.name === Command.nameOf(target);
  }
  return entry.command.name === target.name && Equal.equals(entry.command.args, target.args);
};
/** @internal */
export const describeTarget = target => Command.isDefinition(target) ? Command.nameOf(target) : describe(target);
/** @internal */
export const findRunning = (story, target, step) => {
  const entry = story.pending.find(entry => entry.status === "running" && matches(target, entry));
  if (entry === undefined) {
    throw new Error(`${step}: no running ${describeTarget(target)}; pending: ${describePending(story.pending)}`);
  }
  return entry;
};
/** @internal */
export const dispatch = (story, message) =>
// `undefined` is a handler's "no message", and `Component.noop` a Command's or a mount's.
message === undefined || isNoop(message) ? story : apply(story, story.component.update(story.model, message, story.props, story.results, sharedReads.record(story.component, rootShared(sharedGiven.get(story))), collectedGiven.get(story)));
/** `node` and its ancestors in `root`, innermost first, or `undefined` when `node` isn't in `root`. */
const pathTo = (root, node) => {
  if (root === node) return [root];
  // An element's children, or the content a story shows under a child or an outlet.
  const children = root.children;
  if (children === undefined) return undefined;
  for (const child of children) {
    const path = pathTo(child, node);
    if (path !== undefined) {
      path.push(root);
      return path;
    }
  }
  return undefined;
};
/**
 * The one element `locator` matches in the record's view, or a throw naming the step.
 *
 * @internal
 */
export const findOne = (story, locator, step) => {
  const found = story.all(locator);
  if (found.length !== 1) {
    throw new Error(`${step}: ${found.length === 0 ? "nothing matches" : `${found.length} elements match`} ${locator.description}${found.length === 0 ? "; " + describeCandidates(story.root) : ""}`);
  }
  return found[0];
};
/**
 * The elements of a tree, one per line, for a failure message: what a locator could have matched.
 *
 * @internal
 */
export const describeCandidates = root => {
  const lines = Locator.elements(root).map(node => {
    const attrs = Object.entries(node.attrs ?? {}).flatMap(([name, value]) => value === undefined ? [] : [` ${name}=${JSON.stringify(value)}`]).join("");
    const text = Locator.textOf(node).replace(/\s+/g, " ").trim();
    return `<${node.tag}${attrs}>${text.length > 40 ? text.slice(0, 40) + "…" : text}`;
  });
  return lines.length === 0 ? "the view has no elements" : `elements:\n  ${lines.slice(0, 30).join("\n  ")}${lines.length > 30 ? `\n  … and ${lines.length - 30} more` : ""}`;
};
/**
 * `node` and its ancestors in the record's view, innermost first, or a throw when it isn't there.
 *
 * @internal
 */
export const ancestry = (story, node) => pathTo(story.view(), node) ?? [];
/** The innermost element on `path` with any layer for `event`, as on a host. */
const handlerOn = (path, event) => path.find(node => node._tag === "Element" && (Object.hasOwn(node.handlers, event) || (node.owned ?? []).some(layer => Object.hasOwn(layer.handlers, event))));
/** @internal */
export const tryFireNode = (story, node, event, payload, step, description) => {
  const handler = handlerOn(ancestry(story, node), event);
  if (handler === undefined) return undefined;
  // A scene runs its own component's layers: the element's handlers, and in an author's scene the
  // parts' layers it owns, wherever its view applied them. A headless child's layer needs the child's `update`.
  const own = "/" + story.component.definition.name;
  const owned = handler.owned ?? [];
  const layers = [...owned.filter(layer => layer.owner.path === own), handler].filter(layer => Object.hasOwn(layer.handlers, event));
  // `"always"` from any layer cancels, a child's included.
  const always = [...owned, handler].some(layer => layer.eventOptions[event]?.preventDefault === "always");
  if (layers.length === 0) {
    const owners = owned.filter(layer => Object.hasOwn(layer.handlers, event)).map(layer => layer.owner.path);
    return {
      error: `${step}: only ${owners.join(" and ")} handles "${event}" at ${description}. ` + `A scene doesn't run a headless child's update, and givenChild only sets the Model it renders: test what ${story.component.definition.name} does with the child's events with childEmit, or the interaction itself in a Play.`,
      prevented: always
    };
  }
  // Each layer runs once, in the runtime's order: its message decides whether its own
  // `preventDefault: true` cancels, then it's sent.
  let prevented = event === "submit" || always;
  let handled = false;
  let captured;
  let out = story;
  for (const layer of layers) {
    const message = handle(layer.handlers[event], payload);
    if (message === undefined) continue;
    handled = true;
    const options = layer.eventOptions[event];
    if (options?.preventDefault === true) prevented = true;
    if (options?.capturePointer === true && event === "pointerdown") {
      captured = handler;
    }
    // Every layer here is the scene's own component's, so each message is the scene's.
    out = dispatch(out, message);
  }
  return {
    story: out,
    prevented,
    handled,
    captured
  };
};
/**
 * Sends `event` to `node`, bubbling to the innermost element that handles it, and tells whether its default
 * was cancelled and whether a layer sent a message. Every element in a scene is the app's, so a `submit` is
 * always cancelled.
 *
 * @internal
 */
export const fireNode = (story, node, event, payload, step, description) => {
  const fired = tryFireNode(story, node, event, payload, step, description);
  if (fired === undefined) {
    throw new Error(`${step}: nothing handles "${event}" at ${description}`);
  }
  if ("error" in fired) throw new Error(fired.error);
  return fired;
};
// ---------------------------------------------------------------------------
// the acknowledgement rule
// ---------------------------------------------------------------------------
/**
 * A value as a failure message shows it, encoded as the log encodes it: by `schema` with every
 * `Schema.Redacted` redacted, and a part that fails to encode a placeholder, so a secret never reaches
 * the message.
 *
 * @internal
 */
export const show = (schema, value) => JSON.stringify(schema === undefined ? MessageLog.structural(value) : MessageLog.encodeArgs(schema, value));
const describeEvent = (story, event) => show(story.component.events, event);
const describeSend = send => `${show(send.owner.receives, send.message)} to the owner ${sharedReads.keyOf(send.owner).name}`;
/** Whether a Command's mode lets a message arrive while it runs: what such a mode is for. */
const exempt = entry => entry.command._tag === "Stream" || entry.command.mode === "switch" || entry.command.mode === "queue";
const settleHint = entry => entry.status === "awaiting" ? `end its wait with loaded or loadFailed on ${(entry.awaiting ?? []).map(awaited => `"${awaited.name}"`).join(", ")}, or waitExpired` : entry.command._tag === "Stream" ? "settle it with next, end or fail" : "settle it with resolve or fail";
/**
 * The entries of the component's enabled queries that hold no result at their current args: what
 * `h.queries` opens as `Initial`, waiting.
 *
 * @internal
 */
export const unloaded = story => {
  const out = [];
  for (const {
    entries,
    query
  } of currentEntries(story)) {
    const result = story.results?.[query.name];
    const held = query.keyed ? Query.snapshotMapData(result)?.entries : undefined;
    const def = Query.defOf(query.query);
    for (const {
      args,
      argsKey
    } of entries) {
      const data = Query.snapshotData(query.keyed ? held?.get(argsKey) : result);
      if (data?.argsKey === argsKey && data.result !== undefined) continue;
      out.push({
        name: query.name,
        argsKey,
        label: query.keyed ? ` at ${def.logKey(args, argsKey)}` : ""
      });
    }
  }
  return out;
};
/**
 * The query entries a step can settle now: `load` for one with no result or that a wait is on, and
 * `more` for a pending load more that holds pages, with the pages `held` on an infinite query. None
 * under a live patch, where no fetch settles.
 *
 * @internal
 */
export function* settleable(story) {
  const missing = unloaded(story);
  const awaited = story.pending.flatMap(entry => entry.awaiting ?? []);
  for (const {
    entries,
    query
  } of currentEntries(story)) {
    const name = query.name;
    const def = Query.defOf(query.query);
    for (const {
      args,
      argsKey
    } of entries) {
      if (patcherOf(story, name, argsKey) !== undefined) continue;
      const load = missing.some(entry => entry.name === name && entry.argsKey === argsKey) || awaited.some(entry => entry.name === name && def.argsKey(entry.args) === argsKey);
      const stored = storedAt(story, name, argsKey);
      const more = story.loadingMore.includes(name) && Option.isSome(stored);
      if (load || more) {
        const held = def.list === undefined || Option.isNone(stored) ? 0 : stored.value.value.length;
        yield {
          query,
          args,
          load,
          more,
          held
        };
      }
    }
  }
}
/**
 * A mount as a failure message shows it: its name, and its args encoded by their Schema, as the log
 * would, a redacted value included.
 *
 * @internal
 */
export const describeMount = mount => `${mount.name}(${JSON.stringify(MessageLog.encodeArgs(mount.argsSchema, mount.args))})`;
/** Mounts that started and that nothing acknowledged. */
const unacknowledgedMounts = story => story.ack.mounts.flatMap(live => live.acknowledged ? [] : [`the mount ${describeMount(live.mount)} on <${live.element.tag}> started: end it with mounted, or acknowledge it running with expectMount`]);
/** Whether a `keepPending` step marked the query entry. */
const isKept = (story, entry) => story.ack.keptQueries.some(kept => kept.name === entry.name && kept.argsKey === entry.argsKey);
/** The entries of enabled queries with no result that no `keepPending` marked. */
const unkept = story => unloaded(story).filter(entry => !isKept(story, entry));
const missingQueries = entries => entries.map(entry => `the query "${entry.name}" has no result${entry.label}: load it with loaded or loadFailed, or keep it with keepPending("${entry.name}")`);
/**
 * What blocks a message step until it settles or `keepPending` marks it: Commands, load mores by
 * name, and query entries with no result.
 *
 * @internal
 */
export const blocking = story => ({
  commands: story.pending.filter(entry => !exempt(entry) && !story.ack.kept.includes(entry)),
  more: story.loadingMore.filter(name => !story.ack.keptMore.includes(name)),
  queries: unkept(story)
});
/** Work in flight that blocks a message step: what nothing settled, kept or exempts. */
const inFlight = story => {
  const {
    commands,
    more,
    queries
  } = blocking(story);
  return [...commands.map(entry => `${describe(entry.command)} [${entry.status}] is pending: ${settleHint(entry)}, or keep it with keepPending`), ...more.map(name => `a load more of "${name}" is pending: settle it with loadedMore or loadMoreFailed, or keep it with keepPending("${name}")`), ...missingQueries(queries), ...unacknowledgedMounts(story)];
};
/** Every pending Command and load more, kept or exempt included: what the end of a test and `given` can't leave. */
const allPending = story => [...story.pending.map(entry => `${describe(entry.command)} [${entry.status}] is pending: ${settleHint(entry)}`), ...story.loadingMore.map(name => `a load more of "${name}" is pending: settle it with loadedMore or loadMoreFailed`)];
/** Outputs no step acknowledged yet. */
const outputs = story => [...story.emitted.map(event => `${describeEvent(story, event)} was emitted: acknowledge it with emitted`), ...story.sent.map(send => `${describeSend(send)} was sent: acknowledge it with sent`), ...(story.ack.ignored ? ["the last interaction produced no message: acknowledge it with expectIgnored"] : [])];
/** @internal */
export const report = (step, what, problems) => {
  if (problems.length > 0) {
    throw new Error(`${step}: ${what}:\n  - ${problems.join("\n  - ")}`);
  }
};
/**
 * The checks before a step. A message step throws on work in flight and on outputs nothing acknowledged;
 * any other acting step on the outputs only.
 *
 * @internal
 */
export const checkBefore = (story, step, kind) => report(step, "earlier work isn't settled or acknowledged", kind === "message" ? [...inFlight(story), ...outputs(story)] : outputs(story));
/**
 * The check at the end of `make`: nothing pending, kept or exempt included, no load more, no query with no
 * result unless it was kept, and no output left unacknowledged.
 *
 * @internal
 */
export const checkEnd = (story, step) => report(step, "the test ends with work not settled or acknowledged", [...allPending(story), ...missingQueries(unkept(story)), ...unacknowledgedMounts(story), ...outputs(story)]);
/**
 * `given` after an acting step: it throws rather than discard what's pending or unacknowledged, a query
 * with no result included.
 *
 * @internal
 */
export const checkGiven = (story, step) => report(step, "given would discard work not settled or acknowledged", [...allPending(story), ...unacknowledgedMounts(story), ...outputs(story)]);
/**
 * `given` after an acting step, once it made `after`: it throws when an entry of an enabled query that
 * had no result, kept or not, is gone without one, as when the given Model or props disable the query or
 * move its args. An entry still waiting, or one `given` loaded, isn't discarded.
 *
 * @internal
 */
export const checkGivenQueries = (before, after, step) => {
  // An entry `after` still has is waiting or holds the result `given` loaded.
  const current = new Set(Array.from(currentEntries(after)).flatMap(({
    entries,
    query
  }) => entries.map(({
    argsKey
  }) => query.name + "\u0000" + argsKey)));
  report(step, "given would discard work not settled or acknowledged", unloaded(before).flatMap(({
    argsKey,
    label,
    name
  }) => current.has(name + "\u0000" + argsKey) ? [] : [`the query "${name}" has no result${label}, and given would drop it: load it with loaded or loadFailed first, or give its result to given`]));
};
/**
 * Marks what `target` names so it stops blocking message steps: every pending Command it matches, or a
 * query's entries with no result, or its pending load more. Throws when nothing pending matches.
 *
 * @internal
 */
export const keep = (story, target, step) => {
  if (typeof target === "string") {
    queryOf(story, step, target);
    const more = story.loadingMore.includes(target) && !story.ack.keptMore.includes(target);
    const missing = unloaded(story).filter(entry => entry.name === target && !isKept(story, entry));
    if (!more && missing.length === 0) {
      throw new Error(`${step}: the query "${target}" has a result at its args and no load more pending`);
    }
    return update(story, {
      ack: {
        ...story.ack,
        keptMore: more ? [...story.ack.keptMore, target] : story.ack.keptMore,
        keptQueries: [...story.ack.keptQueries, ...missing.map(({
          argsKey,
          name
        }) => ({
          name,
          argsKey
        }))]
      }
    });
  }
  const matched = story.pending.filter(entry => matches(target, entry));
  if (matched.length === 0) {
    throw new Error(`${step}: no ${describeTarget(target)} is pending; pending: ${describePending(story.pending)}`);
  }
  return update(story, {
    ack: {
      ...story.ack,
      kept: [...story.ack.kept, ...matched.filter(entry => !story.ack.kept.includes(entry))]
    }
  });
};
/**
 * Acknowledges the oldest unacknowledged events, after checking they are `events`, in order, compared
 * with the component's `events` Schema.
 *
 * @internal
 */
export const acknowledgeEmitted = (story, events, step) => {
  const same = Schema.toEquivalence(story.component.events);
  const oldest = story.emitted.slice(0, events.length);
  if (events.length === 0 || oldest.length < events.length || !oldest.every((event, i) => same(event, events[i]))) {
    throw new Error(`${step}: expected ${events.length === 0 ? "at least one event" : events.map(event => describeEvent(story, event)).join(", ")}; unacknowledged: ${story.emitted.length === 0 ? "nothing" : story.emitted.map(event => describeEvent(story, event)).join(", ")}`);
  }
  return update(story, {
    emitted: story.emitted.slice(events.length)
  });
};
/**
 * Acknowledges the oldest unacknowledged send, after checking it went to `owner` with `message`, compared
 * with the owner's `receives` Schema.
 *
 * @internal
 */
export const acknowledgeSent = (story, owner, message, step) => {
  const oldest = story.sent[0];
  const receives = owner.receives;
  const matched = oldest !== undefined && sharedReads.keyOf(oldest.owner) === sharedReads.keyOf(owner) && Schema.toEquivalence(receives)(oldest.message, message);
  if (!matched) {
    throw new Error(`${step}: expected ${describeSend({
      owner,
      message
    })}; unacknowledged: ${story.sent.length === 0 ? "nothing" : story.sent.map(describeSend).join(", ")}`);
  }
  return update(story, {
    sent: story.sent.slice(1)
  });
};
/** Each run's span, fixed when it is issued. */
const spans = /*#__PURE__*/new WeakMap();
const carrySpan = (from, to) => {
  const span = spans.get(from);
  if (span !== undefined) spans.set(to, span);
};
const hex = (n, width) => n.toString(16).padStart(width, "0");
/** The `seq`th run's span: in its parent's trace when it continues one, else in a trace of its own. */
const makeSpan = (command, seq) => ({
  traceId: command.parentSpan?.traceId ?? hex(seq, 32),
  spanId: hex(seq, 16),
  sampled: command.parentSpan?.sampled ?? true
});
/**
 * The span a pending run's mappings receive.
 *
 * @internal
 */
export const spanOf = entry => spans.get(entry) ?? makeSpan(entry.command, 0);
// Pending Commands are stored with their Source erased; `findRunning` matched `target`, so
// `result` is the Source of this entry's Command.
/** @internal */
export const resolveWith = (entry, result) => entry.command.resolve(result, spanOf(entry));
/** @internal */
export const failWith = (entry, error) => entry.command.reject(error, spanOf(entry));
/** @internal */
export const findStream = (story, target, step) => {
  const entry = findRunning(story, target, step);
  if (entry.command._tag !== "Stream") {
    throw new Error(`${step}: ${describe(entry.command)} is not a stream Command`);
  }
  return entry;
};
/** @internal */
export const rootParts = (component, model, props, lookup) => {
  const shared = sharedGiven.get(lookup);
  const given = childModels.get(lookup);
  const resolve = (value, owner, owners) => {
    while (childOf.isComposed(value)) {
      const child = value.child;
      const owned = child.component;
      const at = {
        path: owner.path + "/" + segment(child),
        depth: owner.depth + 1
      };
      const ownedModel = given?.has(at.path) ? given.get(at.path) : owned.init(child.props).model;
      const [parts, inner, below] = resolve(owned.parts(ownedModel, child.props, {
        owner: at,
        shared: sharedLookup(shared, owners)
      }), at, ownersBelow(shared, owners, owned, ownedModel, child.props));
      value = value.parts(parts);
      owner = inner;
      owners = below;
    }
    return [value, owner, owners];
  };
  const owner = {
    path: "/" + component.definition.name,
    depth: 0
  };
  const collected = collectedGiven.get(lookup);
  return resolve(component.parts(model, props, {
    owner,
    shared: rootShared(shared),
    collected
  }), owner, ownersBelow(shared, noOwners, component, model, props, collected))[0];
};
/**
 * A headless component with `view` as its consumer, as a component a story
 * can run. `view` has no messages of its own, so every handler that runs is
 * a layer of the component's parts: `fireNode` runs the layers whose owner is
 * the story's component, wherever the view applied them.
 *
 * @internal
 */
export const withView = (component, view, elements) => {
  const owner = {
    path: "/" + component.definition.name,
    depth: 0
  };
  return Object.assign(Object.create(component), {
    view: (model, props, running, queries, _path, shared, lazy, collected) => {
      const h = View.makeHelper(props, elements ?? component.elements, running, owner.path, lazy);
      // Only `expectLazyReused` passes a store and discards it after two renders.
      const lazies = lazy?.lazy;
      lazies?.begin();
      return View.toNode(childOf.expand(component.parts(model, props, {
        owner,
        running,
        queries,
        shared,
        collected
      }), parts => view(parts, h)));
    }
  });
};
/**
 * A component whose story passed `slots`: the content shows where its view places each slot.
 *
 * @internal
 */
export const withSlots = (component, slots, elements) => {
  const made = Object.create(component);
  storySlots.set(made, slots(View.makeHelper({}, elements ?? component.elements, undefined, "/" + component.definition.name)));
  return made;
};
/**
 * The children declared in a view, with the ones an expansion replaced.
 *
 * @internal
 */
export const children = (view, component) => [...(expandedChildren.get(view) ?? []), ...shownNodes(view)].filter(node => node._tag === "Child" && (component === undefined || node.component === component));
/**
 * `node` and the nodes below it, as a story shows them: the content it expanded under a child or an
 * outlet, or, in a view it didn't expand, what a child's slots were passed.
 */
const shownNodes = function* (node) {
  yield node;
  const shown = node.children;
  if (shown !== undefined) {
    for (const child of shown) yield* shownNodes(child);
  } else if (node._tag === "Child") {
    for (const child of View.slotNodes(node)) yield* shownNodes(child);
  }
};
/**
 * Whether `child` was declared from `component`: the component itself, a provided copy of it, the lazy
 * component or the feature service.
 */
const isChildOf = (child, component) => {
  if (child.component === component) return true;
  const definition = child.component.definition;
  return definition !== undefined && definition === component.definition;
};
/**
 * The one child of `component` with `key`: a string matches a child rendered with that key, and no key a
 * child rendered without one.
 *
 * @internal
 */
export const findChild = (view, component, key, step) => {
  const all = occurrences.get(view) ?? children(view).map(child => ({
    child,
    path: undefined,
    scope: undefined
  }));
  const found = all.filter(({
    child
  }) => isChildOf(child, component) && child.key === (key ?? ""));
  if (found.length === 1) return found[0];
  const name = childName(component);
  const which = key === undefined ? "without a key" : `with key "${key}"`;
  if (found.length === 0) {
    throw new Error(`${step}: no child ${name} ${which}; children: ${all.map(({
      child
    }) => segment(child)).join(", ")}`);
  }
  const owners = found.flatMap(({
    child
  }) => child.owner === undefined ? [] : [child.owner.path]);
  throw new Error(owners.length === 0 ? `${step}: ${found.length} children ${name} ${which}: give each one its own key` : `${step}: ${found.length} children ${name} ${which}, declared with p.child by ${owners.join(" and ")}. A scene can't choose between the children that one component owns in several places`);
};
//# sourceMappingURL=story.js.map