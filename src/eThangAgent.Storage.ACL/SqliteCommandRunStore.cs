using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace eThangAgent.Storage.ACL;

/// <summary>Persistence for completed !-command runs: one row per run, bound to the workspace
///     given at construction. Ids come from the global autoincrement counter; every read filters
///     on the bound workspace, so another workspace's ids are invisible — a Get or Latest on one
///     fails CommandRunNotFound rather than leaking. Expected failures flow as DomainErrors
///     through Result; storage faults surface as StorageUnavailable, never an exception.</summary>
public sealed class SqliteCommandRunStore(AppDatabase database, string workspaceId) : ICommandRunStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
  private readonly string _workspaceId = WorkspaceIdentity.Require(workspaceId);

  public async Task<Result<CommandRun>> AddAsync(CommandRun run, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(run);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      CommandRunRow row = new()
      {
        WorkspaceId = _workspaceId,
        Command = run.Command,
        ExitCode = run.ExitCode,
        TimedOut = run.TimedOut ? 1 : 0,
        Output = run.Output,
        RanAt = run.RanAt,
      };
      _ = context.CommandRuns.Add(row);
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      return Result.Success(run with { Id = row.Id });
    }
    catch (SqliteException ex)
    {
      return Result.Failure<CommandRun>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<CommandRun>(Unavailable(ex));
    }
  }

  public async Task<Result<CommandRun>> GetAsync(int id, CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      CommandRun? run = await context.CommandRuns
          .AsNoTracking()
          .Where(row => row.WorkspaceId == _workspaceId && row.Id == id)
          .Select(row => Map(row))
          .SingleOrDefaultAsync(ct).ConfigureAwait(false);
      return run is null
          ? Result.Failure<CommandRun>(new DomainError("CommandRunNotFound",
              $"No command run with id {id} is recorded in this workspace."))
          : Result.Success(run);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<CommandRun>(Unavailable(ex));
    }
  }

  public async Task<Result<CommandRun>> GetLatestAsync(CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      CommandRun? run = await context.CommandRuns
          .AsNoTracking()
          .Where(row => row.WorkspaceId == _workspaceId)
          .OrderByDescending(row => row.Id)
          .Select(row => Map(row))
          .FirstOrDefaultAsync(ct).ConfigureAwait(false);
      return run is null
          ? Result.Failure<CommandRun>(new DomainError("CommandRunNotFound",
              "No command runs are recorded in this workspace yet."))
          : Result.Success(run);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<CommandRun>(Unavailable(ex));
    }
  }

  private static CommandRun Map(CommandRunRow row) => new(
      row.Id,
      row.Command,
      row.ExitCode,
      row.TimedOut != 0,
      row.Output,
      row.RanAt);

  private static DomainError Unavailable(Exception ex) => new("StorageUnavailable", ex.Message);
}
