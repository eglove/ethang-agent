using eThangAgent.ModelDomain;
using eThangAgent.StateDomain;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>The seams a workspace UI is handed, and the container they came from.
///     <para>THE CONTAINER IS THE CONTEXT'S TO DISPOSE. The host keeps the concrete object
///     and disposes it when the tab goes away, so the workspace's own services are released
///     with the UI that read them.</para></summary>
public sealed class WorkspaceUiContext : IWorkspaceUiContext, IAsyncDisposable
{
  /// <inheritdoc />
  public required string WorkspaceRoot { get; init; }

  /// <inheritdoc />
  public required string WorkspaceId { get; init; }

  /// <inheritdoc />
  public required IGitRepositoryAccess Git { get; init; }

  /// <inheritdoc />
  public required IExperimentLedgerAccess Ledger { get; init; }

  /// <inheritdoc />
  public required IWorkflowStore Workflows { get; init; }

  /// <inheritdoc />
  public required ISelfDatabaseAccess Database { get; init; }

  /// <inheritdoc />
  public required IStateStore State { get; init; }

  /// <inheritdoc />
  public required IUsageQueries Usage { get; init; }

  /// <summary>What disposing this context releases, or null when it owns nothing.
  ///     </summary>
  public IAsyncDisposable? Owner { get; init; }

  /// <inheritdoc />
  public ValueTask DisposeAsync() =>
      Owner is null ? ValueTask.CompletedTask : Owner.DisposeAsync();
}
