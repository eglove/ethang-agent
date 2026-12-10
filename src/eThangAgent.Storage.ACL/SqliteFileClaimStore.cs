using System.Globalization;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.FileClaims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;

/// <summary>The shared claim table in the app database (issue #363). Every conversation
///     host in a workspace is its own process, so a claim table held in one process's memory
///     protects nothing: two sessions editing the same file never see each other. The app
///     database is the one store every host already shares, so the table lives there.
///     Expiry is computed on read and there is no sweeper, so a dead holder self-clears.</summary>
public sealed class SqliteFileClaimStore : IFileClaimStore
{
  private readonly DbContextOptions<AppDbContext> _options;

  public SqliteFileClaimStore(AppDatabase database)
  {
    ArgumentNullException.ThrowIfNull(database);
    // Not pooled: a claim check is an edit-time operation, not a hot path, and a pooled
    // connection would keep a handle on the app database after the check is over.
    string connectionString = new SqliteConnectionStringBuilder
    {
      DataSource = database.DatabasePath,
      Pooling = false,
    }.ToString();
    _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options;
  }

  public FileClaimResult Acquire(string workspaceId, string path, string sessionId, DateTimeOffset now)
  {
    string scope = WorkspaceIdentity.Require(workspaceId);
    ArgumentException.ThrowIfNullOrEmpty(path);
    ArgumentException.ThrowIfNullOrEmpty(sessionId);
    using AppDbContext context = new(_options);
    using IDbContextTransaction transaction = context.Database.BeginTransaction();
    FileClaim? live = Read(context, scope, path, now);
    if (live is not null && !string.Equals(live.SessionId, sessionId, StringComparison.Ordinal))
    {
      transaction.Commit();
      return new FileClaimResult(false, live.SessionId, live.Expiry);
    }

    DateTimeOffset expiry = now + FileClaimPolicy.ClaimTtl;
    Write(context, scope, path, sessionId, expiry);
    transaction.Commit();
    return new FileClaimResult(true, sessionId, expiry);
  }

  public FileClaimResult Renew(string workspaceId, string path, string sessionId, DateTimeOffset now)
  {
    string scope = WorkspaceIdentity.Require(workspaceId);
    ArgumentException.ThrowIfNullOrEmpty(path);
    ArgumentException.ThrowIfNullOrEmpty(sessionId);
    using AppDbContext context = new(_options);
    using IDbContextTransaction transaction = context.Database.BeginTransaction();
    FileClaim? live = Read(context, scope, path, now);
    if (live is null)
    {
      transaction.Commit();
      return new FileClaimResult(false, null, null);
    }

    if (!string.Equals(live.SessionId, sessionId, StringComparison.Ordinal))
    {
      transaction.Commit();
      return new FileClaimResult(false, live.SessionId, live.Expiry);
    }

    DateTimeOffset expiry = now + FileClaimPolicy.ClaimTtl;
    Write(context, scope, path, sessionId, expiry);
    transaction.Commit();
    return new FileClaimResult(true, sessionId, expiry);
  }

  public bool Release(string workspaceId, string path, string sessionId, DateTimeOffset now)
  {
    string scope = WorkspaceIdentity.Require(workspaceId);
    ArgumentException.ThrowIfNullOrEmpty(path);
    ArgumentException.ThrowIfNullOrEmpty(sessionId);
    using AppDbContext context = new(_options);
    using IDbContextTransaction transaction = context.Database.BeginTransaction();
    FileClaim? live = Read(context, scope, path, now);
    if (live is null || !string.Equals(live.SessionId, sessionId, StringComparison.Ordinal))
    {
      transaction.Commit();
      return false;
    }

    _ = context.FileClaims
        .Where(row => row.WorkspaceId == scope && row.Path == path)
        .ExecuteDelete();
    transaction.Commit();
    return true;
  }

  public FileClaim? Peek(string workspaceId, string path, DateTimeOffset now)
  {
    string scope = WorkspaceIdentity.Require(workspaceId);
    ArgumentException.ThrowIfNullOrEmpty(path);
    using AppDbContext context = new(_options);
    using IDbContextTransaction transaction = context.Database.BeginTransaction();
    FileClaim? live = Read(context, scope, path, now);
    transaction.Commit();
    return live;
  }

  /// <summary>The live claim, or null. An expired row is deleted on read, which is the
  ///     whole of the expiry policy: no sweeper, no timer, no deadlock.</summary>
  private static FileClaim? Read(AppDbContext context, string workspaceId, string path, DateTimeOffset now)
  {
    FileClaimRow? row = context.FileClaims
        .AsNoTracking()
        .SingleOrDefault(candidate => candidate.WorkspaceId == workspaceId && candidate.Path == path);
    if (row is null)
    {
      return null;
    }

    if (row.Expiry <= now)
    {
      _ = context.FileClaims
          .Where(candidate => candidate.WorkspaceId == workspaceId && candidate.Path == path)
          .ExecuteDelete();
      return null;
    }

    return new FileClaim(row.SessionId, row.Expiry);
  }

  private static void Write(AppDbContext context, string workspaceId, string path,
      string sessionId, DateTimeOffset expiry)
  {
    // EF HAS NO UPSERT, and SQLite's ON CONFLICT is the statement that expresses one: a read
    // followed by a write would lose the single-statement guarantee the claim depends on. The
    // stamp is formatted here because a parameter of a raw statement carries no property for
    // the timestamp converter to reach.
    string stamp = expiry.ToString("o", CultureInfo.InvariantCulture);
    FormattableString upsert =
        $"""
        INSERT INTO file_claims (workspace_id, path, session_id, expiry)
        VALUES ({workspaceId}, {path}, {sessionId}, {stamp})
        ON CONFLICT (workspace_id, path) DO UPDATE SET
            session_id = {sessionId},
            expiry     = {stamp};
        """;
    _ = context.Database.ExecuteSql(upsert);
  }
}
