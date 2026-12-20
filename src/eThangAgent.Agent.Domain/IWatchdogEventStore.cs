using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain;

/// <summary>Persistence seam for watchdog events. Implemented by storage ACLs; the
///     domain and application layers depend only on this interface.</summary>
public interface IWatchdogEventStore
{
  Task<Result<string>> AppendAsync(WatchdogEvent evt, CancellationToken ct = default);

  /// <summary>The most recent events, newest first, bounded by limit.</summary>
  Task<Result<IReadOnlyList<WatchdogEvent>>> ListRecentAsync(int limit, CancellationToken ct = default);

  /// <summary>Recent rows of ONE kind, newest first - the resource indicator's read
  ///     path (spec D14). The table finally has a reader.</summary>
  Task<Result<IReadOnlyList<WatchdogEvent>>> ListRecentByKindAsync(
      WatchdogEventKind kind, int limit, CancellationToken ct = default);

  /// <summary>Recent rows of ONE kind belonging to ONE workspace, newest first. One app
  ///     database serves every workspace, so a reader that shows a single workspace's
  ///     history selects on the row's workspace stamp rather than filtering the whole
  ///     table's newest rows after the fact.</summary>
  /// <param name="kind">Which kind of event to read.</param>
  /// <param name="workspaceId">The normalized workspace identity whose rows to read.</param>
  /// <param name="limit">The most rows to return.</param>
  /// <param name="ct">Cancellation for the read.</param>
  /// <remarks>IMPLEMENTATIONS THAT CAN ANSWER CHEAPLY MUST. This default reads the newest
  ///     rows of the kind and keeps the ones stamped with the workspace, so a store that
  ///     does not override it still answers correctly at the cost of reading rows that
  ///     belong to other workspaces.</remarks>
  async Task<Result<IReadOnlyList<WatchdogEvent>>> ListRecentByKindForWorkspaceAsync(
      WatchdogEventKind kind, string workspaceId, int limit, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);
    Result<IReadOnlyList<WatchdogEvent>> rows =
        await ListRecentByKindAsync(kind, limit, ct).ConfigureAwait(false);
    return rows.IsSuccess
        ? Result.Success<IReadOnlyList<WatchdogEvent>>([.. rows.Value.Where(row =>
            string.Equals(row.WorkspaceId, workspaceId, StringComparison.Ordinal))])
        : Result.Failure<IReadOnlyList<WatchdogEvent>>(rows.Error);
  }

  /// <summary>How many events of one kind exist for one agent - the retry-attempt ledger.</summary>
  Task<Result<int>> CountKindForAgentAsync(AgentId agentId, WatchdogEventKind kind, CancellationToken ct = default);
}
