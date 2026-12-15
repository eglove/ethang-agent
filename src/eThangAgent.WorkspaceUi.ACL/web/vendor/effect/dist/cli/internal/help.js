/**
 * Help Documentation
 * ================
 *
 * Internal helpers for generating help documentation.
 * Extracted from command.ts to avoid circular dependencies.
 */
import * as Effect from "../../Effect.js";
import * as Param from "../Param.js";
import { toFlagDoc, toImpl } from "./command.js";
/** @internal */
export const dedupeGlobalFlags = flags => {
  const seen = new Set();
  const deduped = [];
  for (const flag of flags) {
    if (seen.has(flag)) {
      continue;
    }
    seen.add(flag);
    deduped.push(flag);
  }
  return deduped;
};
/**
 * Returns the resolved command lineage for the provided path.
 * Includes the root command as the first element.
 */
export const getCommandsForCommandPath = (command, commandPath) => {
  const commands = [command];
  let currentCommand = command;
  for (let i = 1; i < commandPath.length; i++) {
    const subcommandName = commandPath[i];
    let subcommand = undefined;
    for (const group of currentCommand.subcommands) {
      subcommand = group.commands.find(sub => sub.name === subcommandName);
      if (subcommand) {
        break;
      }
    }
    if (!subcommand) {
      break;
    }
    commands.push(subcommand);
    currentCommand = subcommand;
  }
  return commands;
};
/**
 * Returns active global flags for a command path.
 * Built-ins are prepended and declarations are collected root -> leaf.
 */
export const getGlobalFlagsForCommandPath = (command, commandPath, builtIns) => {
  const commands = getCommandsForCommandPath(command, commandPath);
  const declared = commands.flatMap(current => toImpl(current).globalFlags);
  return dedupeGlobalFlags([...builtIns, ...declared]);
};
const collectDeclaredGlobalFlags = command => {
  const collected = [];
  const visit = current => {
    const impl = toImpl(current);
    for (const flag of impl.globalFlags) {
      collected.push(flag);
    }
    for (const group of current.subcommands) {
      for (const subcommand of group.commands) {
        visit(subcommand);
      }
    }
  };
  visit(command);
  return dedupeGlobalFlags(collected);
};
const getInheritedFlagsForCommandPath = (commands, currentFlags) => {
  if (commands.length <= 1) {
    return [];
  }
  const seen = new Set(currentFlags.map(flag => flag.name));
  const inheritedFlags = [];
  for (const ancestor of commands.slice(0, -1)) {
    const ancestorImpl = toImpl(ancestor);
    for (const flag of ancestorImpl.contextConfig.flags) {
      const singles = Param.extractSingleParams(flag);
      const metadata = Param.getParamMetadata(flag);
      for (const single of singles) {
        if (seen.has(single.name)) {
          continue;
        }
        if (single.hidden) {
          continue;
        }
        seen.add(single.name);
        inheritedFlags.push(toFlagDoc(single, metadata));
      }
    }
  }
  return inheritedFlags;
};
/**
 * Returns all global flags declared in a command tree.
 * Built-ins are prepended and command declarations are deduplicated by identity.
 */
export const getGlobalFlagsForCommandTree = (command, builtIns) => dedupeGlobalFlags([...builtIns, ...collectDeclaredGlobalFlags(command)]);
/**
 * Helper function to get help documentation for a specific command path.
 * Navigates through the command hierarchy to find the right command.
 * Reads active global flags for the path and includes them in the help doc.
 */
export const getHelpForCommandPath = (command, commandPath, builtIns) => Effect.gen(function* () {
  const commands = getCommandsForCommandPath(command, commandPath);
  const currentCommand = commands.length > 0 ? commands[commands.length - 1] : command;
  const baseDoc = toImpl(currentCommand).buildHelpDoc(commandPath);
  const inheritedFlags = getInheritedFlagsForCommandPath(commands, baseDoc.flags);
  const flags = getGlobalFlagsForCommandPath(command, commandPath, builtIns);
  const globalFlagDocs = [];
  for (const flag of flags) {
    const singles = Param.extractSingleParams(flag.flag);
    const metadata = Param.getParamMetadata(flag.flag);
    for (const single of singles) {
      // Same rule as command-local flags: hidden globals are still parsed
      // and still trigger their handlers, they just don't appear under
      // "GLOBAL FLAGS" in --help.
      if (single.hidden) continue;
      globalFlagDocs.push({
        ...toFlagDoc(single, metadata),
        required: false
      });
    }
  }
  // Globals accumulate along the path, so the deepest declaring scope lists them all.
  let scopeLength = 1;
  for (let i = commands.length - 1; i > 0; i--) {
    if (toImpl(commands[i]).globalFlags.length > 0) {
      scopeLength = i + 1;
      break;
    }
  }
  return {
    ...baseDoc,
    inheritedFlags,
    globalFlags: globalFlagDocs,
    globalFlagsScope: commandPath.slice(0, scopeLength),
    commandPath
  };
});
//# sourceMappingURL=help.js.map