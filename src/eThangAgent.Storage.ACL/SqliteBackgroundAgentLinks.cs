using System.Globalization;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace eThangAgent.Storage.ACL;

/// <summary>The rollup link a background agent leaves behind, over the shared app database.
///     <para>IT IS THE WRITE HALF OF ONE READ: <see cref="SqliteUsageQueries"/> walks these
///     rows to sum a session's spend with the spend of the background agents it started, so a
///     statusline reopened later shows the same total it showed while the work ran.</para>
///     <para>KEYED BY THE BACKGROUND AGENT, so recording one agent twice is the same link
///     rather than a second one.</para></summary>
public sealed class SqliteBackgroundAgentLinks(AppDatabase database) : IBackgroundAgentLinks
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

  /// <inheritdoc />
  public async Task<Result<bool>> RecordAsync(string parentSessionId, string agentSessionId,
      CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(parentSessionId) || string.IsNullOrWhiteSpace(agentSessionId))
    {
      return Result.Failure<bool>(new DomainError("InvalidBackgroundAgentLink",
          "a background-agent link needs both the requesting session and the background agent's session."));
    }

    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      // THE STAMP IS FORMATTED HERE, NOT BY EF: a raw statement's parameter carries no property
      // to convert, so EF would bind a DateTimeOffset in its own shape and put a second
      // timestamp format in a column every ordering compares as text.
      string created = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
      FormattableString upsert =
          $"""
          INSERT INTO background_agents (agent_session_id, parent_session_id, created_at)
          VALUES ({agentSessionId}, {parentSessionId}, {created})
          ON CONFLICT(agent_session_id) DO UPDATE SET parent_session_id = {parentSessionId};
          """;
      _ = await context.Database.ExecuteSqlAsync(upsert, ct).ConfigureAwait(false);
      return Result.Success(true);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<bool>(new DomainError("StorageUnavailable",
          "the background-agent link could not be recorded: " + ex.Message));
    }
  }
}
