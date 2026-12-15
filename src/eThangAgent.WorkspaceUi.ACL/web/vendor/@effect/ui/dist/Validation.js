import { dual } from "effect/Function";
import * as Option from "effect/Option";
import * as Redacted from "effect/Redacted";
import * as Schema from "effect/Schema";
const resolveMessage = (message, value) => typeof message === "string" ? message : message(value);
const pattern = (regex, message = "Invalid format") => {
  // A global or sticky RegExp keeps `lastIndex` between calls. A private
  // copy that starts at zero each time gives the same answer, keeps the
  // flags and leaves the caller's RegExp alone.
  const copy = new RegExp(regex);
  return [value => {
    copy.lastIndex = 0;
    return copy.test(value);
  }, message];
};
const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
const STRICT_URL = /^https?:\/\/.+/;
const PERMISSIVE_URL = /^(https?:\/\/)?\S+\.\S+$/;
/**
 * Foldkit's rules, with its patterns and default messages.
 *
 * **Details**
 *
 * Each rule takes an optional message, a string or a function of the value,
 * that replaces the default. A rule's predicate never sees an empty value: an
 * empty field is checked against `required` instead. A message function can
 * see one, because `checklist` calls it for every rule. See
 * {@link RuleMessage}.
 *
 * - `minLength(min)`, `maxLength(max)`: the string's length.
 * - `pattern(regex)`: the string matches `regex`.
 * - `email()`: something, `@`, something, `.`, something, with no spaces.
 * - `url({ requireProtocol })`: starts with `http://` or `https://`, or with
 *   `requireProtocol: false` a bare domain such as `example.com`.
 * - `startsWith(prefix)`, `endsWith(suffix)`, `includes(substring)`.
 * - `equals(expected)`, `oneOf(values)`: the string is one of these.
 * - `minItems(min)`, `maxItems(max)`: the array's length.
 * - `fromSchema(schema, message)`: the value decodes through `schema`. Use it
 *   to keep a rule and the parser you run at submit the same Schema.
 *
 * **Example** (Rules with default and custom messages)
 *
 * ```ts import.meta.vitest
 * import { Validation } from "@effect/ui"
 * import { Schema } from "effect"
 *
 * const Rule = Validation.Rule
 *
 * const Profile = Validation.make({
 *   name: { required: "Name is required", rules: [Rule.minLength(2)] },
 *   website: { rules: [Rule.url({ requireProtocol: false })] },
 *   age: { rules: [Rule.fromSchema(Schema.FiniteFromString, (age) => age + " is not a number")] }
 * }, { mode: "onChange", errors: "all" })
 *
 * const state = Profile.change(Profile.init({ name: "", website: "", age: "" }), "age", "ten")
 * Profile.validate(state).fields.age // => { _tag: "Invalid", value: "ten", empty: false, required: false, errors: ["ten is not a number"] }
 * ```
 *
 * @stability experimental
 * @category rules
 * @since 0.1.0
 */
export const Rule = {
  minLength: (min, message) => [value => value.length >= min, message ?? `Must be at least ${min} characters`],
  maxLength: (max, message) => [value => value.length <= max, message ?? `Must be at most ${max} characters`],
  pattern,
  email: (message = "Invalid email address") => pattern(EMAIL, message),
  url: (options = {}) => pattern(options.requireProtocol === false ? PERMISSIVE_URL : STRICT_URL, options.message ?? "Invalid URL"),
  startsWith: (prefix, message) => [value => value.startsWith(prefix), message ?? `Must start with ${prefix}`],
  endsWith: (suffix, message) => [value => value.endsWith(suffix), message ?? `Must end with ${suffix}`],
  includes: (substring, message) => [value => value.includes(substring), message ?? `Must contain ${substring}`],
  equals: (expected, message) => [value => value === expected, message ?? `Must match ${expected}`],
  oneOf: (values, message) => [value => values.includes(value), message ?? `Must be one of: ${values.join(", ")}`],
  minItems: (min, message) => [value => value.length >= min, message ?? `Must select at least ${min}`],
  maxItems: (max, message) => [value => value.length <= max, message ?? `Must select at most ${max}`],
  fromSchema: (schema, message) => {
    const decode = Schema.decodeOption(schema);
    return [value => Option.isSome(decode(value)), message];
  }
};
const isEmptyValue = value => {
  const unwrapped = Redacted.isRedacted(value) ? Redacted.value(value) : value;
  return (typeof unwrapped === "string" || Array.isArray(unwrapped)) && unwrapped.length === 0;
};
const requiredMessage = (spec, values) => {
  if (typeof spec.required === "function") {
    const message = spec.required(values);
    return message === false ? undefined : message;
  }
  return spec.required;
};
const ruleErrors = (spec, value, values, all) => {
  const errors = [];
  for (const [predicate, message] of spec.rules) {
    if (!predicate(value, values)) {
      errors.push(resolveMessage(message, value));
      if (!all) break;
    }
  }
  return errors;
};
const isNonEmpty = errors => errors.length > 0;
const add = (names, name) => names.includes(name) ? names : [...names, name];
/**
 * Builds a form's validation from its fields.
 *
 * **When to use**
 *
 * Use when a form's fields show errors as the user fills them in. Put
 * `State` in the Model, record each change with `change`, and derive the
 * fields with `validate` in `view` and `update`.
 *
 * **Details**
 *
 * `validate` derives each field in this order:
 *
 * 1. Errors from `reject` make it `Invalid`, and always show.
 * 2. An empty value is `Invalid` with the `required` message, or acceptable
 *    when the field is optional.
 * 3. The first failing rule is the error, or every failing rule with
 *    `errors: "all"`.
 * 4. A check that is `Initial` or waiting is `Validating`. A check that
 *    returned errors is `Invalid`.
 * 5. Otherwise the field is `Valid`.
 *
 * A field shows its result once a submit was tried, or by its `mode`. A
 * field that isn't showing, or is optional and empty, is `NotValidated`.
 *
 * **Gotchas**
 *
 * - Derived errors aren't in the Model or the MessageLog. Read them in a test
 *   with `validate(s.model.form)`.
 * - A check is typed to never fail. A failed result, from a defect, keeps the
 *   field `Validating`: map a fetch that can fail to errors first.
 * - The values are what the controls hold, not a parsed value. Parse them
 *   at submit, with the Schema that `Rule.fromSchema` checks.
 * - The `value` Schemas go in the Model, so history restore writes them into
 *   `history.state` and the server ships them in the page state. Declare a
 *   secret such as a password with `value: Schema.Redacted(Schema.String)`,
 *   and the component's whole state stays out of both: none of its fields
 *   restore or hydrate, so keep the form a leaf component. See
 *   `Component.define`.
 * - A form sets `novalidate`: native constraint validation isn't used.
 *
 * **Example** (A login form with a server error)
 *
 * ```ts import.meta.vitest
 * import { Validation } from "@effect/ui"
 * import { Option, Redacted, Schema } from "effect"
 *
 * const Login = Validation.make({
 *   email: { required: "Email is required", rules: [Validation.Rule.email("Please enter a valid email")] },
 *   password: { value: Schema.Redacted(Schema.String), required: "Password is required" }
 * })
 *
 * // The default mode shows nothing until a submit is tried.
 * let form = Login.init({ email: "ada@example", password: Redacted.make("") })
 * Login.validate(form).fields.email._tag // => "NotValidated"
 *
 * form = Login.submit(form)
 * Login.validate(form).fields.email // => { _tag: "Invalid", value: "ada@example", empty: false, required: true, errors: ["Please enter a valid email"] }
 *
 * form = Login.change(form, "email", "ada@example.com")
 * form = Login.change(form, "password", Redacted.make("secret"))
 * Login.validate(form).value // => Option.some({ email: "ada@example.com", password: Redacted.make("secret") })
 *
 * // The server's error shows on the password until the password changes.
 * form = Login.reject(form, { password: ["Invalid credentials"] })
 * Login.validate(form).invalid // => true
 * ```
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const make = (fields, options = {}) => {
  const mode = options.mode ?? "onSubmit";
  const all = options.errors === "all";
  const input = fields;
  const names = Object.keys(input);
  const specs = new Map(names.map(name => [name, {
    required: input[name].required,
    rules: input[name].rules ?? [],
    isEmpty: input[name].isEmpty ?? isEmptyValue
  }]));
  const Name = Schema.Literals(names);
  // Records keyed by field name are built with `fromEntries`, so a name
  // such as `__proto__` stays an own key.
  const byName = f => Object.fromEntries(names.map(name => [name, f(name)]));
  const State = Schema.Struct({
    values: Schema.Struct(byName(name => input[name].value ?? Schema.String)),
    edited: Schema.Array(Name),
    touched: Schema.Array(Name),
    submitted: Schema.Boolean,
    rejected: Schema.Struct(byName(() => Schema.optionalKey(Schema.NonEmptyArray(Schema.String))))
  });
  const shows = (state, name) => state.submitted || mode === "onChange" && state.edited.includes(name) || mode === "onBlur" && state.touched.includes(name);
  const passes = (state, name) => {
    const spec = specs.get(name);
    const value = state.values[name];
    return !spec.isEmpty(value) && spec.rules.every(([predicate]) => predicate(value, state.values));
  };
  const checklist = (state, name) => {
    const spec = specs.get(name);
    const value = state.values[name];
    const empty = spec.isEmpty(value);
    return spec.rules.map(([predicate, message]) => ({
      message: resolveMessage(message, value),
      met: !empty && predicate(value, state.values)
    }));
  };
  const validate = (state, checks = {}) => {
    const fields = [];
    let acceptable = true;
    let invalid = false;
    let validating = false;
    for (const [name, spec] of specs) {
      const value = state.values[name];
      const empty = spec.isEmpty(value);
      const message = requiredMessage(spec, state.values);
      const shared = {
        value,
        empty,
        required: message !== undefined
      };
      const rejected = Object.hasOwn(state.rejected, name) ? state.rejected[name] : undefined;
      // The field's result before it shows. An optional empty field is
      // acceptable and has no result to show.
      let result;
      if (rejected !== undefined) {
        result = {
          _tag: "Invalid",
          ...shared,
          errors: rejected
        };
      } else if (empty) {
        result = message === undefined ? {
          _tag: "NotValidated",
          ...shared
        } : {
          _tag: "Invalid",
          ...shared,
          errors: [message]
        };
      } else {
        const errors = ruleErrors(spec, value, state.values, all);
        const check = Object.hasOwn(checks, name) ? checks[name] : undefined;
        if (isNonEmpty(errors)) {
          result = {
            _tag: "Invalid",
            ...shared,
            errors
          };
        } else if (check === undefined) {
          result = {
            _tag: "Valid",
            ...shared
          };
        } else if (check._tag === "Success" && !check.waiting) {
          result = isNonEmpty(check.value) ? {
            _tag: "Invalid",
            ...shared,
            errors: check.value
          } : {
            _tag: "Valid",
            ...shared
          };
        } else {
          result = {
            _tag: "Validating",
            ...shared
          };
        }
      }
      acceptable &&= result._tag === "Valid" || result._tag === "NotValidated";
      if (rejected === undefined && !shows(state, name)) {
        result = {
          _tag: "NotValidated",
          ...shared
        };
      }
      fields.push([name, result]);
      invalid ||= result._tag === "Invalid";
      validating ||= result._tag === "Validating";
    }
    return {
      fields: Object.fromEntries(fields),
      value: acceptable ? Option.some(state.values) : Option.none(),
      invalid,
      validating
    };
  };
  return {
    State,
    init: values => ({
      values,
      edited: [],
      touched: [],
      submitted: false,
      rejected: {}
    }),
    change: dual(3, (self, name, value) => {
      const {
        [name]: _,
        ...rejected
      } = self.rejected;
      return {
        ...self,
        values: {
          ...self.values,
          [name]: value
        },
        edited: add(self.edited, name),
        rejected
      };
    }),
    blur: dual(2, (self, name) => ({
      ...self,
      touched: add(self.touched, name)
    })),
    submit: self => self.submitted ? self : {
      ...self,
      submitted: true
    },
    reject: dual(2, (self, errors) => {
      const merged = new Map(Object.entries(self.rejected));
      for (const [name, list] of Object.entries(errors)) {
        if (list !== undefined) merged.set(name, list);
      }
      // `fromEntries` keeps any field name, `__proto__` included, as an own key.
      const kept = [...merged].filter(entry => entry[1] !== undefined && isNonEmpty(entry[1]));
      return {
        ...self,
        rejected: Object.fromEntries(kept)
      };
    }),
    passes,
    checklist,
    validate
  };
};
//# sourceMappingURL=Validation.js.map