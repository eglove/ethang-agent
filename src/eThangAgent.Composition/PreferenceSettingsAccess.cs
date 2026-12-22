using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;

namespace eThangAgent.Composition;

/// <summary>The settings seam over the app preference store: the same keys, the same strict
///     parsers, and the same stored shape the Settings dialogs write, so a list the model
///     edits and a list the user edits are one list and cannot disagree.
///     <para>A CHANGE IS VISIBLE TO THE NEXT SESSION: the session factory reads these rows
///     when it builds a container, so an entry added here is picked up by the next agent
///     opened without restarting the app.</para></summary>
public sealed class PreferenceSettingsAccess(IAppPreferenceStore preferences, string workspaceRoot)
    : ISettingsAccess
{
  private readonly IAppPreferenceStore _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
  private readonly string _workspaceRoot = workspaceRoot ?? string.Empty;

  /// <inheritdoc />
  public async Task<Result<IReadOnlyList<SettingEntry>>> ListAsync(string kind, string scope, CancellationToken ct = default)
  {
    Result<PreferenceList> list = ListFor(kind, scope);
    if (!list.IsSuccess)
    {
      return Result.Failure<IReadOnlyList<SettingEntry>>(list.Error);
    }

    string? stored = await _preferences.GetAsync(list.Value.Key, ct).ConfigureAwait(false);
    return Parse(list.Value, stored);
  }

  /// <inheritdoc />
  public async Task<Result<string>> AddAsync(string kind, string scope, string path, CancellationToken ct = default)
  {
    Result<PreferenceList> list = ListFor(kind, scope);
    if (!list.IsSuccess)
    {
      return Result.Failure<string>(list.Error);
    }

    Result<string> normalized = Normalize(path, scope);
    if (!normalized.IsSuccess)
    {
      return normalized;
    }

    Result<IReadOnlyList<SettingEntry>> current = await ListAsync(kind, scope, ct).ConfigureAwait(false);
    if (!current.IsSuccess)
    {
      return Result.Failure<string>(current.Error);
    }

    List<SettingEntry> entries = [.. current.Value];
    int index = entries.FindIndex(e => SamePath(e.Path, normalized.Value));
    if (index >= 0)
    {
      entries[index] = entries[index] with { Enabled = true };
    }
    else
    {
      entries.Add(new SettingEntry(normalized.Value, Enabled: true));
    }

    Result<bool> written = await WriteAsync(list.Value, entries, ct).ConfigureAwait(false);
    return written.IsSuccess ? Result.Success(normalized.Value) : Result.Failure<string>(written.Error);
  }

  /// <inheritdoc />
  public async Task<Result<string>> RemoveAsync(string kind, string scope, string path, CancellationToken ct = default)
  {
    Result<PreferenceList> list = ListFor(kind, scope);
    if (!list.IsSuccess)
    {
      return Result.Failure<string>(list.Error);
    }

    Result<string> normalized = Normalize(path, scope);
    if (!normalized.IsSuccess)
    {
      return normalized;
    }

    Result<IReadOnlyList<SettingEntry>> current = await ListAsync(kind, scope, ct).ConfigureAwait(false);
    if (!current.IsSuccess)
    {
      return Result.Failure<string>(current.Error);
    }

    List<SettingEntry> entries = [.. current.Value];
    int index = entries.FindIndex(e => SamePath(e.Path, normalized.Value));
    if (index < 0)
    {
      return Result.Failure<string>(new DomainError("NotFound",
          $"'{path}' is not configured in {scope} {kind}."));
    }

    string removed = entries[index].Path;
    entries.RemoveAt(index);
    Result<bool> written = await WriteAsync(list.Value, entries, ct).ConfigureAwait(false);
    return written.IsSuccess ? Result.Success(removed) : Result.Failure<string>(written.Error);
  }

  /// <summary>The preference key, parser, and serializer one kind and scope name. An unknown
  ///     kind is a named failure, never a silent default.</summary>
  private Result<PreferenceList> ListFor(string kind, string scope) => (kind, scope) switch
  {
    ("session_files", "global") => Result.Success(new PreferenceList(
        SessionFilePreferences.GlobalKey, SessionFilePreferences.Parse, SessionFilePreferences.Serialize)),
    ("session_files", "workspace") => Result.Success(new PreferenceList(
        SessionFilePreferences.WorkspaceKey(_workspaceRoot), SessionFilePreferences.Parse, SessionFilePreferences.Serialize)),
    ("skill_directories", "global") => Result.Success(new PreferenceList(
        SkillDirectoryPreferences.GlobalKey, SkillDirectoryPreferences.Parse, SkillDirectoryPreferences.Serialize)),
    ("skill_directories", "workspace") => Result.Success(new PreferenceList(
        SkillDirectoryPreferences.WorkspaceKey(_workspaceRoot), SkillDirectoryPreferences.Parse, SkillDirectoryPreferences.Serialize)),
    ("workflow_directories", "global") => Result.Success(new PreferenceList(
        WorkflowDirectoryPreferences.GlobalKey, WorkflowDirectoryPreferences.Parse, WorkflowDirectoryPreferences.Serialize)),
    ("workflow_directories", "workspace") => Result.Success(new PreferenceList(
        WorkflowDirectoryPreferences.WorkspaceKey(_workspaceRoot), WorkflowDirectoryPreferences.Parse, WorkflowDirectoryPreferences.Serialize)),
    _ => Result.Failure<PreferenceList>(new DomainError("UnsupportedKind",
        $"No preference list named '{kind}' at scope '{scope}'.")),
  };

  private static Result<IReadOnlyList<SettingEntry>> Parse(PreferenceList list, string? stored)
  {
    Result<IReadOnlyList<SessionFileEntry>> parsed = list.Read(stored);
    return parsed.IsSuccess
        ? Result.Success<IReadOnlyList<SettingEntry>>([.. parsed.Value.Select(e => new SettingEntry(e.Path, e.Enabled))])
        : Result.Failure<IReadOnlyList<SettingEntry>>(new DomainError("InvalidSettings", parsed.Error.Message));
  }

  private async Task<Result<bool>> WriteAsync(PreferenceList list, IReadOnlyList<SettingEntry> entries,
      CancellationToken ct)
  {
    IReadOnlyList<SessionFileEntry> stored = [.. entries.Select(e => new SessionFileEntry(e.Path, e.Enabled))];
    bool landed = stored.Count == 0
        ? await _preferences.DeleteAsync(list.Key, ct).ConfigureAwait(false)
        : await _preferences.SetAsync(list.Key, list.Serialize(stored), ct).ConfigureAwait(false);
    return landed
        ? Result.Success(true)
        : Result.Failure<bool>(new DomainError("StorageUnavailable",
            $"The preference '{list.Key}' could not be written."));
  }

  /// <summary>A relative path resolves against the workspace root; a global entry has no
  ///     workspace anchor, so it must be absolute.</summary>
  private Result<string> Normalize(string path, string scope) =>
      string.IsNullOrWhiteSpace(path)
          ? Result.Failure<string>(new DomainError("InvalidPath", "path must be a non-empty string."))
          : Resolve(path.Trim(), scope);

  private Result<string> Resolve(string trimmed, string scope) =>
      Path.IsPathFullyQualified(trimmed)
          ? Result.Success(Path.GetFullPath(trimmed))
          : Unanchored(trimmed, scope);

  private Result<string> Unanchored(string trimmed, string scope) =>
      scope == "global" || _workspaceRoot.Length == 0
          ? Result.Failure<string>(new DomainError("InvalidPath",
              $"'{trimmed}' is not an absolute path, and a {scope} entry has no workspace root to resolve it against."))
          : Result.Success(Path.GetFullPath(trimmed, _workspaceRoot));

  /// <summary>Two paths name the same entry when their full forms match case-insensitively,
  ///     so a separator or casing difference between what was stored and what a caller typed
  ///     never leaves a duplicate or a missed removal.</summary>
  private static bool SamePath(string left, string right)
  {
    try
    {
      return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
    }
    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
    {
      return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
  }

  private sealed record PreferenceList(
      string Key,
      Func<string?, Result<IReadOnlyList<SessionFileEntry>>> Read,
      Func<IReadOnlyList<SessionFileEntry>, string> Serialize);
}
