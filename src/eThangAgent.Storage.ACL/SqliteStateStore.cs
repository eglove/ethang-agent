using System.Globalization;
using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;

/// <summary>State keys, transitions and the state event log over the shared app database.
///     <para>THE VERSION IS A COMPARE-AND-SWAP, not a read followed by a write: a set with an
///     expected version is one statement whose row count says whether it won, so two writers
///     cannot both believe they replaced the same value.</para></summary>
public sealed class SqliteStateStore(AppDatabase database) : IStateStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

  public async Task<StateKeyValue?> GetKeyAsync(string workspaceId, string ns, string name,
      CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    return await context.StateKeys
        .AsNoTracking()
        .Where(row => row.WorkspaceId == scope && row.Ns == ns && row.Name == name)
        .Select(row => new StateKeyValue(row.Ns, row.Name, row.Value, row.Version, row.UpdatedAt))
        .SingleOrDefaultAsync(ct).ConfigureAwait(false);
  }

  public async Task<IReadOnlyList<StateKeyValue>> ListKeysAsync(string workspaceId, string? ns,
      CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    IQueryable<StateKeyRow> query = context.StateKeys
        .AsNoTracking()
        .Where(row => row.WorkspaceId == scope);
    if (ns is not null)
    {
      query = query.Where(row => row.Ns == ns);
    }

    return await query
        .OrderBy(row => row.Ns)
        .ThenBy(row => row.Name)
        .Select(row => new StateKeyValue(row.Ns, row.Name, row.Value, row.Version, row.UpdatedAt))
        .ToListAsync(ct).ConfigureAwait(false);
  }

  public async Task<StateKeyValue?> SetKeyCasAsync(string workspaceId, string ns, string name,
      string value, int? expectedVersion, CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
    await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    DateTimeOffset now = DateTimeOffset.UtcNow;

    if (expectedVersion.HasValue)
    {
      int expected = expectedVersion.Value;
      int updated = await context.StateKeys
          .Where(row => row.WorkspaceId == scope && row.Ns == ns && row.Name == name
              && row.Version == expected)
          .ExecuteUpdateAsync(
              setters => setters
                  .SetProperty(row => row.Value, value)
                  .SetProperty(row => row.Version, row => row.Version + 1)
                  .SetProperty(row => row.UpdatedAt, now),
              ct).ConfigureAwait(false);
      if (updated == 0)
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return null;
      }
    }
    else
    {
      // EF HAS NO UPSERT, and SQLite's ON CONFLICT is the statement that expresses one: a read
      // followed by a write would lose the single-statement guarantee that makes two writers
      // safe. The stamp is formatted here because a parameter of a raw statement carries no
      // property for the timestamp converter to reach.
      string stamp = now.ToString("o", CultureInfo.InvariantCulture);
      FormattableString upsert =
          $"""
          INSERT INTO state_keys (workspace_id, ns, name, value, version, updated_at)
          VALUES ({scope}, {ns}, {name}, {value}, 1, {stamp})
          ON CONFLICT(workspace_id, ns, name) DO UPDATE SET
              value = {value}, version = state_keys.version + 1, updated_at = {stamp};
          """;
      _ = await context.Database.ExecuteSqlAsync(upsert, ct).ConfigureAwait(false);
    }

    StateKeyValue? row = await context.StateKeys
        .AsNoTracking()
        .Where(candidate => candidate.WorkspaceId == scope && candidate.Ns == ns && candidate.Name == name)
        .Select(candidate => new StateKeyValue(candidate.Ns, candidate.Name, candidate.Value, candidate.Version, candidate.UpdatedAt))
        .SingleOrDefaultAsync(ct).ConfigureAwait(false);
    await transaction.CommitAsync(ct).ConfigureAwait(false);
    return row;
  }

  public async Task<bool> DeleteKeyCasAsync(string workspaceId, string ns, string name,
      int? expectedVersion, CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    IQueryable<StateKeyRow> query = context.StateKeys
        .Where(row => row.WorkspaceId == scope && row.Ns == ns && row.Name == name);
    if (expectedVersion.HasValue)
    {
      int expected = expectedVersion.Value;
      query = query.Where(row => row.Version == expected);
    }

    return await query.ExecuteDeleteAsync(ct).ConfigureAwait(false) > 0;
  }

  public async Task<int> DeleteNamespacePrefixAsync(string workspaceId, string nsPrefix,
      CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    string like = nsPrefix + ".%";
    return await context.StateKeys
        .Where(row => row.WorkspaceId == scope
            && (row.Ns == nsPrefix || EF.Functions.Like(row.Ns, like)))
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
  }

  /// <summary>Full-text search over the state keys.
  ///     <para>THE MATCH AND THE SNIPPET ARE SQL AND STAY SQL: an FTS5 virtual table is not an
  ///     entity, so EF cannot compose this query. It runs through EF's connection so the
  ///     parameters, the transaction and the connection have one owner.</para></summary>
  public async Task<Result<IReadOnlyList<StateSearchHit>>> SearchKeysAsync(
      string workspaceId, string query, int limit, CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    try
    {
      List<StateSearchHit> hits = await context.Database
          .SqlQueryRaw<StateSearchHit>(
              """
              SELECT k.ns AS "Ns", k.name AS "Name", snippet(state_keys_fts, 0, '[', ']', '…', 12) AS "Snippet"
              FROM state_keys_fts f
              JOIN state_keys k ON k.rowid = f.rowid
              WHERE k.workspace_id = @scope AND state_keys_fts MATCH @query
              ORDER BY rank
              LIMIT @limit;
              """,
              new SqliteParameter("@scope", scope),
              new SqliteParameter("@query", query),
              new SqliteParameter("@limit", limit))
          .ToListAsync(ct).ConfigureAwait(false);
      return Result.Success<IReadOnlyList<StateSearchHit>>(hits);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<StateSearchHit>>(
          new DomainError("InvalidQuery", $"Full-text search rejected the query '{query}': {ex.Message}"));
    }
  }

  public async Task<TransitionRecord> InsertTransitionAsync(string workspaceId,
      TransitionRecord transition, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(transition);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    _ = context.Transitions.Add(new TransitionRow
    {
      Id = transition.Id,
      WorkspaceId = Scope(workspaceId),
      FromState = transition.From,
      ToState = transition.To,
      Summary = transition.Summary,
      EvidenceJson = JsonSerializer.Serialize(transition.Evidence),
      Status = transition.Status,
      CreatedAt = transition.CreatedAt,
    });
    _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
    return transition;
  }

  public async Task<IReadOnlyList<TransitionRecord>> GetTransitionsAsync(string workspaceId,
      IReadOnlyList<string> transitionIds, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(transitionIds);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    IQueryable<TransitionRow> query = context.Transitions
        .AsNoTracking()
        .Where(row => row.WorkspaceId == scope);
    if (transitionIds.Count == 0)
    {
      query = query.Where(row => row.Status == "pending").OrderBy(row => row.CreatedAt);
    }
    else
    {
      List<string> ids = [.. transitionIds];
      query = query.Where(row => ids.Contains(row.Id));
    }

    List<TransitionRow> rows = await query.ToListAsync(ct).ConfigureAwait(false);
    return [.. rows.Select(row => new TransitionRecord(
        row.Id,
        row.FromState,
        row.ToState,
        row.Summary,
        JsonSerializer.Deserialize<List<string>>(row.EvidenceJson) ?? [],
        row.Status,
        row.CreatedAt))];
  }

  public async Task SetTransitionStatusAsync(string workspaceId, string transitionId,
      string status, CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    _ = await context.Transitions
        .Where(row => row.WorkspaceId == scope && row.Id == transitionId)
        .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, status), ct)
        .ConfigureAwait(false);
  }

  public async Task AppendEventAsync(string workspaceId, string kind, string payloadJson,
      CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    _ = context.StateEvents.Add(new StateEventRow
    {
      WorkspaceId = Scope(workspaceId),
      Kind = kind,
      PayloadJson = payloadJson,
      OccurredAt = DateTimeOffset.UtcNow,
    });
    _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
  }

  public async Task<IReadOnlyList<StateEvent>> GetEventsAsync(string workspaceId, int limit,
      CancellationToken ct = default)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    string scope = Scope(workspaceId);
    return await context.StateEvents
        .AsNoTracking()
        .Where(row => row.WorkspaceId == scope)
        .OrderByDescending(row => row.Id)
        .Take(limit)
        .Select(row => new StateEvent(row.Id, row.Kind, row.PayloadJson, row.OccurredAt))
        .ToListAsync(ct).ConfigureAwait(false);
  }

  /// <summary>The workspace scope every statement binds: the id must already be a normalized
  ///     workspace identity, so two spellings of one directory cannot read different rows.
  ///     </summary>
  private static string Scope(string workspaceId) => WorkspaceIdentity.Require(workspaceId);
}
