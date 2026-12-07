using System.Globalization;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL;

/// <summary>SQLite-backed <see cref="IEndpointRefusalStore"/> over the shared app database:
///     one row per (workspace, model, provider) that recently refused a call with a 4xx.
///     <para>THE PRIMARY KEY IS THE REPLACEMENT RULE: a provider that refuses again updates its
///     own row, so the newer window wins and the table cannot grow by repetition.</para>
///     <para>EXPIRY IS COMPARED AS A STRING, WHICH IS WHY THE COLUMN IS WRITTEN IN ROUND-TRIP
///     UTC. ISO-8601 with a fixed-width offset sorts lexicographically in the same order it
///     sorts chronologically, so the read is a plain range scan the index can serve.</para>
///     </summary>
public sealed class SqliteEndpointRefusalStore(AppDatabase database) : IEndpointRefusalStore
{
  private readonly AppDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

  /// <inheritdoc/>
  public async Task<Result<bool>> RecordAsync(string workspaceId, EndpointRefusal refusal,
      CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);
    ArgumentNullException.ThrowIfNull(refusal);

    try
    {
#pragma warning disable CA2007
      await using SqliteConnection connection = _db.Open();
#pragma warning restore CA2007
      using SqliteCommand command = connection.CreateCommand();
      command.CommandText =
          """
          INSERT INTO endpoint_refusals
              (workspace_id, model_id, provider_name, code, observed_at, expires_at)
          VALUES ($workspace, $model, $provider, $code, $observed, $expires)
          ON CONFLICT(workspace_id, model_id, provider_name) DO UPDATE SET
              code = $code, observed_at = $observed, expires_at = $expires;
          """;
      _ = command.Parameters.AddWithValue("$workspace", workspaceId);
      _ = command.Parameters.AddWithValue("$model", refusal.ModelId);
      _ = command.Parameters.AddWithValue("$provider", refusal.ProviderName);
      _ = command.Parameters.AddWithValue("$code", refusal.Code);
      _ = command.Parameters.AddWithValue("$observed", Stamp(refusal.ObservedAt));
      _ = command.Parameters.AddWithValue("$expires", Stamp(refusal.ExpiresAt));
      _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      return Result.Success(true);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<bool>(new DomainError("EndpointRefusalWriteFailed",
          $"The endpoint refusal could not be recorded: {ex.Message}"));
    }
  }

  /// <inheritdoc/>
  public async Task<Result<EndpointRefusals>> ReadAsync(string workspaceId, DateTimeOffset now,
      CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);

    try
    {
#pragma warning disable CA2007
      await using SqliteConnection connection = _db.Open();
#pragma warning restore CA2007
      using SqliteCommand command = connection.CreateCommand();
      // AN EXPIRY EXACTLY NOW IS STILL IN FORCE, so the bound is >= and not >: the window ends
      // at the instant it names, never before it.
      command.CommandText =
          """
          SELECT model_id, provider_name, code, observed_at, expires_at
          FROM endpoint_refusals
          WHERE workspace_id = $workspace AND expires_at >= $now;
          """;
      _ = command.Parameters.AddWithValue("$workspace", workspaceId);
      _ = command.Parameters.AddWithValue("$now", Stamp(now));

      List<EndpointRefusal> refusals = [];
      using SqliteDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
      while (await reader.ReadAsync(ct).ConfigureAwait(false))
      {
        refusals.Add(new EndpointRefusal(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            Parse(reader.GetString(3)), Parse(reader.GetString(4))));
      }

      return Result.Success(new EndpointRefusals(refusals));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<EndpointRefusals>(new DomainError("EndpointRefusalReadFailed",
          $"The endpoint refusals could not be read: {ex.Message}"));
    }
  }

  /// <summary>Deletes every refusal that has expired at <paramref name="now"/>, returning how
  ///     many rows went. A refusal nothing will consult again is not evidence, it is a row.
  ///     </summary>
  /// <param name="now">The instant a refusal must still be in force at to be kept.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken ct = default)
  {
#pragma warning disable CA2007
    await using SqliteConnection connection = _db.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "DELETE FROM endpoint_refusals WHERE expires_at < $now;";
    _ = command.Parameters.AddWithValue("$now", Stamp(now));
    return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
  }

  /// <summary>One instant as a fixed-width round-trip UTC string, so column order and
  ///     chronological order agree.</summary>
  private static string Stamp(DateTimeOffset at)
      => at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

  /// <summary>One stored instant back to a <see cref="DateTimeOffset"/>.</summary>
  private static DateTimeOffset Parse(string stored)
      => DateTimeOffset.Parse(stored, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
