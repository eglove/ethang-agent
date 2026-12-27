using System.Text.Json;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>What one tool call resolved to: the tool to run, or the refusal text the model
///     reads instead. Exactly one of the two is set.</summary>
public sealed record ToolResolution(ITool? Tool, string? Refusal);

/// <summary>The per-invocation decisions a tool call passes through before it runs: whether the
///     name resolves to a tool at all, whether the agent's grants cover it, and what the model is
///     told when it does not.
///     <para>REFUSALS ARE RESULTS, NEVER EXCEPTIONS. A denied tool, an unknown name and a tool
///     that throws each come back as an <c>Error [Code]: message</c> string the model reads and
///     can correct, because a thrown exception fails the whole turn.</para>
///     <para>POLICY IS DISTINGUISHED FROM TYPO. A name the registry holds but the grants exclude
///     renders <c>GrantViolation</c>; a name nothing holds renders <c>UnknownTool</c>, and a name
///     that is an exec action says so, because the action exists and is simply not a top-level
///     tool.</para></summary>
public sealed class ToolInvocationPolicy
{
  /// <summary>Verbatim prefix of the result that ends a turn: the guard's stop.</summary>
  public const string RepeatGuardStopPrefix = "Error [RepeatGuardStop]:";

  /// <summary>Verbatim prefix of the result a throwing tool produces.</summary>
  public const string ToolFailurePrefix = "Error [ToolFailure]: ";

  /// <summary>Verbatim prefix of the result an unresolvable name produces.</summary>
  public const string UnknownToolPrefix = "Error [UnknownTool]: ";

  private readonly IToolRegistry _registry;
  private readonly HashSet<string> _known;
  private readonly IReadOnlySet<string>? _effective;

  /// <summary>Builds the policy over the registry a turn dispatches through. When
  ///     <paramref name="grants"/> carries grants they are applied to the registry's own
  ///     advertised set, so the effective set is the surface this turn may reach; grants absent
  ///     leave the registry's surface untouched.</summary>
  public ToolInvocationPolicy(IToolRegistry registry, ToolGrantPolicy? grants)
  {
    ArgumentNullException.ThrowIfNull(registry);
    _registry = registry;
    _known = [.. registry.Definitions.Select(definition => definition.Name)];
    _effective = grants is { HasGrants: true } ? grants.EffectiveTools(_known) : null;
  }

  /// <summary>Resolves one call's name to the tool to run, or to the refusal the model reads.
  ///     The registry is consulted at most once, so a registry that audits denials records one
  ///     decision per call.</summary>
  public ToolResolution Resolve(string name)
  {
    ArgumentNullException.ThrowIfNull(name);
    if (_effective is not null && !_effective.Contains(name))
    {
      return new ToolResolution(null, _known.Contains(name) ? GrantViolation.For(name) : UnknownTool(name));
    }

    ITool? tool = _registry.Find(name);
    return tool is not null
        ? new ToolResolution(tool, null)
        : new ToolResolution(null, Refusal(name));
  }

  /// <summary>The result that ends the turn: the same line the loop returns as its failure.
  ///     </summary>
  public static string RepeatGuardStop => RuntimeErrors.RepeatGuardStop;

  /// <summary>A throwing tool's failure as the text the model reads, naming the exception type
  ///     and its message.</summary>
  public static string Failure(Exception exception)
  {
    ArgumentNullException.ThrowIfNull(exception);
    return ToolFailurePrefix + exception.GetType().Name + ": " + exception.Message;
  }

  /// <summary>The unknown-tool refusal. A name the exec surface binds says so, because the
  ///     action is real and only its route is wrong.</summary>
  public static string UnknownTool(string name)
  {
    ArgumentNullException.ThrowIfNull(name);
    return IsExecAction(name)
        ? UnknownToolPrefix + "'" + name + "' is not a top-level tool; it is an exec action - call it as Tools." + name + "(...) inside an exec program."
        : UnknownToolPrefix + "Unknown tool: " + name + ".";
  }

  /// <summary>True for a name the exec surface binds: the caller reached for an action as
  ///     though it were a top-level tool.</summary>
  public static bool IsExecAction(string name)
  {
    ArgumentNullException.ThrowIfNull(name);
    return ExecActionNames().Contains(name);
  }

  /// <summary>The exec surface's action names: reaching for one as a top-level tool is the
  ///     mistake the unknown-tool message corrects.</summary>
  private static HashSet<string> ExecActionNames() =>
  [
    "read", "write", "edit", "find_files", "grep", "web_fetch", "web_search", "mcp", "lsp", "docx", "pdf", "pptx",
    "compose_image", "db_schema", "db_query", "sqlite_query", "skill_view", "skill_list", "skill_search",
    "skill_lint", "skill_registry", "skill_invoke", "experiment", "context_edit", "git_status",
    "working_diff", "git_commit", "worktree", "command_output", "openrouter_management", "cycle_check",
    "state", "plan", "chain", "telemetry", "computer", "agent",
  ];

  /// <summary>The call's arguments as the JSON object string the tool's own parser reads. Values
  ///     keep the CLR type they arrived with, so an integer stays a JSON number and is never
  ///     coerced into text on the way back in.</summary>
  public static string SerializeArguments(AIFunctionArguments arguments)
  {
    ArgumentNullException.ThrowIfNull(arguments);
    Dictionary<string, object?> values = [];
    foreach (KeyValuePair<string, object?> pair in arguments)
    {
      values[pair.Key] = pair.Value;
    }

    return JsonSerializer.Serialize(values);
  }

  /// <summary>The identity the repeat guard keys on: a tool declaring a semantic identity (exec's
  ///     program body) contributes it, so envelope fields the model free-varies reset nothing;
  ///     every other tool keeps its raw arguments.</summary>
  public static string CallIdentity(ITool tool, string arguments)
  {
    ArgumentNullException.ThrowIfNull(tool);
    ArgumentNullException.ThrowIfNull(arguments);
    return tool is IToolCallIdentifiable identifiable && identifiable.CallIdentity(arguments) is { } identity
        ? identity
        : arguments;
  }

  /// <summary>The refusal for a name that did not resolve: a granting registry explains its own
  ///     denial in its own words, and every other miss is the standard unknown-tool line.
  ///     </summary>
  private string Refusal(string name) =>
      _registry is FilteredToolRegistry filtered && filtered.ExplainsRefusal(name) is { } explained
          ? explained
          : UnknownTool(name);
}
