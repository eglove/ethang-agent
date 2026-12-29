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
///     default-deny: an action named by neither classification is refused in plan mode, so a
///     newly added action is unavailable until it is classified here. Multi-verb tools name
///     the verbs that stay available; every other verb of that tool is refused.</summary>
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
    return IsReadOnlyAction(actionName)
        || (IsMultiVerbAction(actionName)
            && VerbOf(jsonArguments) is { } verb
            && IsReadOnlyVerb(actionName, verb));
  }

  /// <summary>The classification of one action name, or null when it is unclassified
  ///     (and therefore refused in plan mode).</summary>
  public static PlanModeAccess? Classify(string actionName)
  {
    ArgumentNullException.ThrowIfNull(actionName);
    return actionName switch
    {
      _ when IsMutatingAction(actionName) => PlanModeAccess.Mutating,
      _ when IsReadOnlyAction(actionName) || IsMultiVerbAction(actionName) => PlanModeAccess.ReadOnly,
      _ => null,
    };
  }

  /// <summary>Actions that are read-only in their entirety.</summary>
  private static bool IsReadOnlyAction(string actionName) =>
      IsReadOnlyFileAction(actionName) || IsReadOnlyWebOrSkillAction(actionName)
      || IsReadOnlySessionAction(actionName) || IsReadOnlyDataAction(actionName)
      || IsReadOnlyStateAction(actionName) || IsReadOnlyWorkflowAction(actionName);

  private static bool IsReadOnlyFileAction(string actionName) => actionName is
      "read" or "read_image" or "grep" or "find_files"
      or "git_status" or "git_history" or "working_diff";

  private static bool IsReadOnlyWebOrSkillAction(string actionName) => actionName is
      "web_fetch" or "web_search"
      or "skill_view" or "skill_list" or "skill_search" or "skill_lint";

  private static bool IsReadOnlySessionAction(string actionName) => actionName is
      "experiment" or "cycle_check" or "context_edit"
      or "status" or "result" or "launch";

  private static bool IsReadOnlyDataAction(string actionName) => actionName is
      "data_query" or "db_query" or "db_schema" or "sqlite_query" or "command_output";

  private static bool IsReadOnlyStateAction(string actionName) => actionName is
      "get" or "list" or "find" or "history" or "verify";

  private static bool IsReadOnlyWorkflowAction(string actionName) => actionName is
      "validate" or "show" or "scripts" or "index" or "run-status";

  /// <summary>Actions that change state and are refused in plan mode.</summary>
  private static bool IsMutatingAction(string actionName) =>
      IsMutatingWriteAction(actionName) || IsMutatingMediaOrNetworkAction(actionName)
      || IsMutatingSkillOrConfigAction(actionName) || IsMutatingAgentAction(actionName)
      || IsMutatingStateAction(actionName) || IsMutatingWorkflowAction(actionName);

  private static bool IsMutatingWriteAction(string actionName) => actionName is
      "write" or "write_markdown" or "edit" or "git_commit" or "worktree";

  private static bool IsMutatingMediaOrNetworkAction(string actionName) => actionName is
      "compose_image" or "image_transform" or "http_request";

  private static bool IsMutatingSkillOrConfigAction(string actionName) => actionName is
      "skill_registry" or "skill_invoke" or "settings" or "openrouter_management";

  private static bool IsMutatingAgentAction(string actionName) => actionName is
      "resume" or "cancel";

  private static bool IsMutatingStateAction(string actionName) => actionName is
      "set" or "delete" or "append" or "prune" or "transition";

  private static bool IsMutatingWorkflowAction(string actionName) => actionName is
      "create" or "edit-script" or "start" or "pause" or "resume-run" or "cancel-run"
      or "review" or "remove";

  /// <summary>The multi-verb actions whose verbs are classified individually.</summary>
  private static bool IsMultiVerbAction(string actionName) => actionName is
      "lsp" or "mcp" or "computer" or "docx" or "pdf" or "pptx";

  /// <summary>True when <paramref name="verb"/> is a read-only verb of the multi-verb
  ///     <paramref name="actionName"/>; false for every other verb and tool.</summary>
  private static bool IsReadOnlyVerb(string actionName, string verb) => actionName switch
  {
    "lsp" => IsReadOnlyLspVerb(verb),
    "mcp" => verb is "list",
    "computer" => IsReadOnlyComputerVerb(verb),
    "docx" or "pptx" => verb is "read" or "extract",
    "pdf" => verb is "read" or "render",
    _ => false,
  };

  private static bool IsReadOnlyLspVerb(string verb) => verb is
      "definition" or "references" or "hover" or "document-symbols"
      or "workspace-symbols" or "implementation" or "call-hierarchy-incoming"
      or "call-hierarchy-outgoing" or "workspace-load";

  private static bool IsReadOnlyComputerVerb(string verb) => verb is
      "list_apps" or "list_windows" or "list_monitors" or "observe"
      or "locate_image" or "read_text" or "read_clipboard" or "changes";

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
}
