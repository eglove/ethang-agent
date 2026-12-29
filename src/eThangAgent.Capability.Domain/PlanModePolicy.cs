namespace eThangAgent.CapabilityDomain;

/// <summary>How plan mode treats one capability action.</summary>
public enum PlanModeAccess
{
  /// <summary>The action is read-only and stays available in plan mode.</summary>
  ReadOnly,

  /// <summary>The action can change state and is refused in plan mode.</summary>
  Mutating,
}

/// <summary>Plan mode's action classification and refusal text. The classification is
///     default-deny: an action named in neither table is refused in plan mode, so a newly
///     added action is unavailable until it is classified here. Multi-verb tools name the
///     verbs that stay available; every other verb of that tool is refused.</summary>
public static class PlanModePolicy
{
  /// <summary>The stable code every plan-mode refusal carries.</summary>
  public const string ErrorCode = "PlanMode";

  /// <summary>The refusal a Shell call gets in plan mode: a process spawn is not read-only.</summary>
  public const string ShellRefusal =
      "Error [PlanMode]: this session is in plan mode - no command may be spawned; explore with the read-only tools and present the plan.";

  /// <summary>The stable code a plan-mode script refusal carries.</summary>
  public const string ScriptErrorCode = "PlanModeBlocked";

  /// <summary>The refusal text for one action, or null when the action is allowed in plan mode.
  ///     <paramref name="actionName"/> is the action's bare name; <paramref name="jsonArguments"/>
  ///     is the call's argument document (used only for multi-verb tools).</summary>
  public static string? Refusal(string actionName, string jsonArguments)
  {
    ArgumentNullException.ThrowIfNull(actionName);
    ArgumentNullException.ThrowIfNull(jsonArguments);
    return IsAllowed(actionName, jsonArguments)
        ? null
        : $"Error [PlanMode]: '{actionName}' is unavailable in plan mode - the session is read-only until the user exits plan mode. Explore with the read-only tools and present the plan; the user's exit action unlocks this.";
  }

  /// <summary>True when the action may run while the session is in plan mode.</summary>
  public static bool IsAllowed(string actionName, string jsonArguments)
  {
    ArgumentNullException.ThrowIfNull(actionName);
    ArgumentNullException.ThrowIfNull(jsonArguments);
    return ReadOnlyActions.Contains(actionName)
        || (MultiVerbActions.TryGetValue(actionName, out IReadOnlySet<string>? verbs)
            && VerbOf(jsonArguments) is { } verb
            && verbs.Contains(verb));
  }

  /// <summary>The classification of one action name, or null when it is unclassified
  ///     (and therefore refused in plan mode).</summary>
  public static PlanModeAccess? Classify(string actionName)
  {
    ArgumentNullException.ThrowIfNull(actionName);
    return actionName switch
    {
      _ when MutatingActions.Contains(actionName) => PlanModeAccess.Mutating,
      _ when ReadOnlyActions.Contains(actionName) || MultiVerbActions.ContainsKey(actionName) => PlanModeAccess.ReadOnly,
      _ => null,
    };
  }

  /// <summary>Actions that are read-only in their entirety.</summary>
  public static IReadOnlySet<string> ReadOnlyActions { get; } = Set(
      "read", "read_image", "grep", "find_files",
      "git_status", "git_history", "working_diff",
      "web_fetch", "web_search",
      "skill_view", "skill_list", "skill_search", "skill_lint",
      "experiment", "cycle_check", "context_edit",
      "data_query", "db_query", "db_schema", "sqlite_query", "command_output",
      "status", "result", "launch",
      "get", "list", "find", "history", "verify",
      "validate", "show", "scripts", "index", "run-status");

  /// <summary>Actions that change state and are refused in plan mode.</summary>
  public static IReadOnlySet<string> MutatingActions { get; } = Set(
      "write", "write_markdown", "edit", "git_commit", "worktree",
      "compose_image", "image_transform", "http_request",
      "skill_registry", "skill_invoke", "settings", "openrouter_management",
      "resume", "cancel",
      "set", "delete", "append", "prune", "transition",
      "create", "edit-script", "start", "pause", "resume-run", "cancel-run", "review", "remove");

  /// <summary>Multi-verb actions and the verbs that stay available in plan mode.</summary>
  public static IReadOnlyDictionary<string, IReadOnlySet<string>> MultiVerbActions { get; } =
      new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
      {
        ["lsp"] = Set("definition", "references", "hover", "document-symbols",
            "workspace-symbols", "implementation", "call-hierarchy-incoming",
            "call-hierarchy-outgoing", "workspace-load"),
        ["mcp"] = Set("list"),
        ["computer"] = Set("list_apps", "list_windows", "list_monitors", "observe",
            "locate_image", "read_text", "read_clipboard", "changes"),
        ["docx"] = Set("read", "extract"),
        ["pdf"] = Set("read", "render"),
        ["pptx"] = Set("read", "extract"),
      };

  /// <summary>The 'action' member of a call's JSON arguments, or null when absent or not a
  ///     string.</summary>
  private static string? VerbOf(string jsonArguments)
  {
    try
    {
      using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(jsonArguments);
      return document.RootElement.ValueKind is System.Text.Json.JsonValueKind.Object
          && document.RootElement.TryGetProperty("action", out System.Text.Json.JsonElement action)
          && action.ValueKind is System.Text.Json.JsonValueKind.String
          ? action.GetString()
          : null;
    }
    catch (System.Text.Json.JsonException)
    {
      return null;
    }
  }

  private static HashSet<string> Set(params string[] names) => new(names, StringComparer.Ordinal);
}
