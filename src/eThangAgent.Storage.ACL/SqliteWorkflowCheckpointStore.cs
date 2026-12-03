using System.Globalization;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL;

/// <summary>The workflow runtime's checkpoint store, backed by <c>workflow_checkpoints</c>.
///     <para>THE SESSION ID IS THE RUN ID. The runtime's session id is whatever the caller of
///     <c>RunStreamingAsync</c> supplied, and the runner supplies the run's own id, so a run's
///     checkpoints are exactly the rows whose <c>run_id</c> matches.</para>
///     <para>THE INDEX IS OLDEST-COMMITTED FIRST, which is a contract of the interface rather
///     than a preference: <see cref="CheckpointManager"/> takes the LAST element of the index as
///     the latest checkpoint, so a store that answers newest-first resumes the wrong one. The
///     order is the <c>ordinal</c> column, assigned inside the same transaction as the write, so
///     two checkpoints committed in sequence always read back in that sequence.</para>
///     <para>THE PAYLOAD IS STORED AS TEXT, never as a SQLite value: the runtime marshals it to
///     a <see cref="JsonElement"/> and parses it back, so the column carries the exact JSON the
///     runtime produced and nothing in this store interprets it.</para></summary>
public sealed class SqliteWorkflowCheckpointStore(AppDatabase database) : ICheckpointStore<JsonElement>
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

  public async ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId,
      CheckpointInfo? withParent = null)
  {
    int runId = RequireRunId(sessionId);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): both statements are literals declared here; the only values
    // are parameters.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = withParent is null
        ? "SELECT checkpoint_id FROM workflow_checkpoints WHERE run_id=@run ORDER BY ordinal;"
        : "SELECT checkpoint_id FROM workflow_checkpoints WHERE run_id=@run AND parent_id=@parent ORDER BY ordinal;";
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities
    _ = command.Parameters.AddWithValue("@run", runId);
    if (withParent is not null)
    {
      _ = command.Parameters.AddWithValue("@parent", withParent.CheckpointId);
    }

    List<CheckpointInfo> index = [];
    using SqliteDataReader reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
    while (await reader.ReadAsync().ConfigureAwait(false))
    {
      index.Add(new CheckpointInfo(sessionId, reader.GetString(0)));
    }

    return index;
  }

  public async ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value,
      CheckpointInfo? parent = null)
  {
    int runId = RequireRunId(sessionId);
    string checkpointId = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
    await using SqliteTransaction transaction = (SqliteTransaction)await connection.BeginTransactionAsync();
#pragma warning restore CA2007

    // THE ORDINAL AND THE ROW ARE ONE ACT: a checkpoint that took an ordinal and then failed to
    // write would leave a gap, and a gap is indistinguishable from a checkpoint that was never
    // committed.
    using SqliteCommand insert = connection.CreateCommand();
    insert.Transaction = transaction;
    insert.CommandText = """
        INSERT INTO workflow_checkpoints (run_id, checkpoint_id, parent_id, ordinal, payload_json, created_at)
        VALUES (@run, @checkpoint, @parent,
            (SELECT COALESCE(MAX(ordinal), -1) + 1 FROM workflow_checkpoints WHERE run_id=@run),
            @payload, @created);
        """;
    _ = insert.Parameters.AddWithValue("@run", runId);
    _ = insert.Parameters.AddWithValue("@checkpoint", checkpointId);
    _ = insert.Parameters.AddWithValue("@parent", (object?)parent?.CheckpointId ?? DBNull.Value);
    _ = insert.Parameters.AddWithValue("@payload", value.GetRawText());
    _ = insert.Parameters.AddWithValue("@created",
        DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture));
    _ = await insert.ExecuteNonQueryAsync().ConfigureAwait(false);
    await transaction.CommitAsync().ConfigureAwait(false);

    return new CheckpointInfo(sessionId, checkpointId);
  }

  public async ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key)
  {
    ArgumentNullException.ThrowIfNull(key);
    int runId = RequireRunId(sessionId);
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT payload_json FROM workflow_checkpoints WHERE run_id=@run AND checkpoint_id=@checkpoint;";
    _ = command.Parameters.AddWithValue("@run", runId);
    _ = command.Parameters.AddWithValue("@checkpoint", key.CheckpointId);
    object? payload = await command.ExecuteScalarAsync().ConfigureAwait(false);
    return payload is not string text
        ? throw new KeyNotFoundException(
            $"checkpoint '{key.CheckpointId}' of run {runId} was not found; the run cannot resume from it.")
        : JsonElement.Parse(text);
  }

  /// <summary>The run id the runtime's session id carries. A session id that is not a run id
  ///     cannot name a row, so it is refused by name rather than silently reading nothing.
  ///     </summary>
  private static int RequireRunId(string sessionId)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
    return int.TryParse(sessionId, NumberStyles.None, CultureInfo.InvariantCulture, out int runId)
        && runId > 0
        ? runId
        : throw new ArgumentException(
            $"the checkpoint session id '{sessionId}' is not a workflow run id; the runner passes the run id as the runtime's session id.",
            nameof(sessionId));
  }
}
