/**
 * CommandDescriptor — pure-data representation of a command tree for
 * shell completion generation.
 *
 * @internal
 */
import * as Option from "../../../Option.js";
import * as Param from "../../Param.js";
import * as Primitive from "../../Primitive.js";
import { toImpl } from "../command.js";
import { dedupeGlobalFlags, getGlobalFlagsForCommandTree } from "../help.js";
import * as Parser from "../parser.js";
// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------
const toFlagType = single => {
  const tag = single.primitiveType._tag;
  switch (tag) {
    case "Boolean":
      return {
        _tag: "Boolean"
      };
    case "Int":
      return {
        _tag: "Int"
      };
    case "Finite":
      return {
        _tag: "Finite"
      };
    case "Date":
      return {
        _tag: "Date"
      };
    case "Choice":
      {
        const keys = Primitive.getChoiceKeys(single.primitiveType);
        return {
          _tag: "Choice",
          values: keys ?? []
        };
      }
    case "Path":
      return {
        _tag: "Path",
        pathType: Primitive.getPathType(single.primitiveType) ?? "either"
      };
    case "FileText":
    case "FileParse":
    case "FileSchema":
      return {
        _tag: "Path",
        pathType: "file"
      };
    default:
      return {
        _tag: "String"
      };
  }
};
const toArgumentType = single => {
  const tag = single.primitiveType._tag;
  switch (tag) {
    case "Int":
      return {
        _tag: "Int"
      };
    case "Finite":
      return {
        _tag: "Finite"
      };
    case "Date":
      return {
        _tag: "Date"
      };
    case "Choice":
      {
        const keys = Primitive.getChoiceKeys(single.primitiveType);
        return {
          _tag: "Choice",
          values: keys ?? []
        };
      }
    case "Path":
      return {
        _tag: "Path",
        pathType: Primitive.getPathType(single.primitiveType) ?? "either"
      };
    case "FileText":
    case "FileParse":
    case "FileSchema":
      return {
        _tag: "Path",
        pathType: "file"
      };
    default:
      return {
        _tag: "String"
      };
  }
};
/**
 * Pairs each single flag with whether it can be repeated. The outermost
 * variadic decides, and each `orElse` alternative is resolved separately.
 */
const repeatableSingles = (param, repeatable) => {
  const p = param;
  switch (p._tag) {
    case "Single":
      return [[p, repeatable === true]];
    case "Map":
    case "Optional":
      return repeatableSingles(p.param, repeatable);
    case "Transform":
      return [...repeatableSingles(p.param, repeatable), ...p.alternatives.flatMap(alternative => repeatableSingles(alternative(), repeatable))];
    case "Variadic":
      return repeatableSingles(p.param, repeatable ?? !Option.exists(p.max, max => max <= 1));
  }
};
const buildResolvedFlag = (single, repeatable, registries) => {
  if (single.hidden) return undefined;
  // Registries follow parser lookup order; the last declares `single`.
  // An earlier match suppresses this spelling, even when both scopes reuse
  // the same flag object, so a reused flag is not offered twice.
  const owns = (spelling, short, negated) => {
    const token = short ? {
      _tag: "ShortOption",
      flag: spelling,
      raw: `-${spelling}`
    } : {
      _tag: "LongOption",
      name: spelling,
      raw: `--${spelling}`
    };
    for (let i = 0; i < registries.length; i++) {
      const resolved = Parser.resolveFlag(token, registries[i]);
      if (resolved !== undefined) {
        return i === registries.length - 1 && resolved.param === single && resolved.negated === negated;
      }
    }
    return false;
  };
  const availablePositive = [{
    spelling: single.name,
    short: false
  }, ...single.aliases.map(alias => ({
    spelling: alias,
    short: alias.length === 1
  }))].filter(({
    short,
    spelling
  }) => owns(spelling, short, false));
  const rawNegation = Parser.negatedName(single);
  const availableNegation = rawNegation !== undefined && owns(rawNegation, false, true) ? rawNegation : undefined;
  if (availablePositive.length === 0) {
    if (availableNegation === undefined) return undefined;
    return {
      name: availableNegation,
      aliases: [],
      description: Option.isSome(single.description) ? `Disable ${single.name}` : undefined,
      type: {
        _tag: "Boolean"
      },
      optionalValue: false,
      repeatable,
      negation: false
    };
  }
  const [primary, ...rest] = availablePositive;
  const negation = availableNegation === undefined ? rawNegation === undefined ? single.negation : false : primary.spelling === single.name && !primary.short ? single.negation : availableNegation;
  return {
    name: primary.spelling,
    aliases: rest.map(alias => alias.spelling),
    description: Option.getOrUndefined(single.description),
    type: toFlagType(single),
    optionalValue: single.optionalValue !== undefined,
    repeatable,
    negation,
    ...(primary.short ? {
      short: true
    } : {})
  };
};
const buildDescriptor = (cmd, ancestorScopes, globalFlags, globalScope) => {
  const impl = toImpl(cmd);
  const config = impl.config;
  const activeGlobalFlags = dedupeGlobalFlags([...globalFlags, ...impl.globalFlags]);
  const localEntries = config.flags.flatMap(flag => repeatableSingles(flag));
  const localRegistry = Parser.createFlagRegistry(localEntries.map(([single]) => single));
  const ancestorRegistries = ancestorScopes.map(scope => scope.registry);
  const flags = [];
  // Match help's display order: local flags first, then ancestors root to leaf,
  // then active global flags (built-ins ahead of declarations).
  const localRegistries = [...ancestorRegistries, localRegistry];
  for (const [single, repeatable] of localEntries) {
    const descriptor = buildResolvedFlag(single, repeatable, localRegistries);
    if (descriptor !== undefined) flags.push(descriptor);
  }
  for (let i = 0; i < ancestorScopes.length; i++) {
    const scopeRegistries = ancestorRegistries.slice(0, i + 1);
    for (const [single, repeatable] of ancestorScopes[i].entries) {
      const descriptor = buildResolvedFlag(single, repeatable, scopeRegistries);
      if (descriptor !== undefined) flags.push(descriptor);
    }
  }
  const globalRegistries = [...ancestorRegistries, localRegistry, globalScope.registry];
  for (const globalFlag of activeGlobalFlags) {
    for (const [single, repeatable] of globalScope.entries.get(globalFlag)) {
      const descriptor = buildResolvedFlag(single, repeatable, globalRegistries);
      if (descriptor !== undefined) flags.push(descriptor);
    }
  }
  const args = [];
  for (const arg of config.arguments) {
    const singles = Param.extractSingleParams(arg);
    const metadata = Param.getParamMetadata(arg);
    for (const single of singles) {
      if (single.kind !== "argument") continue;
      args.push({
        name: single.name,
        description: Option.getOrUndefined(single.description),
        required: !metadata.isOptional && (!metadata.isVariadic || Option.exists(metadata.variadicMin, min => min > 0)),
        variadic: metadata.isVariadic,
        type: toArgumentType(single)
      });
    }
  }
  const subcommands = [];
  const ownSharedEntries = impl.contextConfig.flags.flatMap(flag => repeatableSingles(flag));
  const childAncestorScopes = ownSharedEntries.length > 0 ? [...ancestorScopes, {
    entries: ownSharedEntries,
    registry: Parser.createFlagRegistry(ownSharedEntries.map(([single]) => single))
  }] : ancestorScopes;
  for (const group of cmd.subcommands) {
    for (const subcommand of group.commands) {
      // Omit unlisted subcommands from completion scripts so tab-completion in
      // the shell does not advertise commands that are absent from --help.
      if (subcommand.unlisted) continue;
      const descriptor = buildDescriptor(subcommand, childAncestorScopes, activeGlobalFlags, globalScope);
      subcommands.push(descriptor);
      if (subcommand.alias && subcommand.alias !== subcommand.name) {
        subcommands.push({
          ...descriptor,
          name: subcommand.alias
        });
      }
    }
  }
  return {
    name: cmd.name,
    description: cmd.shortDescription ?? cmd.description,
    flags,
    arguments: args,
    subcommands
  };
};
/**
 * @internal
 */
export const fromCommand = (cmd, builtIns = []) => {
  const entries = new Map(getGlobalFlagsForCommandTree(cmd, builtIns).map(flag => [flag, repeatableSingles(flag.flag)]));
  const registry = Parser.createFlagRegistry([...entries.values()].flatMap(flagEntries => flagEntries.map(([single]) => single)));
  return buildDescriptor(cmd, [], builtIns, {
    entries,
    registry
  });
};
/**
 * @internal
 */
export const primaryFlagForm = flag => flag.short === true ? `-${flag.name}` : `--${flag.name}`;
/**
 * @internal
 */
export const aliasForm = alias => alias.length === 1 ? `-${alias}` : `--${alias}`;
/**
 * Whether the flag reads its value from the next word.
 *
 * @internal
 */
export const takesSeparateValue = flag => flag.type._tag !== "Boolean" && flag.optionalValue !== true;
/**
 * Long name that sets a boolean flag to `false`, or `undefined` when the flag
 * has no negated form.
 *
 * @internal
 */
export const negatedName = flag => flag.type._tag !== "Boolean" || flag.negation === false ? undefined : flag.negation ?? (flag.short === true ? undefined : `no-${flag.name}`);
//# sourceMappingURL=descriptor.js.map