using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>The 'settings' tool: the model's door to the preference lists the user edits in
///     the Settings dialogs. Strict input, fixed output contract, errors as tool results.</summary>
public sealed class SettingsTool(ISettingsAccess access) : ITool
{
  private static readonly string[] Kinds = ["session_files", "skill_directories", "workflow_directories"];
  private static readonly string[] Scopes = ["global", "workspace"];
  private static readonly string[] AllowedKeys = ["timeoutSeconds", "action", "kind", "scope", "path"];

  private readonly ISettingsAccess _access = access ?? throw new ArgumentNullException(nameof(access));

  public ToolDefinition Definition { get; } = new(
      "settings",
      "Read and change the preference lists the user edits in the Settings dialogs: session files, " +
      "skill directories, and workflow directories, at the global scope or this workspace's. " +
      "timeoutSeconds and action are mandatory: action is exactly list, add, or remove (case-sensitive). " +
      "kind is session_files, skill_directories, or workflow_directories; required for add and remove, " +
      "optional for list (omitted lists all three). scope is global or workspace (default workspace). " +
      "path is required for add and remove: an absolute path, or a path relative to the workspace root " +
      "for workspace scope (a relative path is resolved and stored absolute). " +
      "A change is visible to the next agent session opened; the running session keeps the lists it " +
      "started with. Trusted directories are not reachable here: approving an external root is the " +
      "user's decision, made in the workspace settings window. " +
      "Output: list renders '[settings] <scope> <kind>' then one '- <path> (enabled|disabled)' line per " +
      "entry, or '[settings] <scope> <kind>: none configured'; add renders " +
      "'[settings] added <path> to <scope> <kind>' (or '... already configured'); remove renders " +
      "'[settings] removed <path> from <scope> <kind>'. Failures render 'Error [Code]: <message>' with " +
      "codes InvalidInput, InvalidSettings, NotFound, InvalidPath, UnsupportedKind.",
      [
        new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
        new ToolParameter("action", ToolParameterType.Text, "Exactly list, add, or remove (case-sensitive)."),
        new ToolParameter("kind", ToolParameterType.Text, "session_files, skill_directories, or workflow_directories."),
        new ToolParameter("scope", ToolParameterType.Text, "Optional: global or workspace (default workspace)."),
        new ToolParameter("path", ToolParameterType.Text, "add/remove: the path to configure or drop."),
      ],
      [ToolTimeout.ParameterName, "action"],
      Keywords: ["preferences", "config", "configuration", "session files", "skill directories", "workflow directories"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return budget.IsSuccess
        ? ToolExecution.RunAsync(input.Name, budget.Value.Timeout, token => RunAsync(budget.Value.Arguments, token), ct)
        : Task.FromResult(Fail(budget.Error));
  }

  private async Task<ToolResult> RunAsync(JsonElement args, CancellationToken ct)
  {
    if (ToolArguments.RejectUnknownParameters(args, AllowedKeys) is { } unknown)
    {
      return Fail(unknown);
    }

    Result<SettingsCall> parsed = ParseCall(args);
    return parsed.IsSuccess
        ? await DispatchAsync(parsed.Value, ct).ConfigureAwait(false)
        : Fail(parsed.Error);
  }

  private static Result<SettingsCall> ParseCall(JsonElement args)
  {
    Result<string> actionText = ToolArguments.RequireString(args, "action", "action is exactly list, add, or remove.");
    if (!actionText.IsSuccess)
    {
      return Result.Failure<SettingsCall>(actionText.Error);
    }

    Result<SettingsAction> action = ParseAction(actionText.Value);
    if (!action.IsSuccess)
    {
      return Result.Failure<SettingsCall>(action.Error);
    }

    Result<string?> kind = ToolArguments.OptionalString(args, "kind");
    Result<string?> scope = ToolArguments.OptionalString(args, "scope");
    Result<string?> path = ToolArguments.OptionalString(args, "path");
    if (!kind.IsSuccess)
    {
      return Result.Failure<SettingsCall>(kind.Error);
    }

    if (!scope.IsSuccess)
    {
      return Result.Failure<SettingsCall>(scope.Error);
    }

    if (!path.IsSuccess)
    {
      return Result.Failure<SettingsCall>(path.Error);
    }

    string scopeName = scope.Value ?? "workspace";
    return Scopes.Contains(scopeName, StringComparer.Ordinal)
        ? Result.Success(new SettingsCall(action.Value, kind.Value, scopeName, path.Value))
        : Result.Failure<SettingsCall>(new DomainError("InvalidInput", "scope must be exactly 'global' or 'workspace'."));
  }

  private static Result<SettingsAction> ParseAction(string text) => text switch
  {
    "list" => Result.Success(SettingsAction.List),
    "add" => Result.Success(SettingsAction.Add),
    "remove" => Result.Success(SettingsAction.Remove),
    _ => Result.Failure<SettingsAction>(new DomainError("InvalidInput",
        "action must be exactly list, add, or remove (case-sensitive).")),
  };

  private async Task<ToolResult> DispatchAsync(SettingsCall call, CancellationToken ct) => call.Action switch
  {
    SettingsAction.List => await ListAsync(call.Kind, call.Scope, ct).ConfigureAwait(false),
    SettingsAction.Add => await AddAsync(call, ct).ConfigureAwait(false),
    SettingsAction.Remove => await RemoveAsync(call, ct).ConfigureAwait(false),
    _ => throw new InvalidOperationException("unreachable: action is a validated enum"),
  };

  private async Task<ToolResult> ListAsync(string? kind, string scope, CancellationToken ct)
  {
    if (kind is not null && !Kinds.Contains(kind, StringComparer.Ordinal))
    {
      return Fail(UnsupportedKind(kind));
    }

    List<string> lines = [];
    foreach (string one in kind is null ? Kinds : [kind])
    {
      Result<IReadOnlyList<SettingEntry>> entries = await _access.ListAsync(one, scope, ct).ConfigureAwait(false);
      if (!entries.IsSuccess)
      {
        return Fail(entries.Error);
      }

      lines.AddRange(RenderEntries(one, scope, entries.Value));
    }

    return Ok(string.Join("\n", lines));
  }

  private static IEnumerable<string> RenderEntries(string kind, string scope, IReadOnlyList<SettingEntry> entries)
  {
    if (entries.Count == 0)
    {
      yield return $"[settings] {scope} {kind}: none configured";
      yield break;
    }

    yield return $"[settings] {scope} {kind}";
    foreach (SettingEntry entry in entries)
    {
      yield return $"- {entry.Path} ({(entry.Enabled ? "enabled" : "disabled")})";
    }
  }

  private async Task<ToolResult> AddAsync(SettingsCall call, CancellationToken ct)
  {
    if (RequireKindAndPath(call.Kind, call.Path) is { } problem)
    {
      return Fail(problem);
    }

    Result<IReadOnlyList<SettingEntry>> before = await _access.ListAsync(call.Kind!, call.Scope, ct).ConfigureAwait(false);
    if (!before.IsSuccess)
    {
      return Fail(before.Error);
    }

    Result<string> added = await _access.AddAsync(call.Kind!, call.Scope, call.Path!, ct).ConfigureAwait(false);
    if (!added.IsSuccess)
    {
      return Fail(added.Error);
    }

    bool existed = before.Value.Any(e => string.Equals(e.Path, added.Value, StringComparison.OrdinalIgnoreCase));
    return Ok(existed
        ? $"[settings] {added.Value} already configured in {call.Scope} {call.Kind}"
        : $"[settings] added {added.Value} to {call.Scope} {call.Kind}");
  }

  private async Task<ToolResult> RemoveAsync(SettingsCall call, CancellationToken ct)
  {
    if (RequireKindAndPath(call.Kind, call.Path) is { } problem)
    {
      return Fail(problem);
    }

    Result<string> removed = await _access.RemoveAsync(call.Kind!, call.Scope, call.Path!, ct).ConfigureAwait(false);
    return removed.IsSuccess
        ? Ok($"[settings] removed {removed.Value} from {call.Scope} {call.Kind}")
        : Fail(removed.Error);
  }

  private static DomainError? RequireKindAndPath(string? kind, string? path) => KindProblem(kind) ?? PathProblem(path);

  private static DomainError? KindProblem(string? kind) =>
      kind is null ? MissingKind() : UnknownKind(kind);

  private static DomainError MissingKind() =>
      new("InvalidInput", "kind is required for add and remove: " + string.Join(", ", Kinds) + ".");

  private static DomainError? UnknownKind(string kind) =>
      Kinds.Contains(kind, StringComparer.Ordinal) ? null : UnsupportedKind(kind);

  private static DomainError? PathProblem(string? path) =>
      string.IsNullOrWhiteSpace(path) ? new DomainError("InvalidInput", "path is required for add and remove.") : null;

  private static DomainError UnsupportedKind(string kind) => new("UnsupportedKind",
      $"kind must be exactly one of {string.Join(", ", Kinds)} (case-sensitive), but got '{kind}'.");

  private static ToolResult Ok(string content) => new(content, IsError: false);

  private static ToolResult Fail(DomainError error) => new($"Error [{error.Code}]: {error.Message}", true);

  private sealed record SettingsCall(SettingsAction Action, string? Kind, string Scope, string? Path);

  private enum SettingsAction
  {
    List,
    Add,
    Remove,
  }
}
