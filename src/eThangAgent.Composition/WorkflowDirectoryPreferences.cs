using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.Composition;

/// <summary>Strict parsing and durable keys for the configured workflow directories.
///     <para>THE STORED VALUE IS A JSON ARRAY OF {path, enabled} OBJECTS - the same shape the
///     session-file and skill-directory lists use, so one parser serves all three and a reader
///     that understood one understands them all.</para>
///     <para>A WORKFLOW DIRECTORY IS A PREFERENCE ROW, NEVER A FILE. The constitution forbids
///     the harness adding anything to the user's machine, and a configured directory is a
///     setting: it lives in app_preferences beside every other list the user edits.</para>
///     <para>ANYTHING THAT IS NOT EXACTLY THAT SHAPE IS A NAMED FAILURE. Nothing is silently
///     coerced, defaulted, or dropped; null or blank means unconfigured and parses to an empty
///     list.</para></summary>
public static class WorkflowDirectoryPreferences
{
  /// <summary>App-preference key holding the global workflow directory list.</summary>
  public const string GlobalKey = "workflow_directories:global";

  /// <summary>App-preference key prefix holding one workspace's workflow directory list. The
  ///     full key is <c>workflow_directories:ws:{workspaceRoot}</c>.</summary>
  public const string WorkspacePrefix = "workflow_directories:ws:";

  /// <summary>The named failure code every parse error carries.</summary>
  private const string ErrorCode = "InvalidWorkflowDirectories";

  /// <summary>The noun the parse errors name this list by.</summary>
  private const string EntryNoun = "workflow directory";

  /// <summary>The key one workspace's list is stored under.</summary>
  /// <param name="workspaceRoot">The workspace root.</param>
  public static string WorkspaceKey(string workspaceRoot) => WorkspacePrefix + workspaceRoot;

  /// <summary>Parses a stored preference value into the entries it holds, in stored order.
  ///     </summary>
  /// <param name="stored">The stored value, or null.</param>
  public static Result<IReadOnlyList<SessionFileEntry>> Parse(string? stored) =>
      PreferenceEntryListParser.Parse(stored, ErrorCode, EntryNoun);

  /// <summary>Serializes entries back to the stored JSON shape.</summary>
  /// <param name="entries">The entries to store.</param>
  public static string Serialize(IReadOnlyList<SessionFileEntry> entries) =>
      JsonSerializer.Serialize(entries);
}
