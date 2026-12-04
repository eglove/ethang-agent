using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>The workspace's workflow scripts: where they may come from, and what the configured
///     directories hold.
///     <para>THE THREE FACTS TRAVEL TOGETHER because they answer one question - 'may this script
///     run, and what else is there' - and a caller that held one without the others would either
///     trust a path it could not check or list a catalog it could not start from.</para>
///     <para>THE DIRECTORY LIST IS READ PER CALL, NOT CAPTURED. A directory the user adds in
///     settings must be usable on the next scan, and a captured list would make a settings change
///     need a restart - which is exactly the polling-free contract section 6 asks for.</para>
///     <para>A HOST WITH NO WORKSPACE TRUSTS NOTHING. A path is allowed because it sits inside
///     the workspace or a directory the user approved; a host that knows neither cannot say
///     that, so it refuses rather than assuming.</para></summary>
/// <param name="catalog">The catalog that reads the directories, or null on a host that reads
///     none.</param>
/// <param name="workspaceRoot">The workspace root, or null when the host has none.</param>
/// <param name="directories">The configured workflow directories, read per call.</param>
public sealed class WorkflowScriptLocator(
    WorkflowScriptCatalogService? catalog,
    string? workspaceRoot,
    Func<IReadOnlyList<WorkflowDirectory>>? directories = null)
{
  /// <summary>The catalog, or null on a host that reads no directory.</summary>
  public WorkflowScriptCatalogService? Catalog { get; } = catalog;

  /// <summary>The workspace root, or null when the host has none.</summary>
  public string? WorkspaceRoot { get; } = workspaceRoot;

  /// <summary>The configured directories as they now stand, never null.</summary>
  public IReadOnlyList<WorkflowDirectory> Directories => directories?.Invoke() ?? [];

  /// <summary>Why <paramref name="path"/> may not be used, or null when it may.</summary>
  /// <param name="path">The script path.</param>
  public DomainError? Refusal(string? path) =>
      WorkspaceRoot is { } root
          ? WorkflowScriptTrust.Refusal(path, root, Directories)
          : new DomainError("WorkflowScriptOutsideTrustedDirectories",
              $"'{path}' cannot be used: this host has no workspace to trust a script path against.");

  /// <summary>Lists the scripts the configured directories hold.</summary>
  /// <param name="ct">Cancellation.</param>
  public Task<Result<WorkflowScriptCatalog>> ListAsync(CancellationToken ct = default) =>
      Catalog is { } reader
          ? reader.ListAsync(Directories, ct)
          : Task.FromResult(Result.Success(WorkflowScriptCatalog.Empty));
}
