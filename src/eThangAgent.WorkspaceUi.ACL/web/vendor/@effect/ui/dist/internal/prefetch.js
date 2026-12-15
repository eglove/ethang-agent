/**
 * `Router.prefetch` on the runtime: an instance's declaration, the walk of the pages it names and
 * the check after the navigation settles. Only the Router imports it, and gives it to the runtime through
 * its hooks, so an app without a Router doesn't ship it.
 *
 * @internal
 */
import * as Context from "effect/Context";
import * as Option from "effect/Option";
import * as Feature from "../Feature.js";
import * as View from "../View.js";
import * as lazy from "./lazy.js";
import * as queryCore from "./queryCore.js";
import { keyOf } from "./shared.js";
/** An intent is dropped when the declaration ran for the same printed route within this time. */
const intentGuardMillis = 30_000;
/**
 * Registers an instance's declaration with the Router. `declared` holds the latest `subscriptions`
 * run's map. The returned function unregisters it.
 *
 * @internal
 */
export const declare = (register, problems, runtime, inst, declared) => {
  // The printed routes the declaration ran for, and when.
  const ran = new Map();
  return register({
    routes: () => declared.declaration.routes,
    run: (route, intent) => {
      if (inst.closed || inst.failure !== undefined) return undefined;
      const now = runtime.now();
      for (const [key, at] of ran) {
        if (now - at >= intentGuardMillis) ran.delete(key);
      }
      const printed = declared.declaration.routes.print(route);
      if (intent && ran.has(printed)) return undefined;
      ran.set(printed, now);
      return runDeclaration(problems, runtime, inst, declared.declaration, route, intent);
    }
  });
};
/**
 * Runs a declaration for a route in the declarer's context: every page is walked and its queries
 * prefetched. A navigation gets the check to run once it settles.
 */
const runDeclaration = (problems, runtime, inst, declaration, route, intent) => {
  // A declarer whose own Layer is still building, or failed, sees none of its queries yet.
  const envCtx = inst.env.ctx;
  if (envCtx === undefined) return undefined;
  const handler = declaration.map[route._tag];
  if (handler === undefined) return undefined;
  let pages;
  try {
    pages = handler(route);
  } catch (error) {
    runtime.report(prefetchThrew(problems, inst, `Router.prefetch ${route._tag}`, error));
    return undefined;
  }
  if (intent) {
    for (const page of pages) walkPage(problems, runtime, inst, envCtx, page);
    return undefined;
  }
  const since = runtime.since();
  const walked = pages.map(page => walkPage(problems, runtime, inst, envCtx, page));
  // Records the watches of the instances created from here until the check ends.
  const end = runtime.record();
  return {
    settled: () => {
      try {
        checkPrefetch(problems, runtime, inst, walked, since);
      } finally {
        end();
      }
    },
    dropped: end
  };
};
const prefetchThrew = (problems, inst, page, error) => new problems.PrefetchThrew({
  message: `${inst.path}: ${page} threw while Router.prefetch walked it, so the rest of its walk was skipped`,
  path: inst.path,
  page,
  error
});
/**
 * Walks one page with no instance: `init` with its props, its Commands discarded, then what its
 * queries would watch first, then its initial view, recursing into component children. A throw stops
 * the page's walk. The declarer is unaffected.
 */
const walkPage = (problems, runtime, inst, envCtx, page) => {
  const component = page.component;
  const walked = {
    name: component.definition.name,
    entries: new Map()
  };
  const visit = (component, props, provided) => {
    // Behind a `provide`, a query the declarer can't see may be given below it: the skip is silent.
    const behind = provided || component.layer !== undefined;
    const model = component.init(props).model;
    const bound = queryCore.boundOf(component);
    if (bound !== undefined) {
      const context = bound.context(model, props, undefined);
      for (const field of bound.entries) {
        const current = context.argsOf(field.name);
        const entries = current.entries ?? (current.argsKey === undefined ? [] : [{
          args: current.args,
          argsKey: current.argsKey
        }]);
        if (entries.length === 0) continue;
        const def = queryCore.loaded.defOf(field.query);
        const fetcher = Context.getOption(envCtx, field.query);
        if (Option.isNone(fetcher)) {
          if (!behind) {
            runtime.report(new problems.PrefetchQueryNotProvided({
              message: `${inst.path}: Router.prefetch skipped the query ${JSON.stringify(def.name)} of ${component.definition.name}, because the declaring component can't see it. Provide it at the declarer.`,
              path: inst.path,
              page: walked.name,
              query: def.name
            }));
          }
          continue;
        }
        for (const entry of entries) {
          runtime.cache().prefetch(def, entry.args, fetcher.value);
          walked.entries.set(runtime.entryKey(def.name, entry.argsKey), {
            query: def.name,
            logKey: def.logKey(entry.args, entry.argsKey)
          });
        }
      }
    }
    const visitNode = node => {
      switch (node._tag) {
        case "Text":
        case "Outlet":
          return;
        case "Element":
          for (const child of node.children) visitNode(child);
          return;
        case "Child":
          // What the parent passed for the child's slots is the parent's, whether the child places it.
          for (const child of View.slotNodes(node)) visitNode(child);
          // A feature has no implementation until its Layer is built.
          if (Feature.isService(node.component)) return;
          // A headless child's view is a closure over its parts, which this walk doesn't run.
          if (node.view !== undefined) return;
          const resolved = lazy.componentOf(node.component);
          return resolved === undefined ? undefined : visit(resolved, node.props, behind);
      }
    };
    visitNode(component.view(model, props, undefined, undefined, undefined, shared));
  };
  // A page that reads shared state reads the owners above the declarer: the walk doesn't run the
  // closures of the headless components in the page, owners among them.
  const shared = (owner, optional) => {
    const key = keyOf(owner);
    for (let at = inst; at !== undefined; at = at.parent) {
      if (keyOf(at.component.definition) === key) return at.shares;
    }
    if (optional === true) return undefined;
    throw new Error(`${key.name} isn't above ${inst.path}, so its shared state can't be read`);
  };
  try {
    visit(component, page.props, false);
  } catch (error) {
    runtime.report(prefetchThrew(problems, inst, component.definition.name, error));
  }
  return walked;
};
/**
 * Checks prefetch declarations after navigation settles, matching pages by component name.
 * Reports unmounted pages and checks new instances against their recorded watches; older
 * instances are skipped. Skips the entire check if a Layer build begun since navigation failed.
 *
 * Walks the tree only for pages with no new instance, at most once per check.
 */
const checkPrefetch = (problems, runtime, inst, pages, since) => {
  if (runtime.lastFailedBuild() > since.build) return;
  const fresh = new Map();
  for (const at of runtime.recorded) {
    if (at.closed || at.born <= since.born) continue;
    const found = fresh.get(at.component.definition.name);
    if (found === undefined) fresh.set(at.component.definition.name, [at]);else found.push(at);
  }
  let mounted;
  const mountedNames = () => {
    if (mounted !== undefined) return mounted;
    const names = new Set();
    const collect = at => {
      if (at.closed) return;
      names.add(at.component.definition.name);
      for (const child of at.children) collect(child);
    };
    collect(runtime.root());
    return mounted = names;
  };
  for (const page of pages) {
    const found = fresh.get(page.name);
    if (found === undefined) {
      // Older than the navigation, it is skipped. None at all is reported.
      if (mountedNames().has(page.name)) continue;
      runtime.report(new problems.PrefetchPageNotMounted({
        message: `${inst.path}: Router.prefetch declared the page ${page.name}, and none was mounted`,
        path: inst.path,
        page: page.name
      }));
      continue;
    }
    // Every instance below a fresh one is fresh too, so its watches were recorded.
    const watched = new Set();
    const gather = at => {
      if (at.watched !== undefined) {
        for (const key of at.watched) watched.add(key);
      }
      for (const child of at.children) gather(child);
    };
    for (const at of found) gather(at);
    for (const [key, entry] of page.entries) {
      if (watched.has(key)) continue;
      runtime.report(new problems.PrefetchEntryNotWatched({
        message: `${inst.path}: Router.prefetch fetched ${entry.logKey} for ${page.name}, and the page never watched it`,
        path: inst.path,
        page: page.name,
        query: entry.query,
        logKey: entry.logKey
      }));
    }
  }
};
//# sourceMappingURL=prefetch.js.map