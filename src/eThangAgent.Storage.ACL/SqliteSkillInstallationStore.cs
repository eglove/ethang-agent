using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace eThangAgent.Storage.ACL;

/// <summary>Persistence for installed-artifact provenance over the skill_installations table.
///     Expected failures flow as DomainErrors through Result; storage faults surface as
///     StorageUnavailable, never exceptions.</summary>
public sealed class SqliteSkillInstallationStore(AppDatabase database) : ISkillInstallationStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

  /// <inheritdoc />
  public async Task<Result<IReadOnlyList<SkillInstallation>>> ListAsync(string? workspaceId,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      List<SkillInstallationRow> rows = await context.SkillInstallations
          .AsNoTracking()
          .Where(row => row.WorkspaceId == null || row.WorkspaceId == workspaceId)
          .OrderBy(row => row.Kind)
          .ThenBy(row => row.Name)
          .ToListAsync(ct).ConfigureAwait(false);
      return Result.Success<IReadOnlyList<SkillInstallation>>([.. rows.Select(Map)]);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<SkillInstallation>>(Unavailable(ex));
    }
  }

  /// <inheritdoc />
  public async Task<Result<bool>> RecordAsync(SkillInstallation installation, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(installation);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      SkillInstallationRow? existing = await context.SkillInstallations
          .FirstOrDefaultAsync(row => row.Kind == installation.Kind && row.Name == installation.Name
              && row.WorkspaceId == installation.WorkspaceId, ct).ConfigureAwait(false);
      if (existing is null)
      {
        _ = context.SkillInstallations.Add(ToRow(installation));
      }
      else
      {
        existing.Scope = installation.Scope;
        existing.TargetPath = installation.TargetPath;
        existing.SourceAddress = installation.SourceAddress;
        existing.InstalledBy = installation.InstalledBy;
        existing.InstalledAt = installation.InstalledAt;
      }

      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      return Result.Success(true);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<bool>(Unavailable(ex));
    }
  }

  /// <inheritdoc />
  public async Task<Result<bool>> RemoveAsync(string kind, string name, string? workspaceId,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      List<SkillInstallationRow> rows = await context.SkillInstallations
          .Where(row => row.Kind == kind && row.Name == name && row.WorkspaceId == workspaceId)
          .ToListAsync(ct).ConfigureAwait(false);
      if (rows.Count == 0)
      {
        return Result.Success(false);
      }

      context.SkillInstallations.RemoveRange(rows);
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      return Result.Success(true);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<bool>(Unavailable(ex));
    }
  }

  private static SkillInstallation Map(SkillInstallationRow row) => new(
      row.Kind, row.Name, row.Scope, row.WorkspaceId, row.TargetPath, row.SourceAddress,
      row.InstalledBy, row.InstalledAt);

  private static SkillInstallationRow ToRow(SkillInstallation installation) => new()
  {
    Kind = installation.Kind,
    Name = installation.Name,
    Scope = installation.Scope,
    WorkspaceId = installation.WorkspaceId,
    TargetPath = installation.TargetPath,
    SourceAddress = installation.SourceAddress,
    InstalledBy = installation.InstalledBy,
    InstalledAt = installation.InstalledAt,
  };

  private static DomainError Unavailable(SqliteException ex) =>
      new("StorageUnavailable", "the installation record store could not be read: " + ex.Message);
}
