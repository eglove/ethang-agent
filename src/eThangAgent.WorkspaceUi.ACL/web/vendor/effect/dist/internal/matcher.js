import { dual, identity } from "../Function.js";
import * as Option from "../Option.js";
import { pipeArguments } from "../Pipeable.js";
import * as Result from "../Result.js";
import * as InternalRecord from "./record.js";
/** @internal */
export const TypeId = "~effect/Match/Matcher";
const TypeMatcherProto = {
  [TypeId]: {
    _input: identity,
    _filters: identity,
    _remaining: identity,
    _result: identity,
    _return: identity,
    _args: identity
  },
  _tag: "TypeMatcher",
  add(_case) {
    return makeTypeMatcher(this.select, [...this.cases, _case], this.forwardArgs);
  },
  pipe() {
    return pipeArguments(this, arguments);
  }
};
function makeTypeMatcher(select, cases, forwardArgs) {
  const matcher = Object.create(TypeMatcherProto);
  matcher.select = select;
  matcher.cases = cases;
  matcher.forwardArgs = forwardArgs;
  return matcher;
}
const ValueMatcherProto = {
  [TypeId]: {
    _input: identity,
    _filters: identity,
    _result: identity,
    _return: identity,
    _flavor: identity
  },
  _tag: "ValueMatcher",
  add(_case) {
    if (Result.isSuccess(this.value)) {
      return this;
    }
    if (_case._tag === "When" && _case.guard(this.provided) === true) {
      return makeValueMatcher(this.provided, Result.succeed(_case.evaluate(this.provided)));
    } else if (_case._tag === "Not" && _case.guard(this.provided) === false) {
      return makeValueMatcher(this.provided, Result.succeed(_case.evaluate(this.provided)));
    }
    return this;
  },
  pipe() {
    return pipeArguments(this, arguments);
  }
};
function makeValueMatcher(provided, value) {
  const matcher = Object.create(ValueMatcherProto);
  matcher.provided = provided;
  matcher.value = value;
  return matcher;
}
const makeWhen = (guard, evaluate) => ({
  _tag: "When",
  guard,
  evaluate
});
const makeNot = (guard, evaluate) => ({
  _tag: "Not",
  guard,
  evaluate
});
const matches = (_case, input) => _case.guard(input) === (_case._tag === "When");
const makePredicate = pattern => {
  if (typeof pattern === "function") {
    return pattern;
  } else if (Array.isArray(pattern)) {
    const predicates = pattern.map(makePredicate);
    const len = predicates.length;
    return u => {
      if (!Array.isArray(u) || u.length < len) {
        return false;
      }
      for (let i = 0; i < len; i++) {
        if (predicates[i](u[i]) === false) {
          return false;
        }
      }
      return true;
    };
  } else if (pattern !== null && typeof pattern === "object") {
    const keysAndPredicates = InternalRecord.ownEnumerableKeys(pattern).map(key => [key, makePredicate(pattern[key])]);
    const len = keysAndPredicates.length;
    return u => {
      if (typeof u !== "object" || u === null) {
        return false;
      }
      for (let i = 0; i < len; i++) {
        const [key, predicate] = keysAndPredicates[i];
        if (!(key in u) || predicate(u[key]) === false) {
          return false;
        }
      }
      return true;
    };
  }
  return u => u === pattern;
};
const makeOrPredicate = patterns => {
  const predicates = patterns.map(makePredicate);
  const len = predicates.length;
  return u => {
    for (let i = 0; i < len; i++) {
      if (predicates[i](u) === true) {
        return true;
      }
    }
    return false;
  };
};
const makeAndPredicate = patterns => {
  const predicates = patterns.map(makePredicate);
  const len = predicates.length;
  return u => {
    for (let i = 0; i < len; i++) {
      if (predicates[i](u) === false) {
        return false;
      }
    }
    return true;
  };
};
/** @internal */
export const type = () => makeTypeMatcher(identity, [], false);
/** @internal */
export const fn = select => makeTypeMatcher(select, [], true);
/** @internal */
export const value = i => makeValueMatcher(i, Result.fail(i));
/** @internal */
export const valueTags = /*#__PURE__*/dual(2, (input, fields) => {
  const match = tagsExhaustive(fields)(type());
  return match(input);
});
/** @internal */
export const typeTags = () => fields => {
  const match = tagsExhaustive(fields)(type());
  return input => match(input);
};
/** @internal */
export const withReturnType = () => self => self;
/** @internal */
export const when = (pattern, f) => self => self.add(makeWhen(makePredicate(pattern), f));
/** @internal */
export const whenFilter = (filter, f) => self => {
  // Caches the result of a successful `guard` for the `evaluate` call that
  // follows it, so the filter runs once per match. `evaluate` consumes the
  // cache, and re-runs the filter when called without a matching `guard`.
  let guarded;
  return self.add(makeWhen(input => {
    guarded = undefined;
    const result = filter(input);
    if (Result.isFailure(result)) {
      return false;
    }
    guarded = {
      input,
      pass: result.success
    };
    return true;
  }, (input, ...args) => {
    const cached = guarded;
    guarded = undefined;
    if (cached !== undefined && Object.is(cached.input, input)) {
      return f(cached.pass, ...args);
    }
    const result = filter(input);
    if (Result.isFailure(result)) {
      throw new Error("effect/Match/whenFilter: input did not match the filter");
    }
    return f(result.success, ...args);
  }));
};
/** @internal */
export const whenOr = (...args) => self => {
  const onMatch = args[args.length - 1];
  const patterns = args.slice(0, -1);
  return self.add(makeWhen(makeOrPredicate(patterns), onMatch));
};
/** @internal */
export const whenAnd = (...args) => self => {
  const onMatch = args[args.length - 1];
  const patterns = args.slice(0, -1);
  return self.add(makeWhen(makeAndPredicate(patterns), onMatch));
};
/** @internal */
export const discriminator = field => (...pattern) => {
  const f = pattern[pattern.length - 1];
  const values = pattern.slice(0, -1);
  const pred = values.length === 1 ? _ => _ != null && _[field] === values[0] : _ => _ != null && values.includes(_[field]);
  return self => self.add(makeWhen(pred, f));
};
/** @internal */
export const discriminatorStartsWith = field => (pattern, f) => {
  const pred = _ => _ != null && typeof _[field] === "string" && _[field].startsWith(pattern);
  return self => self.add(makeWhen(pred, f));
};
/** @internal */
export const discriminators = field => fields => {
  const predicate = makeWhen(arg => arg != null && Object.hasOwn(fields, arg[field]) && fields[arg[field]] !== undefined, (data, ...args) => fields[data[field]](data, ...args));
  return self => self.add(predicate);
};
/** @internal */
export const discriminatorsExhaustive = field => fields => {
  const addCases = discriminators(field)(fields);
  return matcher => exhaustive(addCases(matcher));
};
/** @internal */
export const tag = /*#__PURE__*/discriminator("_tag");
/** @internal */
export const tagStartsWith = /*#__PURE__*/discriminatorStartsWith("_tag");
/** @internal */
export const tags = /*#__PURE__*/discriminators("_tag");
/** @internal */
export const tagsExhaustive = /*#__PURE__*/discriminatorsExhaustive("_tag");
/** @internal */
export const literals = fields => {
  const predicate = makeWhen(arg => (typeof arg === "string" || typeof arg === "number") && Object.hasOwn(fields, arg) && fields[arg] !== undefined, (data, ...args) => fields[data](data, ...args));
  return self => self.add(predicate);
};
/** @internal */
export const literalsExhaustive = fields => {
  const addCases = literals(fields);
  return matcher => exhaustive(addCases(matcher));
};
/** @internal */
export const not = (pattern, f) => self => self.add(makeNot(makePredicate(pattern), f));
/** @internal */
export const nonEmptyString = u => typeof u === "string" && u.length > 0;
/** @internal */
export const is = (...literals) => {
  const len = literals.length;
  return u => {
    for (let i = 0; i < len; i++) {
      if (u === literals[i]) {
        return true;
      }
    }
    return false;
  };
};
/** @internal */
export const any = () => true;
/** @internal */
export const defined = u => u !== undefined && u !== null;
/** @internal */
export const instanceOf = constructor => u => u instanceof constructor;
/** @internal */
export const orElse = f => self => {
  const toResult = result(self);
  if (Result.isResult(toResult)) {
    return toResult._tag === "Success" ? toResult.success : f(toResult.failure);
  }
  const forwardArgs = self.forwardArgs;
  // @ts-expect-error
  return (...args) => {
    const a = toResult(...args);
    return Result.isSuccess(a) ? a.success : forwardArgs ? f(a.failure, ...args) : f(a.failure);
  };
};
/** @internal */
export const orElseAbsurd = self => orElse(() => {
  throw new Error("effect/Match/orElseAbsurd: absurd");
})(self);
/** @internal */
export const result = self => {
  if (self._tag === "ValueMatcher") {
    return self.value;
  }
  const forwardArgs = self.forwardArgs;
  const len = self.cases.length;
  if (len === 1) {
    const _case = self.cases[0];
    return (...args) => {
      const input = self.select(...args);
      if (matches(_case, input)) {
        return Result.succeed(forwardArgs ? _case.evaluate(input, ...args) : _case.evaluate(input));
      }
      return Result.fail(input);
    };
  }
  return (...args) => {
    const input = self.select(...args);
    for (let i = 0; i < len; i++) {
      const _case = self.cases[i];
      if (matches(_case, input)) {
        return Result.succeed(forwardArgs ? _case.evaluate(input, ...args) : _case.evaluate(input));
      }
    }
    return Result.fail(input);
  };
};
/** @internal */
export const option = self => {
  const toResult = result(self);
  if (Result.isResult(toResult)) {
    return Result.match(toResult, {
      onFailure: () => Option.none(),
      onSuccess: Option.some
    });
  }
  return (...args) => Result.match(toResult(...args), {
    onFailure: () => Option.none(),
    onSuccess: Option.some
  });
};
const getExhaustiveAbsurdErrorMessage = "effect/match/Match/exhaustive: absurd";
/** @internal */
export const exhaustive = self => {
  const toResult = result(self);
  if (Result.isResult(toResult)) {
    if (Result.isSuccess(toResult)) {
      return toResult.success;
    }
    throw new Error(getExhaustiveAbsurdErrorMessage);
  }
  return (...args) => {
    // @ts-expect-error
    const result = toResult(...args);
    if (Result.isSuccess(result)) {
      return result.success;
    }
    throw new Error(getExhaustiveAbsurdErrorMessage);
  };
};
//# sourceMappingURL=matcher.js.map