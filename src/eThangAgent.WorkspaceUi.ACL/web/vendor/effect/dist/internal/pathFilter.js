import { hasProperty } from "../Predicate.js";
/** @internal */
export const TypeId = "~effect/PathFilter";
/** @internal */
export const isFilter = u => hasProperty(u, TypeId);
/**
 * Splits a `/`-separated scope into segments; an empty, `.` or `..` segment
 * is a defect.
 *
 * @internal
 */
export const splitScope = scope => {
  if (scope === "") {
    return [];
  }
  const segments = scope.split("/");
  for (const segment of segments) {
    if (segment === "" || segment === "." || segment === "..") {
      throw new Error(`PathFilter scope must not contain empty, "." or ".." segments: ${scope}`);
    }
  }
  return segments;
};
const incrementals = /*#__PURE__*/new WeakMap();
/**
 * Registers how to evaluate `matcher` incrementally. The incremental form
 * must agree with `match` and `matchesBelow`.
 *
 * @internal
 */
export const register = (matcher, incremental) => {
  incrementals.set(matcher, incremental);
  return matcher;
};
/**
 * Evaluates a matcher against scope-relative path strings.
 *
 * @internal
 */
export const fromMatcher = (matcher, directory = true) => ({
  initial: "",
  step: (path, name) => path === "" ? name : `${path}/${name}`,
  accepts: (path, isDirectory) => matcher.match(path, isDirectory),
  matchesBelow: path => matcher.matchesBelow === undefined || matcher.matchesBelow(path),
  directory
});
// A rule's position relative to its scope: `depth` scope segments entered,
// where `depth === scope.length` is the scope directory itself.
class Pending {
  depth;
  constructor(depth) {
    this.depth = depth;
  }
}
// Disjoint from the scope, or below a link the rule may not follow: the rule
// can never apply below.
const outside = /*#__PURE__*/new Pending(-1);
// An inherited baseline dropped below a link: the children start excluded,
// whatever the filter's default.
const linkBaseline = -2;
const compileRule = rule => {
  const pending = [];
  for (let depth = 0; depth <= rule.scope.length; depth++) {
    pending.push(new Pending(depth));
  }
  return {
    include: rule._tag === "Include",
    inherit: rule.subtree === "inherit",
    barrier: rule.subtree === "barrier",
    directoryOnly: rule.directoryOnly,
    scope: rule.scope,
    incremental: incrementals.get(rule.matcher) ?? fromMatcher(rule.matcher),
    pending
  };
};
const advance = (rule, state, name, explicit) => {
  const step = explicit ? rule.incremental.stepExplicit : rule.incremental.step;
  if (!(state instanceof Pending)) {
    return step === undefined ? outside : step(state, name);
  }
  if (state === outside) {
    return outside;
  }
  if (state.depth < rule.scope.length) {
    return rule.scope[state.depth] === name ? rule.pending[state.depth + 1] : outside;
  }
  return step === undefined ? outside : step(rule.incremental.initial, name);
};
const accepted = (rule, state, directory) => !(state instanceof Pending) && (directory || !rule.directoryOnly) && rule.incremental.accepts(state, directory);
// Whether the rule may match a strict descendant of the state's directory
const reachable = (rule, state) => {
  if (!(state instanceof Pending)) {
    return rule.incremental.matchesBelow(state);
  }
  if (state === outside) {
    return false;
  }
  return state.depth < rule.scope.length || rule.incremental.matchesBelow(rule.incremental.initial);
};
// The child names through which the rule can match, if finitely many
const literals = (rule, state) => {
  if (state instanceof Pending && state.depth < rule.scope.length) {
    return [rule.scope[state.depth]];
  }
  return rule.incremental.literals?.(state instanceof Pending ? rule.incremental.initial : state);
};
const isUnlisted = name => name === "." || name === "..";
const prunedBelow = {
  prune: true,
  reached: false,
  candidates: []
};
const make = (rules, defaultExcluded) => {
  const compiled = rules.map(compileRule);
  const excluded = decision => decision >= 0 ? !compiled[decision].include : decision === linkBaseline || defaultExcluded;
  // Descendants start from `inherited`. An included baseline keeps them, so
  // the directory must be listed; an excluded one only gives way to a later
  // inclusion that can match below.
  const below = (states, inherited) => {
    if (!excluded(inherited)) {
      return {
        prune: false,
        reached: inherited >= 0,
        candidates: undefined
      };
    }
    let reached = false;
    let candidates = [];
    for (let i = Math.max(inherited + 1, 0); i < compiled.length; i++) {
      const rule = compiled[i];
      if (!rule.include || !reachable(rule, states[i])) {
        continue;
      }
      reached = true;
      const names = candidates && literals(rule, states[i]);
      candidates = names && candidates.concat(names.filter(name => !isUnlisted(name)));
    }
    return {
      prune: !reached,
      reached,
      candidates: reached ? candidates : []
    };
  };
  const step = (state, name, directory, link) => {
    if (state.barrier !== -1) {
      return {
        state,
        decision: state.barrier,
        excluded: true,
        ...prunedBelow
      };
    }
    const next = new Array(compiled.length);
    let decision = state.inherited;
    let inherited = state.inherited;
    for (let i = 0; i < compiled.length; i++) {
      const rule = compiled[i];
      const value = advance(rule, state.rules[i], name, false);
      next[i] = value;
      if (accepted(rule, value, directory)) {
        // A fresh `inherit` hit passes down only if it changes the running
        // decision, as BuildKit's `MatchesUsingParentResults` does. Here
        // `decision` is the highest hit below `i`.
        if (rule.inherit && i > inherited && rule.include === excluded(decision)) {
          inherited = i;
        }
        // `i` only grows, but an inherited hit may outrank it
        if (i > decision) {
          decision = i;
        }
      }
    }
    const rule = compiled[decision];
    const isExcluded = excluded(decision);
    if (isExcluded && rule?.barrier) {
      return {
        state: {
          rules: next,
          inherited,
          barrier: decision
        },
        decision,
        excluded: true,
        ...prunedBelow
      };
    }
    let children = next;
    if (link) {
      // Inclusions follow the link only through explicit segments, exclusions
      // keep applying to every path
      children = compiled.map((rule, i) => rule.include ? advance(rule, state.rules[i], name, true) : next[i]);
      // An inherited inclusion passes into the link only from an explicit hit
      // on the link itself
      if (inherited >= 0 && compiled[inherited].include && !(inherited !== state.inherited && accepted(compiled[inherited], children[inherited], directory))) {
        inherited = linkBaseline;
      }
    }
    return {
      state: {
        rules: children,
        inherited,
        barrier: -1
      },
      decision,
      excluded: isExcluded,
      ...below(children, inherited)
    };
  };
  const initial = {
    rules: compiled.map(rule => rule.pending[0]),
    inherited: -1,
    barrier: -1
  };
  return {
    initial,
    root: below(initial.rules, -1),
    needsDirectory: compiled.some(rule => rule.directoryOnly || rule.incremental.directory),
    step,
    excluded
  };
};
const evaluators = /*#__PURE__*/new WeakMap();
/**
 * The evaluator for a rule filter, built once per filter. Restrictions are
 * evaluated as separate filters.
 *
 * @internal
 */
export const evaluator = filter => {
  let evaluator = evaluators.get(filter);
  if (evaluator === undefined) {
    evaluator = make(filter.rules, filter.default === "exclude");
    evaluators.set(filter, evaluator);
  }
  return evaluator;
};
/**
 * The rule filters a path must pass: the filter itself, then its
 * restrictions.
 *
 * @internal
 */
export const leaves = filter => [filter, ...filter.restrictions];
/**
 * Evaluates root-relative segments, treating every ancestor as a directory,
 * and returns the deciding rule's index, or a negative number for none.
 *
 * @internal
 */
export const evaluate = (evaluator, segments, directory) => {
  let state = evaluator.initial;
  let decision = -1;
  for (let i = 0; i < segments.length; i++) {
    const visit = evaluator.step(state, segments[i], i < segments.length - 1 || directory, false);
    decision = visit.decision;
    if (visit.state.barrier !== -1) {
      return decision;
    }
    state = visit.state;
  }
  return decision;
};
//# sourceMappingURL=pathFilter.js.map