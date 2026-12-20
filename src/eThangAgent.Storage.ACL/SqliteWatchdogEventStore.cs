using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using Microsoft.EntityFrameworkCore;

namespace eThangAgent.Storage.ACL;

/// <summary>Append-only audit trail of watchdog decisions. Rows are written best-effort by the
///     watchdog; retry attempts are derived here by counting RetrySpawned rows per agent.</summary>
public sealed class SqliteWatchdogEventStore(AppDatabase database) : IWatchdogEventStore
{
  private readonly AppDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

  /// <summary>How long an identical event coalesces into the row already there. Inside the
  ///     window the occurrences advance and the row's id does not change; outside it, a new row
  ///     starts, so a condition that keeps recurring over hours still leaves a trail of when it
  ///     began rather than one row with a number nobody can place in time.</summary>
  public static readonly TimeSpan CoalescingWindow = TimeSpan.FromHours(1);

  /// <summary>Records one event, coalescing it onto the row that already carries the same
  ///     (agent, kind, detail) when one was seen inside <see cref="CoalescingWindow"/>.
  ///     <para>THE SAME EVENT REPEATED IS ONE FACT: one orphan-repair line was written 596
  ///     times, and a retention sweep cannot fix that - it would delete the older 500 and leave
  ///     the 596th to be written tomorrow. Advancing a count and a last-seen stamp on the row
  ///     that is already there is what makes the table's distinct-to-total ratio describe the
  ///     events rather than the clock.</para>
  ///     <para>THE MATCH IS THE WHOLE IDENTITY, agent included: with a null agent_id the
  ///     process-scope rows (RSS breaches, sustained usage) coalesce among themselves, and an
  ///     agent-scoped row never absorbs another agent's.</para>
  ///     <para>THE ID RETURNED IS THE ROW THAT NOW HOLDS THE EVENT, which is the existing row's
  ///     when it coalesced. A caller that records the returned id records where the event
  ///     actually lives.</para></summary>
  /// <param name="evt">The event to record.</param>
  /// <param name="ct">Cancellation for the write.</param>
  public async Task<Result<string>> AppendAsync(WatchdogEvent evt, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(evt);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _db.CreateDbContext();
#pragma warning restore CA2007
    string kind = evt.Kind.ToString();
    string? agent = evt.AgentId?.Value.ToString();
    DateTimeOffset created = evt.CreatedAt;
    DateTimeOffset cutoff = evt.CreatedAt.Subtract(CoalescingWindow);

    // One statement, so the lookup and the write cannot be split by a concurrent append: the
    // update either finds the row the coalescing index names or it does not, and the insert that
    // follows a miss is the same row a second writer would have updated.
    int coalesced = await context.WatchdogEvents
        .Where(row => row.AgentId == agent && row.Kind == kind && row.Detail == evt.Detail
            && row.LastSeenAt >= cutoff)
        .ExecuteUpdateAsync(
            setters => setters
                .SetProperty(row => row.Occurrences, row => row.Occurrences + 1)
                .SetProperty(row => row.LastSeenAt, created),
            ct).ConfigureAwait(false);
    if (coalesced > 0)
    {
      return Result.Success(await CoalescedRowIdAsync(context, agent, kind, evt.Detail, cutoff, evt, ct)
          .ConfigureAwait(false));
    }

    _ = context.WatchdogEvents.Add(new WatchdogEventRow
    {
      Id = evt.Id.ToString(),
      AgentId = agent,
      Kind = kind,
      Detail = evt.Detail,
      Attempt = evt.Attempt,
      RssMb = evt.RssMb,
      CreatedAt = created,
      Occurrences = 1,
      LastSeenAt = created,
      WorkspaceId = evt.WorkspaceId,
    });
    _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
    return Result.Success(evt.Id.ToString());
  }

  /// <summary>The id of the row an event coalesced onto: the one the coalescing index names,
  ///     newest first, which is the row the update just advanced.</summary>
  private static async Task<string> CoalescedRowIdAsync(AppDbContext context, string? agent, string kind,
      string detail, DateTimeOffset cutoff, WatchdogEvent evt, CancellationToken ct)
  {
    string? id = await context.WatchdogEvents
        .AsNoTracking()
        .Where(row => row.AgentId == agent && row.Kind == kind && row.Detail == detail
            && row.LastSeenAt >= cutoff)
        .OrderByDescending(row => row.LastSeenAt)
        .Select(row => row.Id)
        .FirstOrDefaultAsync(ct).ConfigureAwait(false);
    return id ?? evt.Id.ToString();
  }

  public async Task<Result<IReadOnlyList<WatchdogEvent>>> ListRecentAsync(int limit, CancellationToken ct = default)
  {
    if (limit < 0)
    {
      // Strict boundary: SQLite would read a negative LIMIT as unbounded.
      return Result.Failure<IReadOnlyList<WatchdogEvent>>(new DomainError("InvalidLimit",
          "limit must not be negative."));
    }

    return await ListAsync(limit, kind: null, ct).ConfigureAwait(false);
  }

  public async Task<Result<IReadOnlyList<WatchdogEvent>>> ListRecentByKindAsync(
      WatchdogEventKind kind, int limit, CancellationToken ct = default)
  {
    if (limit < 0)
    {
      // Strict boundary: SQLite would read a negative LIMIT as unbounded.
      return Result.Failure<IReadOnlyList<WatchdogEvent>>(new DomainError("InvalidLimit",
          "limit must not be negative."));
    }

    return await ListAsync(limit, kind.ToString(), ct).ConfigureAwait(false);
  }

  public async Task<Result<IReadOnlyList<WatchdogEvent>>> ListRecentByKindForWorkspaceAsync(
      WatchdogEventKind kind, string workspaceId, int limit, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);
    if (limit < 0)
    {
      // Strict boundary: SQLite would read a negative LIMIT as unbounded.
      return Result.Failure<IReadOnlyList<WatchdogEvent>>(new DomainError("InvalidLimit",
          "limit must not be negative."));
    }

    return await ListAsync(limit, kind.ToString(), ct, workspaceId).ConfigureAwait(false);
  }

  public async Task<Result<int>> CountKindForAgentAsync(AgentId agentId, WatchdogEventKind kind, CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _db.CreateDbContext();
#pragma warning restore CA2007
    string agent = agentId.Value.ToString();
    string kindName = kind.ToString();
    int count = await context.WatchdogEvents
        .Where(row => row.AgentId == agent && row.Kind == kindName)
        .SumAsync(row => row.Occurrences, ct).ConfigureAwait(false);
    return Result.Success(count);
  }

  private async Task<Result<IReadOnlyList<WatchdogEvent>>> ListAsync(int limit, string? kind,
      CancellationToken ct, string? workspaceId = null)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _db.CreateDbContext();
#pragma warning restore CA2007
    IQueryable<WatchdogEventRow> query = context.WatchdogEvents.AsNoTracking();
    if (kind is not null)
    {
      query = query.Where(row => row.Kind == kind);
    }

    if (workspaceId is not null)
    {
      query = query.Where(row => row.WorkspaceId == workspaceId);
    }

    List<WatchdogEventRow> rows = await query
        .OrderByDescending(row => row.LastSeenAt ?? row.CreatedAt)
        .Take(limit)
        .ToListAsync(ct).ConfigureAwait(false);
    List<WatchdogEvent> events = [];
    foreach (WatchdogEventRow row in rows)
    {
      if (Map(row) is { } evt)
      {
        events.Add(evt);
      }
    }

    return Result.Success<IReadOnlyList<WatchdogEvent>>(events);
  }

  /// <summary>Reads one row; a kind string that no longer parses is schema corruption and
  ///     surfaces as a skipped row rather than a silently defaulted one.</summary>
  private static WatchdogEvent? Map(WatchdogEventRow row)
  {
    if (!Enum.TryParse(row.Kind, out WatchdogEventKind kind))
    {
      return null;
    }

    AgentId? agentId = row.AgentId is null ? null : new AgentId(Guid.Parse(row.AgentId));
    // A row written before the count existed holds 1, which is what it was.
    return new WatchdogEvent(Guid.Parse(row.Id), agentId, kind, row.Detail, row.Attempt, row.RssMb,
        row.CreatedAt, row.Occurrences, row.LastSeenAt, row.WorkspaceId);
  }
}
