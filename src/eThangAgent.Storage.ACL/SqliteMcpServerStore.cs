using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Mcp;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;

/// <summary>Persistence for configured MCP servers and their OAuth tokens (issues #102/#103)
///     over the V15 tables. Scope visibility is the reader's contract: a null-workspace row is
///     global and visible to every workspace read; a workspace row is visible only to its own
///     workspace (B2). Name is unique per scope, enforced by the schema's partial unique indexes
///     and surfaced as McpDuplicateName. Deleting a server removes its token rows in the same
///     transaction, so no orphan tokens survive (B3). Expected failures flow as DomainErrors
///     through Result; storage faults surface as StorageUnavailable, never exceptions.</summary>
public sealed class SqliteMcpServerStore(AppDatabase database, IApiKeyProtector protector) : IMcpServerStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
  private readonly IApiKeyProtector _protector = protector ?? throw new ArgumentNullException(nameof(protector));

  public async Task<Result<IReadOnlyList<McpServerConfig>>> ListAsync(string workspaceId, CancellationToken ct = default)
  {
    string scope = WorkspaceIdentity.Require(workspaceId);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      List<McpServerRow> rows = await context.McpServers
          .AsNoTracking()
          .Where(row => row.WorkspaceId == null || row.WorkspaceId == scope)
          .OrderBy(row => row.Name)
          .ToListAsync(ct).ConfigureAwait(false);
      return Result.Success<IReadOnlyList<McpServerConfig>>([.. rows.Select(Map)]);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<McpServerConfig>>(Unavailable(ex));
    }
  }

  public async Task<Result<McpServerConfig>> GetAsync(int id, string workspaceId, CancellationToken ct = default)
  {
    string scope = WorkspaceIdentity.Require(workspaceId);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      return await ReadAsync(context, id, scope, ct).ConfigureAwait(false);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<McpServerConfig>(Unavailable(ex));
    }
  }

  public async Task<Result<McpServerConfig>> AddAsync(McpServerConfig server, CancellationToken ct = default)
  {
    Validate(server);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      if (await NameTakenAsync(context, server, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<McpServerConfig>(DuplicateName(server));
      }

      McpServerRow row = ToRow(server);
      _ = context.McpServers.Add(row);
      try
      {
        _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      }
      catch (DbUpdateException ex) when (IsUniqueViolation(ex))
      {
        // The partial unique index refused the name within this scope.
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<McpServerConfig>(DuplicateName(server));
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(server with { Id = row.Id });
    }
    catch (SqliteException ex)
    {
      return Result.Failure<McpServerConfig>(Unavailable(ex));
    }
  }

  public async Task<Result<McpServerConfig>> UpdateAsync(McpServerConfig server, CancellationToken ct = default)
  {
    Validate(server);
    if (server.Id <= 0)
    {
      throw new ArgumentException("Server id must be a positive store-assigned id.", nameof(server));
    }

    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      // The duplicate-name check runs inside the transaction so a concurrent rename
      // cannot slip past it between check and update.
      if (await NameTakenAsync(context, server, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<McpServerConfig>(DuplicateName(server));
      }

      int updated = await context.McpServers
          .Where(row => row.Id == server.Id)
          .ExecuteUpdateAsync(
              setters => setters
                  .SetProperty(row => row.Name, server.Name)
                  .SetProperty(row => row.Transport, TransportText(server.Transport))
                  .SetProperty(row => row.CommandOrUrl, server.CommandOrUrl)
                  .SetProperty(row => row.ArgsJson, server.ArgsJson)
                  .SetProperty(row => row.EnvJson, server.EnvJson)
                  .SetProperty(row => row.HeadersJson, server.HeadersJson)
                  .SetProperty(row => row.ApprovalState, ApprovalText(server.ApprovalState))
                  .SetProperty(row => row.PinnedVersion, server.PinnedVersion)
                  .SetProperty(row => row.GateMode, GateText(server.GateMode)),
              ct).ConfigureAwait(false);
      if (updated == 0)
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<McpServerConfig>(NotFound(server.Id));
      }

      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(server);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<McpServerConfig>(Unavailable(ex));
    }
  }

  public async Task<Result<bool>> DeleteAsync(int id, string workspaceId, CancellationToken ct = default)
  {
    string scope = WorkspaceIdentity.Require(workspaceId);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      // Scope check first: an id outside the reading workspace's scope fails
      // McpServerNotFound rather than deleting another workspace's row. An unknown
      // id inside the scope is an honest false, not a failure.
      Result<McpServerConfig> existing = await ReadAsync(context, id, scope, ct).ConfigureAwait(false);
      if (!existing.IsSuccess)
      {
        // Distinguish unknown id (honest false) from foreign scope (McpServerNotFound)
        // BEFORE the rollback - a command cannot ride a dead transaction.
        bool rowExists = await context.McpServers
            .AsNoTracking()
            .AnyAsync(row => row.Id == id, ct).ConfigureAwait(false);
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return existing.Error.Code == "McpServerNotFound" && !rowExists
            ? Result.Success(false)
            : Result.Failure<bool>(existing.Error);
      }

      _ = await context.McpOauthTokens
          .Where(row => row.ServerId == id)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      _ = await context.McpDecisions
          .Where(row => row.ServerId == id)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      _ = await context.McpServers
          .Where(row => row.Id == id)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(true);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<bool>(Unavailable(ex));
    }
  }

  public async Task<Result<McpOAuthTokens>> SaveTokensAsync(int serverId, McpOAuthTokens tokens, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(tokens);
    ArgumentException.ThrowIfNullOrWhiteSpace(tokens.AccessToken);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      if (!await ServerExistsAsync(context, serverId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<McpOAuthTokens>(NotFound(serverId));
      }

      // Replace is whole-row: one row per server, overwritten together.
      _ = await context.McpOauthTokens
          .Where(row => row.ServerId == serverId)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      // Both tokens are sealed before they touch the row: a token in this database is
      // never readable without the Windows user who stored it.
      _ = context.McpOauthTokens.Add(new McpOauthTokenRow
      {
        ServerId = serverId,
        AccessToken = _protector.Protect(tokens.AccessToken),
        RefreshToken = tokens.RefreshToken is null ? null : _protector.Protect(tokens.RefreshToken),
        ExpiresAt = tokens.ExpiresAt,
      });
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(tokens);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<McpOAuthTokens>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<McpOAuthTokens>(Unavailable(ex));
    }
  }

  public async Task<Result<McpOAuthTokens?>> GetTokensAsync(int serverId, CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      McpOauthTokenRow? row = await context.McpOauthTokens
          .AsNoTracking()
          .Where(candidate => candidate.ServerId == serverId)
          .SingleOrDefaultAsync(ct).ConfigureAwait(false);
      if (row is null)
      {
        return Result.Success<McpOAuthTokens?>(null);
      }

      // A secret that cannot be opened is treated as unconfigured, so the server
      // re-authenticates rather than the read failing.
      string? accessToken = _protector.Unprotect(row.AccessToken);
      if (accessToken is null)
      {
        return Result.Success<McpOAuthTokens?>(null);
      }

      string? refreshToken = row.RefreshToken is null ? null : _protector.Unprotect(row.RefreshToken);
      return Result.Success<McpOAuthTokens?>(new McpOAuthTokens(accessToken, refreshToken, row.ExpiresAt));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<McpOAuthTokens?>(Unavailable(ex));
    }
  }

  public async Task<Result<bool>> AppendDecisionAsync(int serverId, string decision, string? detail, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(decision);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      if (!await ServerExistsAsync(context, serverId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<bool>(NotFound(serverId));
      }

      _ = context.McpDecisions.Add(new McpDecisionRow
      {
        ServerId = serverId,
        Decision = decision,
        Detail = detail,
        CreatedAt = DateTimeOffset.UtcNow,
      });
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(true);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<bool>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<bool>(Unavailable(ex));
    }
  }

  public async Task<Result<IReadOnlyList<McpDecision>>> ListDecisionsAsync(int serverId, int take, CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      List<McpDecision> decisions = await context.McpDecisions
          .AsNoTracking()
          .Where(row => row.ServerId == serverId)
          .OrderBy(row => row.Id)
          .Take(take)
          .Select(row => new McpDecision(row.ServerId, row.Decision, row.Detail, row.CreatedAt))
          .ToListAsync(ct).ConfigureAwait(false);
      return Result.Success<IReadOnlyList<McpDecision>>(decisions);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<McpDecision>>(Unavailable(ex));
    }
  }

  /// <summary>Whether the candidate name is already taken within the candidate's own
  ///     scope - the (name, workspace) pair the schema's partial unique indexes pin.</summary>
  private static async Task<bool> NameTakenAsync(AppDbContext context, McpServerConfig server, CancellationToken ct)
  {
    string name = server.Name;
    string? workspace = server.WorkspaceId;
    int id = server.Id;
    return await context.McpServers
        .AsNoTracking()
        .AnyAsync(row => row.Name == name && row.WorkspaceId == workspace && row.Id != id, ct)
        .ConfigureAwait(false);
  }

  private static async Task<bool> ServerExistsAsync(AppDbContext context, int serverId, CancellationToken ct) =>
      await context.McpServers.AsNoTracking().AnyAsync(row => row.Id == serverId, ct).ConfigureAwait(false);

  private static async Task<Result<McpServerConfig>> ReadAsync(AppDbContext context, int id, string scope,
      CancellationToken ct)
  {
    McpServerRow? row = await context.McpServers
        .AsNoTracking()
        .SingleOrDefaultAsync(candidate => candidate.Id == id
            && (candidate.WorkspaceId == null || candidate.WorkspaceId == scope), ct).ConfigureAwait(false);
    return row is null
        ? Result.Failure<McpServerConfig>(NotFound(id))
        : Result.Success(Map(row));
  }

  private static McpServerConfig Map(McpServerRow row) => new(
      row.Id,
      row.Name,
      ParseTransport(row.Transport),
      row.CommandOrUrl,
      row.ArgsJson,
      row.EnvJson,
      row.HeadersJson,
      row.WorkspaceId,
      ParseApproval(row.ApprovalState),
      row.PinnedVersion,
      row.CreatedAt,
      ParseGate(row.GateMode));

  private static McpServerRow ToRow(McpServerConfig server) => new()
  {
    Id = server.Id,
    Name = server.Name,
    Transport = TransportText(server.Transport),
    CommandOrUrl = server.CommandOrUrl,
    ArgsJson = server.ArgsJson,
    EnvJson = server.EnvJson,
    HeadersJson = server.HeadersJson,
    WorkspaceId = server.WorkspaceId,
    ApprovalState = ApprovalText(server.ApprovalState),
    PinnedVersion = server.PinnedVersion,
    CreatedAt = server.CreatedAt,
    GateMode = GateText(server.GateMode),
  };

  private static bool IsUniqueViolation(DbUpdateException ex) =>
      ex.InnerException is SqliteException { SqliteErrorCode: 19 };

  private static McpGateMode ParseGate(string value)
      => value switch
      {
        "none" => McpGateMode.None,
        "mutating" => McpGateMode.Mutating,
        _ => throw new InvalidOperationException($"corrupt mcp_servers row: unknown gate mode '{value}'."),
      };

  private static string GateText(McpGateMode mode)
      => mode switch
      {
        McpGateMode.None => "none",
        McpGateMode.Mutating => "mutating",
        _ => "none",
      };

  private static McpTransport ParseTransport(string value)
      => value switch
      {
        "stdio" => McpTransport.Stdio,
        "http" => McpTransport.Http,
        _ => throw new InvalidOperationException($"corrupt mcp_servers row: unknown transport '{value}'."),
      };

  private static string TransportText(McpTransport transport) =>
      transport == McpTransport.Stdio ? "stdio" : "http";

  private static string ApprovalText(McpApprovalState state)
      => state switch
      {
        McpApprovalState.Pending => "pending",
        McpApprovalState.Approved => "approved",
        McpApprovalState.Revoked => "revoked",
        _ => "revoked",
      };

  private static McpApprovalState ParseApproval(string value)
      => value switch
      {
        "pending" => McpApprovalState.Pending,
        "approved" => McpApprovalState.Approved,
        "revoked" => McpApprovalState.Revoked,
        _ => throw new InvalidOperationException($"corrupt mcp_servers row: unknown approval state '{value}'."),
      };

  private static void Validate(McpServerConfig server)
  {
    ArgumentNullException.ThrowIfNull(server);
    ArgumentException.ThrowIfNullOrWhiteSpace(server.Name);
    ArgumentException.ThrowIfNullOrWhiteSpace(server.CommandOrUrl);
  }

  private static DomainError NotFound(int id)
      => new("McpServerNotFound", $"No MCP server with id {id} is visible in this workspace's scope.");

  private static DomainError DuplicateName(McpServerConfig server)
      => new("McpDuplicateName",
          $"An MCP server named '{server.Name}' is already configured in the {(server.WorkspaceId is null ? "global" : server.WorkspaceId)} scope.");

  private static DomainError Unavailable(Exception ex)
      => new("StorageUnavailable", $"the MCP server store could not complete the operation: {ex.Message}");
}
