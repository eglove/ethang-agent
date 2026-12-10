using System.Globalization;
using eThangAgent.Storage.ACL.Ef;
using Microsoft.EntityFrameworkCore;

namespace eThangAgent.Storage.ACL;

/// <summary>App-scoped preference storage over the shared app database. Rows are app-scoped (no
///     workspace key) and keyed by preference name.</summary>
public sealed class SqliteAppPreferenceStore(AppDatabase database) : IAppPreferenceStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

  public async Task<string?> GetAsync(string key, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(key);

    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    return await context.AppPreferences
        .AsNoTracking()
        .Where(row => row.Key == key)
        .Select(row => row.Value)
        .SingleOrDefaultAsync(ct).ConfigureAwait(false);
  }

  public async Task<bool> SetAsync(string key, string value, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(key);
    ArgumentException.ThrowIfNullOrWhiteSpace(value);

    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    // EF HAS NO UPSERT, and SQLite's ON CONFLICT is the statement that expresses one: a read
    // followed by a write would lose the single-statement guarantee that makes two writers
    // safe. It runs through EF's connection, and the stamp is formatted here because a
    // parameter of a raw statement carries no property for the timestamp converter to reach.
    string updated = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
    FormattableString upsert =
        $"""
        INSERT INTO app_preferences (key, value, updated_at)
        VALUES ({key}, {value}, {updated})
        ON CONFLICT(key) DO UPDATE SET value = {value}, updated_at = {updated};
        """;
    return await context.Database.ExecuteSqlAsync(upsert, ct).ConfigureAwait(false) > 0;
  }

  public async Task<bool> DeleteAsync(string key, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(key);

    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
    return await context.AppPreferences
        .Where(row => row.Key == key)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false) > 0;
  }
}
