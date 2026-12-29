namespace eThangAgent.CapabilityDomain.Tests;

/// <summary>The plan mode classification table written out independently of the policy: every
///     action name and every multi-verb read-only verb the policy must classify, listed
///     literally so that a change on either side shows up as a failing test.</summary>
internal static class PlanModeInventory
{
  public static IReadOnlyList<string> ReadOnly { get; } =
  [
      "read", "read_image", "grep", "find_files",
      "git_status", "git_history", "working_diff",
      "web_fetch", "web_search",
      "skill_view", "skill_list", "skill_search", "skill_lint",
      "experiment", "cycle_check", "context_edit",
      "data_query", "db_query", "db_schema", "sqlite_query", "command_output",
      "status", "result", "launch",
      "get", "list", "find", "history", "verify",
      "validate", "show", "scripts", "index", "run-status",
  ];

  public static IReadOnlyList<string> Mutating { get; } =
  [
      "write", "write_markdown", "edit", "git_commit", "worktree",
      "compose_image", "image_transform", "http_request",
      "skill_registry", "skill_invoke", "settings", "openrouter_management",
      "resume", "cancel",
      "set", "delete", "append", "prune", "transition",
      "create", "edit-script", "start", "pause", "resume-run", "cancel-run", "review", "remove",
  ];

  public static IReadOnlyDictionary<string, IReadOnlyList<string>> MultiVerb { get; } =
      new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
      {
        ["lsp"] =
        [
            "definition", "references", "hover", "document-symbols",
            "workspace-symbols", "implementation", "call-hierarchy-incoming",
            "call-hierarchy-outgoing", "workspace-load",
        ],
        ["mcp"] = ["list"],
        ["computer"] =
        [
            "list_apps", "list_windows", "list_monitors", "observe",
            "locate_image", "read_text", "read_clipboard", "changes",
        ],
        ["docx"] = ["read", "extract"],
        ["pdf"] = ["read", "render"],
        ["pptx"] = ["read", "extract"],
      };
}
