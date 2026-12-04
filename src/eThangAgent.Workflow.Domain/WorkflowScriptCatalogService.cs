using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Reads the configured workflow directories and answers what scripts they hold.
///     <para>ONE PASS PER CALL, AND NO MEMO. A catalog is read to answer 'what can I start'
///     and 'has this changed', and both answers are about files a person may have edited a
///     second ago - a memo would answer the previous question. The scan is event-driven at the
///     surface that calls it, so nothing polls this.</para>
///     <para>SHADOWING IS RESOLVED HERE. Directories are scanned global first and workspace
///     last, and a name already seen is kept as a collision diagnostic rather than listed
///     twice, so the visible list names each script once and names the copy it shadowed.
///     </para>
///     <para>COMPILATION IS CONSULTED, NOT ASSUMED. Every entry is compiled so the listing can
///     say whether it runs and, when it does not, carry the first error - a script that cannot
///     compile is exactly the one its author needs to see.</para></summary>
/// <param name="source">Where the files are read from.</param>
/// <param name="validator">What answers whether a script compiles.</param>
/// <param name="store">The runs, read to say what each script last did.</param>
public sealed class WorkflowScriptCatalogService(
    IWorkflowScriptSource source,
    IWorkflowScriptValidator validator,
    IWorkflowStore? store = null)
{
  private readonly IWorkflowScriptSource _source =
      source ?? throw new ArgumentNullException(nameof(source));
  private readonly IWorkflowScriptValidator _validator =
      validator ?? throw new ArgumentNullException(nameof(validator));
  private readonly IWorkflowStore? _store = store;

  /// <summary>Lists every script the configured directories hold.
  ///     <para>A DIRECTORY THAT CANNOT BE READ IS A DIAGNOSTIC, not a failed listing: a
  ///     configured directory may have been moved or deleted since it was approved, and the
  ///     other directories still hold scripts worth starting.</para></summary>
  /// <param name="directories">The configured directories.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<WorkflowScriptCatalog>> ListAsync(
      IReadOnlyList<WorkflowDirectory> directories, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(directories);
    List<string> diagnostics = [];
    List<(int Index, WorkflowDirectory Directory, WorkflowScriptFile File)> candidates = [];
    foreach (WorkflowDirectory directory in WorkflowDirectories.Ordered(directories))
    {
      Result<WorkflowScriptDirectoryLoad> load = await _source
          .ListAsync(directory.Path, ct).ConfigureAwait(false);
      if (!load.IsSuccess)
      {
        diagnostics.Add($"directory unavailable {directory.Path}: {load.Error.Message}");
        continue;
      }

      diagnostics.AddRange(load.Value.Diagnostics);
      foreach (WorkflowScriptFile file in load.Value.Files)
      {
        candidates.Add((candidates.Count, directory, file));
      }
    }

    List<(int Index, string Line)> collisions = [];
    List<WorkflowScriptEntry> winners = [];
    Dictionary<string, int> winnerByName = [with(StringComparer.Ordinal)];
    HashSet<string> reported = [with(StringComparer.Ordinal)];
    foreach ((int index, WorkflowDirectory directory, WorkflowScriptFile file) in candidates)
    {
      WorkflowScriptEntry entry = await EntryAsync(file, directory.Scope, ct).ConfigureAwait(false);
      if (winnerByName.TryGetValue(entry.Name, out int shadowed))
      {
        // THE LATER DIRECTORY SHADOWS THE EARLIER ONE, which is what makes a workspace script win
        // over a global one of the same name: the scan walks global first and workspace last, so
        // the entry that replaces is the one the user configured most locally.
        if (reported.Add(entry.Name))
        {
          collisions.Add((index, $"[collision] {entry.Name} ({Label(winners[shadowed].Scope)}) shadowed by "
              + $"{Label(entry.Scope)}"));
        }

        winners[shadowed] = entry;
        continue;
      }

      winnerByName[entry.Name] = winners.Count;
      winners.Add(entry);
    }

    diagnostics.AddRange(collisions.OrderBy(collision => collision.Index)
        .Select(collision => collision.Line));
    return Result.Success(new WorkflowScriptCatalog(
        [.. winners.OrderBy(entry => entry.Name, StringComparer.Ordinal)], [.. diagnostics]));
  }

  /// <summary>The entry one file produces: its header, its fingerprint, whether it compiles, and
  ///     what its last run did.</summary>
  /// <param name="file">The file to describe.</param>
  /// <param name="scope">The scope of the directory it came from.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<WorkflowScriptEntry> EntryAsync(WorkflowScriptFile file,
      WorkflowDirectoryScope scope, CancellationToken ct)
  {
    WorkflowScriptHeader header = WorkflowScriptHeader.Read(file.Text,
        Path.GetFileNameWithoutExtension(file.Path));
    string fingerprint = WorkflowScriptFingerprint.Of(file.Text);
    WorkflowScriptEntry entry = new(file.Path, header.Name, header.Description, scope,
        fingerprint)
    {
      CompileError = FirstError(file.Text),
    };
    return await WithLastRunAsync(entry, ct).ConfigureAwait(false);
  }

  /// <summary>The first compiler error <paramref name="script"/> earns, or null when it
  ///     compiles.</summary>
  /// <param name="script">The script to compile.</param>
  private string? FirstError(string script)
  {
    Result<WorkflowScriptReport> report = _validator.Validate(script);
    return report switch
    {
      { IsSuccess: false } => report.Error.Message,
      { Value.Errors.Count: > 0 } => report.Value.Errors[0].ToString(),
      _ => null,
    };
  }

  /// <summary><paramref name="entry"/> with the run that last executed this path, when one
  ///     did.
  ///     <para>THE PATH IS THE LINK, NOT THE NAME. A script is a file, so the run that executed
  ///     this file is the one whose definition recorded this path - and a run of a definition
  ///     the catalog no longer holds still answers, because the file is what the entry is.
  ///     </para></summary>
  /// <param name="entry">The entry to decorate.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<WorkflowScriptEntry> WithLastRunAsync(WorkflowScriptEntry entry,
      CancellationToken ct)
  {
    if (_store is null)
    {
      return entry;
    }

    Result<WorkflowCatalog> listed = await _store.ListAsync(null, ct).ConfigureAwait(false);
    if (!listed.IsSuccess)
    {
      return entry;
    }

    WorkflowDefinition? definition = listed.Value.Workflows.FirstOrDefault(workflow =>
        string.Equals(Normalized(workflow.ScriptPath), Normalized(entry.Path),
            StringComparison.OrdinalIgnoreCase));
    if (definition is null)
    {
      return entry;
    }

    Result<IReadOnlyList<WorkflowRun>> runs = await _store.ListRunsAsync(definition.Id, ct)
        .ConfigureAwait(false);
    if (!runs.IsSuccess || runs.Value.Count == 0)
    {
      return entry;
    }

    WorkflowRun newest = runs.Value[0];
    return entry with
    {
      LastRunFingerprint = newest.ScriptFingerprint,
      LastRunId = newest.Id,
      LastRunStatus = newest.Status,
    };
  }

  /// <summary>The label a scope is announced by, matching the skill catalog's own words.
  ///     </summary>
  /// <param name="scope">The scope to label.</param>
  private static string Label(WorkflowDirectoryScope scope) =>
      scope == WorkflowDirectoryScope.Global ? "global directory" : "workspace directory";

  /// <summary><paramref name="path"/> with its separators normalized, so two spellings of one
  ///     file compare equal.</summary>
  /// <param name="path">The path to normalize.</param>
  private static string Normalized(string? path) =>
      (path ?? string.Empty).Trim().Replace('\\', '/').TrimEnd('/');
}
