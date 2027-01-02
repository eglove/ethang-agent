using System.Globalization;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;

/// <summary>The app-level retention sweep (issue #246): rows older than a configured window,
///     from a named set of tables, followed by a reclaim that returns the space to the disk.
///     <para>THE TABLE LIST IS EXACT AND NAMED. <c>agents</c> takes <c>agent_messages</c>,
///     <c>agent_events</c> and <c>background_agents</c> with it; <c>workflow_runs</c> takes
///     <c>workflow_nodes</c>, <c>workflow_steps</c> and <c>workflow_run_log</c> with it.
///     <c>command_runs</c>, <c>state_keys</c>, <c>state_events</c>, <c>transitions</c>,
///     <c>watchdog_events</c>, <c>mcp_decisions</c>, <c>workflow_reviews</c> and
///     <c>tool_output_archive</c> are swept independently by their own timestamp. Tables that
///     hold current state rather than history — <c>workflows</c>, <c>app_preferences</c>,
///     <c>mcp_servers</c>, <c>mcp_oauth_tokens</c>, <c>recent_workspaces</c>,
///     <c>workspace_identities</c>, <c>skill_installations</c>, <c>file_claims</c>,
///     <c>model_catalog_cache</c> and <c>migration_reports</c> — are not touched.</para>
///     <para>THE RECLAIM IS NOT OPTIONAL. A plain DELETE leaves free pages and the file does not
///     move: the same database measured 2,364.1 MiB before a strip and after it, with the
///     VACUUM that followed taking it to 1,466.7 MiB. So the check is <c>freelist_count</c>
///     reaching zero, not merely that rows were deleted.</para></summary>
public sealed class RetentionSweep(AppDatabase database, IAppPreferenceStore preferences,
    TimeProvider clock) : IRetentionService
{
  /// <summary>The preference key the window is configured under, in hours. Absent means the
  ///     default; zero means retention is disabled.</summary>
  public const string WindowHoursKey = "retention.window_hours";

  /// <summary>The default window: thirty days.</summary>
  public static readonly TimeSpan DefaultWindow = TimeSpan.FromDays(30);

  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
  private readonly IAppPreferenceStore _preferences =
      preferences ?? throw new ArgumentNullException(nameof(preferences));
  private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));

  /// <summary>Reads the configured window, or null when retention is disabled.
  ///     <para>A RUN WITH NO WINDOW DELETES NOTHING AND RECLAIMS NOTHING: disabling retention is
  ///     expressed by the welcome tab's own setting, and a run that ignored it would delete data
  ///     the user asked to keep.</para></summary>
  /// <param name="ct">Cancellation for the read.</param>
  public async Task<TimeSpan?> ConfiguredWindowAsync(CancellationToken ct = default)
  {
    string? raw = await _preferences.GetAsync(WindowHoursKey, ct).ConfigureAwait(false);
    if (raw is null)
    {
      return DefaultWindow;
    }

    if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double hours)
        || hours < 0)
    {
      // A stored value nobody can read is not a licence to delete: the default applies, and the
      // setting surface is where a wrong value is corrected.
      return DefaultWindow;
    }

    return hours == 0 ? null : TimeSpan.FromHours(hours);
  }

  /// <summary>Deletes rows older than the window and reclaims the file.
  ///     <para>THE CASCADE ORDER IS STATED RATHER THAN LEFT TO THE ENGINE: a transcript is
  ///     deleted with its agent, so no <c>agent_messages</c> row can outlive the <c>agents</c> row
  ///     it belongs to. <c>agent_messages</c> has no foreign key to enforce that, so the order
  ///     here is the only thing that does.</para></summary>
  /// <param name="window">How old a row must be to go.</param>
  /// <param name="ct">Cancellation for the run.</param>
  public async Task<Result<RetentionRun>> RunAsync(TimeSpan window, CancellationToken ct = default)
  {
    if (window <= TimeSpan.Zero)
    {
      return Result.Failure<RetentionRun>(new DomainError("InvalidRetentionWindow",
          "a retention window must be longer than zero; disable retention rather than setting one."));
    }

    DateTimeOffset cutoff = _clock.GetUtcNow().Subtract(window);
    string stamp = cutoff.ToString("o", CultureInfo.InvariantCulture);
    long bytesBefore = await ScalarAsync("PRAGMA page_count;", ct).ConfigureAwait(false)
        * await ScalarAsync("PRAGMA page_size;", ct).ConfigureAwait(false);
    // ONE TRANSACTION: a sweep that deleted transcripts and then could not delete their agents
    // would leave rows pointing at records nobody can find. All of it lands or none of it does.
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using AppDbContext context = _database.CreateDbContext();
    await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007

    Dictionary<string, int> deleted = await DeleteExpiredAsync(context, cutoff, stamp, ct)
        .ConfigureAwait(false);

    await transaction.CommitAsync(ct).ConfigureAwait(false);

    string? reclaimFailure = await ReclaimAsync(ct).ConfigureAwait(false);
    long bytesAfter = await ScalarAsync("PRAGMA page_count;", ct).ConfigureAwait(false)
        * await ScalarAsync("PRAGMA page_size;", ct).ConfigureAwait(false);
    long freePages = await ScalarAsync("PRAGMA freelist_count;", ct).ConfigureAwait(false);
    return Result.Success(new RetentionRun(window, cutoff, deleted, bytesBefore, bytesAfter,
        freePages, reclaimFailure, _clock.GetUtcNow()));
  }

  /// <summary>Deletes every row older than the cutoff inside the caller's transaction and returns
  ///     the count by table. <c>agent_messages</c>, <c>agent_events</c> and <c>background_agents</c>
  ///     go before the <c>agents</c> rows they belong to, and <c>workflow_run_log</c>,
  ///     <c>workflow_nodes</c> and <c>workflow_steps</c> before the <c>workflow_runs</c> rows they
  ///     belong to, so no child row outlives its parent.</summary>
  private static async Task<Dictionary<string, int>> DeleteExpiredAsync(AppDbContext context,
      DateTimeOffset cutoff, string stamp, CancellationToken ct)
  {
    Dictionary<string, int> deleted = [];

    // THE TRANSCRIPTS GO FIRST, BEFORE THE AGENTS THEY BELONG TO, so no message row is left
    // pointing at an agent that is gone. agent_messages has no foreign key to enforce that, so
    // the order here is the only thing that does.
    List<string> expired = await context.Agents
        .AsNoTracking()
        .Where(row => row.CreatedAt < cutoff)
        .Select(row => row.Id)
        .ToListAsync(ct).ConfigureAwait(false);
    deleted["agent_messages"] = await context.AgentMessages
        .Where(row => expired.Contains(row.AgentId))
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["agent_events"] = await context.AgentEvents
        .Where(row => row.OccurredAt < cutoff || expired.Contains(row.AgentId))
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["background_agents"] = await context.BackgroundAgents
        .Where(row => row.CreatedAt < cutoff
            || expired.Contains(row.AgentSessionId)
            || expired.Contains(row.ParentSessionId))
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["agents"] = await context.Agents
        .Where(row => row.CreatedAt < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["command_runs"] = await context.CommandRuns
        .Where(row => row.RanAt < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["state_keys"] = await context.StateKeys
        .Where(row => row.UpdatedAt < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["state_events"] = await context.StateEvents
        .Where(row => row.OccurredAt < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["transitions"] = await context.Transitions
        .Where(row => row.CreatedAt < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["watchdog_events"] = await context.WatchdogEvents
        .Where(row => (row.LastSeenAt ?? row.CreatedAt) < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["mcp_decisions"] = await context.McpDecisions
        .Where(row => row.CreatedAt < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);

    List<int> expiredRuns = await context.WorkflowRuns
        .AsNoTracking()
        .Where(row => row.StartedAt < cutoff)
        .Select(row => row.Id)
        .ToListAsync(ct).ConfigureAwait(false);
    deleted["workflow_run_log"] = await context.WorkflowRunLogs
        .Where(row => row.At < cutoff || expiredRuns.Contains(row.RunId))
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["workflow_nodes"] = await context.WorkflowNodes
        .Where(row => row.StartedAt < cutoff || expiredRuns.Contains(row.RunId))
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["workflow_steps"] = await context.WorkflowSteps
        .Where(row => row.StartedAt < cutoff || expiredRuns.Contains(row.RunId))
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["workflow_runs"] = await context.WorkflowRuns
        .Where(row => row.StartedAt < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);
    deleted["workflow_reviews"] = await context.WorkflowReviews
        .Where(row => row.CreatedAt < cutoff)
        .ExecuteDeleteAsync(ct).ConfigureAwait(false);

    // tool_output_archive IS NOT IN THE EF MODEL - it was created by a build the migration table
    // no longer contains and nothing reads it - so its rows are deleted with SQL, and a database
    // that never had the table is skipped rather than failed.
    deleted["tool_output_archive"] = await TableExistsAsync(context, "tool_output_archive", ct)
        .ConfigureAwait(false)
        ? await context.Database.ExecuteSqlAsync(
            $"DELETE FROM tool_output_archive WHERE created_at < {stamp};", ct).ConfigureAwait(false)
        : 0;

    return deleted;
  }
  /// <summary>The port the app-level loop drives: the configured window, or null when retention
  ///     is disabled, and then the sweep itself.
  ///     <para>A DISABLED WINDOW IS NOT A FAILURE: it is the user's own instruction, and the
  ///     caller reports it as 'nothing to do' rather than as an error worth surfacing.</para>
  ///     </summary>
  /// <param name="ct">Cancellation for the run.</param>
  public async Task<Result<RetentionRun?>> RunOnceAsync(CancellationToken ct = default)
  {
    TimeSpan? window = await ConfiguredWindowAsync(ct).ConfigureAwait(false);
    if (window is null)
    {
      return Result.Success<RetentionRun?>(null);
    }

    Result<RetentionRun> run = await RunAsync(window.Value, ct).ConfigureAwait(false);
    return run.IsSuccess
        ? Result.Success<RetentionRun?>(run.Value)
        : Result.Failure<RetentionRun?>(run.Error);
  }

  /// <summary>Whether a table exists, read through the context's transaction so the answer
  ///     belongs to the same snapshot as the deletes beside it.</summary>
  private static async Task<bool> TableExistsAsync(AppDbContext context, string table,
      CancellationToken ct)
  {
    List<int> found = await context.Database
        .SqlQueryRaw<int>(
            "SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = {0};",
            table)
        .ToListAsync(ct).ConfigureAwait(false);
    return found.Count > 0 && found[0] > 0;
  }

  /// <summary>Compacts the file so the deleted rows' space returns to the disk. Returns the
  ///     failure's message, or null on success.
  ///     <para>IT RUNS OUTSIDE THE DELETE'S TRANSACTION, because VACUUM cannot run inside one.
  ///     </para></summary>
  private async Task<string?> ReclaimAsync(CancellationToken ct)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
      using SqliteCommand command = connection.CreateCommand();
      command.CommandText = "PRAGMA busy_timeout = 5000;";
      _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      using SqliteCommand vacuum = connection.CreateCommand();
      vacuum.CommandText = "VACUUM;";
      _ = await vacuum.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
      return null;
    }
    catch (SqliteException ex)
    {
      return ex.Message;
    }
  }

  private async Task<long> ScalarAsync(string sql, CancellationToken ct)
  {
    // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): every caller passes a literal declared in this class.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false),
        CultureInfo.InvariantCulture);
  }
}
