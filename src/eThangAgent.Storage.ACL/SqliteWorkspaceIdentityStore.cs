using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;

/// <summary>Workspace identity bindings (issue #317 D5): the one table that maps a stable
///     workspace id to the directory path it currently lives at.
///     <para>This store is deliberately UNSCOPED - it is the table that DEFINES the scopes, so
///     binding it to one workspace at construction (the pattern every other store follows) would
///     make it unable to answer the question it exists for. It is the only Storage ACL store with
///     no workspace constructor argument, and that is a named decision rather than an oversight.
///     </para>
///     <para>Expected failures flow as <see cref="DomainError"/>s through <see cref="Result{T}"/>;
///     storage faults surface as a StorageUnavailable failure, never an exception.</para></summary>
public sealed class SqliteWorkspaceIdentityStore(AppDatabase database) : IWorkspaceIdentityStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

  public async Task<Result<WorkspaceIdentityBinding?>> FindByIdAsync(string id, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(id);
    return await FindAsync(row => row.Id == id.Trim(), ct).ConfigureAwait(false);
  }

  public async Task<Result<WorkspaceIdentityBinding?>> FindByRootAsync(string root, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(root);
    // Roots are compared in their NORMALIZED form on both sides: the resolver stores what the
    // caller opened, and a trailing separator is not a different directory.
    string normalized = WorkspaceIdentity.Normalize(root);
    return await FindAsync(row => row.Root == normalized, ct).ConfigureAwait(false);
  }

  public async Task<Result<WorkspaceIdentityBinding>> BindAsync(string id, string root,
      CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(id);
    ArgumentException.ThrowIfNullOrWhiteSpace(root);
    string trimmed = id.Trim();
    string normalized = WorkspaceIdentity.Normalize(root);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007

      // Both sides are cleared first. A MOVE re-points one id at a new path, and a COPY mints a
      // fresh id for a path the original still claims - either way a stale row on the other side
      // would leave two identities fighting over one directory, which is exactly what D6 forbids.
      _ = await context.WorkspaceIdentities
          .Where(row => row.Id == trimmed || row.Root == normalized)
          .ExecuteDeleteAsync(ct).ConfigureAwait(false);
      _ = context.WorkspaceIdentities.Add(new WorkspaceIdentityRow
      {
        Id = trimmed,
        Root = normalized,
        BoundAt = DateTimeOffset.UtcNow,
      });
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(new WorkspaceIdentityBinding(trimmed, normalized));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkspaceIdentityBinding>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<WorkspaceIdentityBinding>(Unavailable(ex));
    }
  }

  public async Task<Result<IReadOnlyList<WorkspaceIdentityBinding>>> ListAsync(CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      List<WorkspaceIdentityBinding> bindings = await context.WorkspaceIdentities
          .AsNoTracking()
          .OrderByDescending(row => row.BoundAt)
          .ThenBy(row => row.Id)
          .Select(row => new WorkspaceIdentityBinding(row.Id, row.Root))
          .ToListAsync(ct).ConfigureAwait(false);
      return Result.Success<IReadOnlyList<WorkspaceIdentityBinding>>(bindings);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<WorkspaceIdentityBinding>>(Unavailable(ex));
    }
  }

  private async Task<Result<WorkspaceIdentityBinding?>> FindAsync(
      System.Linq.Expressions.Expression<Func<WorkspaceIdentityRow, bool>> predicate, CancellationToken ct)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      WorkspaceIdentityBinding? binding = await context.WorkspaceIdentities
          .AsNoTracking()
          .Where(predicate)
          .Select(row => new WorkspaceIdentityBinding(row.Id, row.Root))
          .SingleOrDefaultAsync(ct).ConfigureAwait(false);
      return Result.Success(binding);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkspaceIdentityBinding?>(Unavailable(ex));
    }
  }

  private static DomainError Unavailable(Exception ex) => new("StorageUnavailable",
      $"the workspace identity table could not be read or written: {ex.Message}");
}
