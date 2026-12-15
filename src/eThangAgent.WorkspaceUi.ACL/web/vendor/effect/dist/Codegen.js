/**
 * Builds TypeScript modules with a mutable `Module` builder and structured code fragments.
 *
 * Keep references as bindings while composing code. A module allocates declaration
 * names, resolves import aliases, orders eager dependencies, and prints the result.
 * Compose snippets with `code` and use `join` for lists with explicit separators.
 * Raw strings are emitted unchanged; the builder does not parse arbitrary source.
 *
 * @stability experimental
 * @since 4.1.5
 */
import * as InternalCodegen from "./internal/codegen.js";
import * as SchemaCodegen from "./internal/schema/schemaCodegen.js";
import { hasProperty } from "./Predicate.js";
const keywords = /*#__PURE__*/new Set(["await", "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum", "export", "extends", "false", "finally", "for", "function", "if", "implements", "import", "in", "instanceof", "interface", "let", "new", "null", "package", "private", "protected", "public", "return", "static", "super", "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while", "with", "yield", "any", "boolean", "bigint", "never", "number", "object", "string", "symbol", "unknown", "undefined", "intrinsic", "eval", "arguments"]);
function binding(preferredName) {
  return {
    _tag: "Binding",
    preferredName,
    toString: InternalCodegen.cannotCoerce
  };
}
function importKey(input) {
  return JSON.stringify([input.module, input.kind, input.imported, input.attributes]);
}
function imported(input) {
  return {
    ...binding(input.local),
    import: input
  };
}
/**
 * Creates a namespace import binding that can be shared across generated modules.
 *
 * @stability experimental
 * @category constructors
 * @since 4.1.5
 */
export function importNamespace(module, local, options) {
  return imported({
    module,
    local,
    kind: "Namespace",
    imported: "*",
    typeOnly: options?.typeOnly === true,
    attributes: ""
  });
}
/**
 * Creates a named import binding that can be shared across generated modules.
 *
 * @stability experimental
 * @category constructors
 * @since 4.1.5
 */
export function importNamed(module, name, options) {
  return imported({
    module,
    local: name,
    kind: "Named",
    imported: name,
    typeOnly: options?.typeOnly === true,
    attributes: ""
  });
}
/**
 * Creates a default import binding that can be shared across generated modules.
 *
 * @stability experimental
 * @category constructors
 * @since 4.1.5
 */
export function importDefault(module, local, options) {
  return imported({
    module,
    local,
    kind: "Default",
    imported: "default",
    typeOnly: options?.typeOnly === true,
    attributes: ""
  });
}
/**
 * Combines source text and bindings without resolving their names.
 *
 * @stability experimental
 * @category constructors
 * @since 4.1.5
 */
export const code = InternalCodegen.code;
/**
 * Joins code fragments with a source-text separator.
 *
 * @stability experimental
 * @category combining
 * @since 4.1.5
 */
export const join = InternalCodegen.join;
/**
 * Defers source construction until its bindings can be rendered.
 *
 * @stability experimental
 * @category constructors
 * @since 4.1.5
 */
export const deferred = InternalCodegen.deferred;
/**
 * Indents nonempty lines after the first line of a fragment by two spaces.
 *
 * @stability experimental
 * @category transforming
 * @since 4.1.5
 */
export function indent(content) {
  const fragment = code`${content}`;
  return deferred(render => render(fragment).replace(/\n(?=[^\n])/g, "\n  "));
}
/**
 * Formats a primitive as a JavaScript literal, qualifying non-finite numbers with globalThis.
 *
 * @stability experimental
 * @category formatting
 * @since 4.1.5
 */
export const literal = InternalCodegen.literal;
const isIdentifier = name => /^[$_\p{ID_Start}][$\u200c\u200d\p{ID_Continue}]*$/u.test(name);
/**
 * Formats an object property key, using a computed key for __proto__.
 *
 * @stability experimental
 * @category formatting
 * @since 4.1.5
 */
export function propertyKey(name) {
  return name === "__proto__" ? `[${literal(name)}]` : isIdentifier(name) ? name : literal(name);
}
/**
 * Formats text as a JSDoc comment and escapes embedded comment terminators.
 *
 * @stability experimental
 * @category formatting
 * @since 4.1.5
 */
export function docComment(text) {
  const lines = (typeof text === "string" ? [text] : text).flatMap(line => line.split(/\r\n?|\n/)).map(line => line.trimEnd().replaceAll("*/", "*\\/"));
  while (lines[0] === "") lines.shift();
  while (lines[lines.length - 1] === "") lines.pop();
  if (lines.length === 0) return "";
  return lines.length === 1 ? `/** ${lines[0]} */\n` : `/**\n${lines.map(line => line === "" ? " *" : ` * ${line}`).join("\n")}\n */\n`;
}
function printImports(imports) {
  const lines = [];
  const groups = new Map();
  for (const used of imports) {
    if (typeof used === "string") continue;
    const {
      input
    } = used;
    if (input.kind === "Named") {
      const key = JSON.stringify([input.module, input.attributes]);
      const group = groups.get(key);
      if (group === undefined) groups.set(key, [used]);else group.push(used);
    }
  }
  for (const used of imports) {
    if (typeof used === "string") {
      lines.push(used);
      continue;
    }
    const {
      input,
      local,
      runtime
    } = used;
    if (input.kind !== "Named") {
      lines.push(`import ${runtime ? "" : "type "}${input.kind === "Namespace" ? "* as " : ""}${local} from ${literal(input.module)}${input.attributes}`);
      continue;
    }
    const key = JSON.stringify([input.module, input.attributes]);
    const group = groups.get(key);
    if (group === undefined) continue;
    const typeOnly = group.every(used => !used.runtime);
    if (!typeOnly && !runtime) continue;
    groups.delete(key);
    const specifiers = group.map(({
      input,
      local,
      runtime
    }) => `${typeOnly || runtime ? "" : "type "}${isIdentifier(input.imported) ? input.imported : literal(input.imported)}${input.imported === local ? "" : ` as ${local}`}`);
    lines.push(`import ${typeOnly ? "type " : ""}{ ${specifiers.join(", ")} } from ${literal(input.module)}${input.attributes}`);
  }
  return lines;
}
/**
 * A mutable builder for a TypeScript module, with shared names, imports, and declaration ordering.
 *
 * **Details**
 *
 * Mutation methods return this builder for chaining. Allocation methods return bindings for use in code fragments.
 * Printing produces a snapshot; the builder remains open for further declarations.
 *
 * @stability experimental
 * @category models
 * @since 4.1.5
 */
export class Module {
  #reserved;
  #root = {
    _tag: "Scope",
    owner: {},
    taken: /*#__PURE__*/new Set(),
    nested: /*#__PURE__*/new Set(),
    parent: undefined
  };
  #declarations = /*#__PURE__*/new Map();
  #imports = /*#__PURE__*/new Map();
  #provided = /*#__PURE__*/new Map();
  #sideEffects = /*#__PURE__*/new Set();
  #importOrder = [];
  #body = [];
  #bindings = /*#__PURE__*/new Map();
  /**
   * Creates an empty builder with optional names reserved for its surrounding code.
   */
  constructor(reserved = []) {
    this.#reserved = new Set([...keywords, "globalThis", ...reserved]);
  }
  /**
   * Creates a nested declaration scope in a module.
   */
  scope(parent = this.#root) {
    const state = this.#getScope(parent);
    const scope = {
      _tag: "Scope",
      owner: state.owner,
      taken: new Set(),
      nested: new Set(),
      parent: state
    };
    return scope;
  }
  /**
   * Allocates a declaration binding, sanitizing and disambiguating its preferred name.
   *
   * **Details**
   *
   * Exact names throw when invalid or already reserved. Names also avoid enclosing and nested scopes.
   */
  declare(preferredName, options) {
    const scope = this.#getScope(options?.scope ?? this.#root);
    const takenBy = name => {
      if (this.#reserved.has(name)) return "it is reserved";
      if (scope.nested.has(name)) return "a nested scope declares it";
      for (let current = scope; current !== undefined; current = current.parent) {
        if (current.taken.has(name)) {
          return current === scope ? "this scope declares it" : "an enclosing scope declares it";
        }
      }
      return undefined;
    };
    if (options?.exact) {
      const reason = isIdentifier(preferredName) ? takenBy(preferredName) : "it is not an identifier";
      if (reason !== undefined) throw new Error(`Cannot declare exact name ${literal(preferredName)}: ${reason}`);
    }
    const name = options?.exact ? preferredName : allocate(preferredName, name => takenBy(name) !== undefined);
    const local = {
      ...binding(preferredName),
      name
    };
    reserve(scope, name);
    this.#bindings.set(local, name);
    return local;
  }
  /**
   * Registers a binding's declaration fragments and eager initialization dependencies.
   */
  define(binding, fragments, dependencies = []) {
    if (!this.#bindings.has(binding)) {
      throw new Error("Expected a declaration binding owned by this module");
    }
    if (this.#declarations.has(binding)) {
      throw new Error(`Duplicate definition: ${binding.preferredName}`);
    }
    this.#declarations.set(binding, {
      binding,
      fragments,
      dependencies
    });
    return this;
  }
  /**
   * Adds named schema representations to a module and returns their declaration bindings by requested name.
   *
   * **When to use**
   *
   * Use when schemas share a generated module with other imports and declarations.
   *
   * **Details**
   *
   * Registers exported type aliases and runtime schemas, their referenced definitions, and auxiliary declarations.
   * Supply the shared reference table through `references`. Set `typeOnly` to emit types and ambient auxiliaries.
   * Returned keys preserve the requested names even when declaration names must change to avoid collisions.
   * A root that references a definition of the same name reuses that definition's binding.
   * The module remains open for further declarations; imports and initialization order are resolved when printing.
   * Built-in declarations and filters use their recorded representation ID and payload, including after a JSON
   * round trip. A custom `toCode` annotation takes precedence. Replacing a built-in ID with a custom ID requires
   * supplying a callback for that ID.
   *
   * **Gotchas**
   *
   * Recursive representations must contain explicit suspensions. Custom declarations and individual filters require
   * supported `toCode` callbacks. Each callback is called once and its exceptions pass through unchanged.
   * An explicit `toCode: undefined` disables built-in lookup on a live declaration or filter.
   * Mutable arguments such as date bounds are printed from the values recorded at schema creation.
   * Callback output supports imports, qualified names, generic and structural types, API calls,
   * literal/object/array arguments, and zero-argument arrows. Unsupported syntax throws with its document path.
   * When another declaration eagerly uses a returned binding, include it in that declaration's dependencies.
   *
   * **Example** (Sharing names with generated schema declarations)
   *
   * ```ts import.meta.vitest
   * import { Codegen, Schema, SchemaRepresentation } from "effect"
   *
   * const module = new Codegen.Module()
   * const document = SchemaRepresentation.toRepresentation(Schema.String.ast)
   * const schemas = module.addSchemas({ User: document.representation }, {
   *   references: document.references
   * })
   * const user = schemas.get("User")!
   * const alias = module.declare("User")
   * const source = module
   *   .define(alias, [Codegen.code`export const ${alias} = ${user}`], [user])
   *   .print()
   *
   * source.includes("export const User1 = User") // => true
   * ```
   *
   * @see {@link Module.define} for adding surrounding declarations
   */
  addSchemas(schemas, options) {
    return SchemaCodegen.addSchemas(this, schemas, options);
  }
  /**
   * Registers a structured import request and returns its binding.
   */
  addImport(input) {
    const key = JSON.stringify([importKey(input), input.local, input.typeOnly]);
    const existing = this.#imports.get(key);
    if (existing !== undefined) return existing;
    const result = imported(input);
    this.#imports.set(key, result);
    this.#importOrder.push(result);
    return result;
  }
  /**
   * Registers a fixed import binding supplied by surrounding code without emitting its import declaration.
   */
  provideImport(input) {
    const key = importKey(input);
    const existing = this.#provided.get(key);
    if (existing !== undefined && existing.import.local === input.local) return existing;
    const root = this.#root;
    if (existing !== undefined || this.#reserved.has(input.local) || root.taken.has(input.local) || root.nested.has(input.local)) {
      throw new Error(`Conflicting predefined import: ${input.local}`);
    }
    const result = imported(input);
    reserve(root, input.local);
    this.#provided.set(key, result);
    return result;
  }
  /**
   * Registers a side-effect import, preserving its first registration order.
   */
  addSideEffect(module, attributes = "") {
    const source = `import ${literal(module)}${attributes}`;
    if (!this.#sideEffects.has(source)) {
      this.#sideEffects.add(source);
      this.#importOrder.push(source);
    }
    return this;
  }
  /**
   * Appends a source fragment after the module's declarations.
   */
  add(fragment) {
    this.#body.push(fragment);
    return this;
  }
  /**
   * Renders a snapshot of the module with declarations in dependency order and roots in input order.
   *
   * **Gotchas**
   *
   * Missing definitions and eager dependency cycles throw. Adding declarations later can change import
   * aliases, so render the complete module again after further changes.
   */
  finalize(roots = []) {
    const visiting = new Set();
    const visited = new Set();
    const ordered = [];
    const visit = binding => {
      if (visited.has(binding) || hasProperty(binding, "import")) return;
      if (visiting.has(binding)) throw new Error(`Cyclic initialization dependency: ${binding.preferredName}`);
      const declaration = this.#declarations.get(binding);
      if (declaration === undefined) throw new Error(`Missing definition: ${binding.preferredName}`);
      visiting.add(binding);
      for (const dependency of declaration.dependencies) visit(dependency);
      visiting.delete(binding);
      visited.add(binding);
      ordered.push(declaration);
    };
    for (const binding of this.#declarations.keys()) visit(binding);
    const names = new Map(this.#bindings);
    const imports = new Map();
    const render = this.#renderer(names, imports);
    const output = {
      names,
      declarations: ordered.map(({
        binding,
        fragments
      }) => ({
        binding,
        fragments: fragments.map(render)
      })),
      roots: roots.map(render),
      body: this.#body.map(render)
    };
    const orderedImports = [];
    for (const entry of this.#importOrder) {
      if (typeof entry === "string") {
        orderedImports.push(entry);
      } else {
        const key = importKey(entry.import);
        const used = imports.get(key);
        if (used !== undefined && (!used.runtime || !entry.import.typeOnly)) {
          orderedImports.push(used);
          imports.delete(key);
        }
      }
    }
    return {
      ...output,
      imports: printImports([...orderedImports, ...imports.values()])
    };
  }
  /**
   * Prints a module's imports, ordered declarations, and appended source as TypeScript.
   */
  print() {
    const output = this.finalize();
    return [output.imports.join("\n"), ...output.declarations.flatMap(declaration => declaration.fragments), ...output.body].filter(part => part !== "").join("\n\n") + "\n";
  }
  #getScope(scope) {
    const state = scope;
    if (state.owner !== this.#root.owner) throw new Error("Scope belongs to another module");
    return state;
  }
  #renderer(names, imports) {
    const root = this.#root;
    const taken = new Set([...this.#reserved, ...root.taken, ...root.nested]);
    const cache = new Map();
    const render = fragment => {
      if (typeof fragment === "string") return fragment;
      const previous = cache.get(fragment);
      if (previous !== undefined) return previous;
      let value;
      switch (fragment._tag) {
        case "Parts":
          value = fragment.parts.map(render).join("");
          break;
        case "Deferred":
          value = fragment.render(render);
          break;
        case "Binding":
          {
            if (hasProperty(fragment, "import")) {
              const input = fragment.import;
              const key = importKey(input);
              const provided = this.#provided.get(key);
              if (provided !== undefined) {
                value = provided.import.local;
              } else {
                let used = imports.get(key);
                if (used === undefined) {
                  const local = allocate(input.local, name => taken.has(name));
                  taken.add(local);
                  used = {
                    input,
                    local,
                    runtime: false
                  };
                  imports.set(key, used);
                }
                used.runtime ||= !input.typeOnly;
                value = used.local;
              }
              names.set(fragment, value);
            } else {
              const name = names.get(fragment);
              if (name === undefined) throw new Error("Binding belongs to another module");
              value = name;
            }
            break;
          }
      }
      cache.set(fragment, value);
      return value;
    };
    return render;
  }
}
function reserve(scope, name) {
  scope.taken.add(name);
  for (let current = scope.parent; current !== undefined; current = current.parent) {
    current.nested.add(name);
  }
}
function allocate(preferredName, isTaken) {
  const base = preferredName.replace(/[^$_\u200c\u200d\p{ID_Continue}]/gu, "_") || "_";
  const valid = /^[$_\p{ID_Start}]/u.test(base) ? base : `_${base}`;
  let name = valid;
  let suffix = 0;
  while (isTaken(name)) name = `${valid}${++suffix}`;
  return name;
}
//# sourceMappingURL=Codegen.js.map