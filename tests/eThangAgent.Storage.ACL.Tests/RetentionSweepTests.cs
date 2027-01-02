using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The app-level retention sweep (issue #246): rows older than a configured window, from
///     a named set of tables, followed by a reclaim that returns the space to the disk.
///     <para>WHAT IS ASSERTED IS THE OUTCOME the issue sized its criteria against: the rows are
///     gone, the tables NOT in scope are untouched, and <c>freelist_count</c> is zero afterwards -
///     a plain DELETE leaves the pages in the file, measured on the real database as a strip that
///     moved it by exactly zero bytes until the VACUUM ran.</para></summary>
public sealed class RetentionSweepTests : IDisposable
{
  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly FixedClock _clock = new(new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero));
  private readonly AppDatabase _database;
  private readonly RetentionSweep _sweep;

  public RetentionSweepTests()
  {
    _database = new AppDatabase(_dbPath);
    _sweep = new RetentionSweep(_database, new MemoryPreferences(), _clock);
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch { }
#pragma warning restore CA1031, S108
  }

  /// <summary>Rows older than the window go and newer rows stay, in the same pass.</summary>
  [Fact]
  public async Task RowsOlderThanTheWindow_Go_AndNewerOnesStay()
  {
    await SeedAgentAsync("old", _clock.GetUtcNow().AddDays(-40)).ConfigureAwait(true);
    await SeedAgentAsync("new", _clock.GetUtcNow().AddDays(-1)).ConfigureAwait(true);

    Result<RetentionRun> run = await _sweep.RunAsync(TimeSpan.FromDays(30),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Equal(1, run.Value.Deleted["agents"]);
    Assert.Equal(1, run.Value.Deleted["agent_messages"]);
    Assert.Equal(["new"], await AgentIdsAsync().ConfigureAwait(true));
  }

  /// <summary>No transcript row outlives the agent row it belongs to, and no agent row is pruned
  ///     while its messages remain: the order inside the one transaction is the only thing that
  ///     enforces it, because agent_messages carries no foreign key.</summary>
  [Fact]
  public async Task TheCascade_LeavesNoOrphanedMessageRows()
  {
    await SeedAgentAsync("old", _clock.GetUtcNow().AddDays(-40)).ConfigureAwait(true);

    _ = await _sweep.RunAsync(TimeSpan.FromDays(30), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(0L, await ScalarAsync(
        "SELECT COUNT(*) FROM agent_messages WHERE agent_id NOT IN (SELECT id FROM agents);")
        .ConfigureAwait(true));
  }

  /// <summary>The reclaim moves the file and leaves no free pages - the criterion the issue
  ///     insists on, because a DELETE alone does not change the file's size at all.</summary>
  [Fact]
  public async Task TheReclaim_ShrinksTheFile_AndLeavesNoFreePages()
  {
    for (int i = 0; i < 40; i++)
    {
      await SeedAgentAsync("old-" + i, _clock.GetUtcNow().AddDays(-40), bodySize: 8 * 1024)
          .ConfigureAwait(true);
    }

    Result<RetentionRun> run = await _sweep.RunAsync(TimeSpan.FromDays(30),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Null(run.Value.ReclaimFailure);
    Assert.Equal(0L, run.Value.FreePagesAfter);
    Assert.True(run.Value.BytesReclaimed > 0,
        $"the file must shrink: {run.Value.FileBytesBefore} bytes before, {run.Value.FileBytesAfter} after");
  }

  /// <summary>A row older than the window goes from a table this build's migration table no
  ///     longer creates, and one inside it stays. The sweep names the tables it touches, so a
  ///     table a database from an older build lost is skipped rather than failing the run.
  ///     </summary>
  [Fact]
  public async Task ASweptTable_DeletesByItsOwnTimestamp_AndASkippedOneDoesNotFailTheRun()
  {
    await ExecuteAsync("INSERT INTO state_keys (workspace_id, ns, name, value, version, updated_at) "
        + "VALUES ('w', 'ns', 'old', 'v', 1, $at);", _clock.GetUtcNow().AddDays(-40)).ConfigureAwait(true);
    await ExecuteAsync("INSERT INTO state_keys (workspace_id, ns, name, value, version, updated_at) "
        + "VALUES ('w', 'ns', 'new', 'v', 1, $at);", _clock.GetUtcNow().AddDays(-1)).ConfigureAwait(true);

    Result<RetentionRun> run = await _sweep.RunAsync(TimeSpan.FromDays(30),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Equal(1, run.Value.Deleted["state_keys"]);
    Assert.Equal(0, run.Value.Deleted["tool_output_archive"]);
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM state_keys;").ConfigureAwait(true));
  }

  /// <summary>A stored window of '0' means the user disabled retention, and a run deletes
  ///     nothing rather than treating it as 'everything is old'.</summary>
  [Fact]
  public async Task ADisabledWindow_DeletesNothing()
  {
    MemoryPreferences preferences = new();
    _ = await preferences.SetAsync(RetentionSweep.WindowHoursKey, "0",
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    RetentionSweep sweep = new(_database, preferences, _clock);
    await SeedAgentAsync("old", _clock.GetUtcNow().AddDays(-400)).ConfigureAwait(true);

    Result<RetentionRun?> run = await sweep.RunOnceAsync(TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Null(run.Value);
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM agents;").ConfigureAwait(true));
  }

  /// <summary>An unset window is the thirty-day default, which the port reports as a window
  ///     rather than as 'disabled'.</summary>
  [Fact]
  public async Task AnUnsetWindow_IsTheThirtyDayDefault()
  {
    TimeSpan? window = await _sweep.ConfiguredWindowAsync(TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.Equal(RetentionSweep.DefaultWindow, window);
  }

  /// <summary>The append-only event and audit logs follow the window: old rows go, newer ones
  ///     stay, and each table's count is reported under its own name.</summary>
  [Fact]
  public async Task CumulativeEventAndAuditTables_SweepOldRows_AndKeepNewOnes()
  {
    DateTimeOffset old = _clock.GetUtcNow().AddDays(-40);
    DateTimeOffset recent = _clock.GetUtcNow().AddDays(-1);
    await SeedAgentAsync("new", recent).ConfigureAwait(true);
    string agentId = await AgentIdAsync("new").ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO agent_events (agent_id, occurred_at, type, payload_json) VALUES ($a, $at, 'usage', '{}');",
        ("$a", agentId), ("$at", old.ToString("o", System.Globalization.CultureInfo.InvariantCulture)))
        .ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO agent_events (agent_id, occurred_at, type, payload_json) VALUES ($a, $at, 'usage', '{}');",
        ("$a", agentId), ("$at", recent.ToString("o", System.Globalization.CultureInfo.InvariantCulture)))
        .ConfigureAwait(true);
    await SeedStateEventAsync("old", old).ConfigureAwait(true);
    await SeedStateEventAsync("new", recent).ConfigureAwait(true);
    await SeedTransitionAsync("old", old).ConfigureAwait(true);
    await SeedTransitionAsync("new", recent).ConfigureAwait(true);
    await SeedMcpDecisionAsync(old).ConfigureAwait(true);
    await SeedMcpDecisionAsync(recent).ConfigureAwait(true);

    Result<RetentionRun> run = await _sweep.RunAsync(TimeSpan.FromDays(30),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Equal(1, run.Value.Deleted["agent_events"]);
    Assert.Equal(1, run.Value.Deleted["state_events"]);
    Assert.Equal(1, run.Value.Deleted["transitions"]);
    Assert.Equal(1, run.Value.Deleted["mcp_decisions"]);
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM agent_events;").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM state_events;").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM transitions;").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM mcp_decisions;").ConfigureAwait(true));
  }

  /// <summary>Workflow run history follows the window, and a run's nodes, steps and log lines
  ///     go with it even when their own timestamps are inside the window.</summary>
  [Fact]
  public async Task WorkflowRunHistory_SweepsWithItsChildren_AndKeepsFreshRuns()
  {
    DateTimeOffset old = _clock.GetUtcNow().AddDays(-40);
    DateTimeOffset recent = _clock.GetUtcNow().AddDays(-1);
    await SeedWorkflowAsync(1, recent).ConfigureAwait(true);
    await SeedWorkflowRunAsync(1, old).ConfigureAwait(true);
    await SeedWorkflowRunAsync(2, recent).ConfigureAwait(true);
    await SeedWorkflowChildRowsAsync(1, recent, recent).ConfigureAwait(true);
    await SeedWorkflowChildRowsAsync(1, null, recent).ConfigureAwait(true);
    await SeedWorkflowChildRowsAsync(2, recent, recent).ConfigureAwait(true);
    await SeedWorkflowReviewAsync(1, old).ConfigureAwait(true);
    await SeedWorkflowReviewAsync(1, recent).ConfigureAwait(true);

    Result<RetentionRun> run = await _sweep.RunAsync(TimeSpan.FromDays(30),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Equal(1, run.Value.Deleted["workflow_runs"]);
    Assert.Equal(2, run.Value.Deleted["workflow_nodes"]);
    Assert.Equal(2, run.Value.Deleted["workflow_steps"]);
    Assert.Equal(2, run.Value.Deleted["workflow_run_log"]);
    Assert.Equal(1, run.Value.Deleted["workflow_reviews"]);
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM workflow_runs;").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM workflow_nodes;").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM workflow_steps;").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM workflow_run_log;").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM workflow_reviews;").ConfigureAwait(true));
    Assert.Equal(0L, await ScalarAsync(
        "SELECT COUNT(*) FROM workflow_nodes WHERE run_id NOT IN (SELECT id FROM workflow_runs);")
        .ConfigureAwait(true));
    Assert.Equal(0L, await ScalarAsync(
        "SELECT COUNT(*) FROM workflow_steps WHERE run_id NOT IN (SELECT id FROM workflow_runs);")
        .ConfigureAwait(true));
    Assert.Equal(0L, await ScalarAsync(
        "SELECT COUNT(*) FROM workflow_run_log WHERE run_id NOT IN (SELECT id FROM workflow_runs);")
        .ConfigureAwait(true));
  }

  /// <summary>No event or background-agent link outlives the agent it belongs to, even when its
  ///     own timestamp is inside the window.</summary>
  [Fact]
  public async Task TheCascade_LeavesNoOrphanedEventOrLinkRows()
  {
    DateTimeOffset old = _clock.GetUtcNow().AddDays(-40);
    DateTimeOffset recent = _clock.GetUtcNow().AddDays(-1);
    await SeedAgentAsync("old", old).ConfigureAwait(true);
    await SeedAgentAsync("new", recent).ConfigureAwait(true);
    string oldId = await AgentIdAsync("old").ConfigureAwait(true);
    string newId = await AgentIdAsync("new").ConfigureAwait(true);
    await SeedAgentEventAsync(oldId, recent).ConfigureAwait(true);
    await SeedAgentEventAsync(newId, recent).ConfigureAwait(true);
    await SeedBackgroundLinkAsync(oldId, newId, recent).ConfigureAwait(true);
    await SeedBackgroundLinkAsync(newId, oldId, recent).ConfigureAwait(true);

    Result<RetentionRun> run = await _sweep.RunAsync(TimeSpan.FromDays(30),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Equal(1, run.Value.Deleted["agent_events"]);
    Assert.Equal(2, run.Value.Deleted["background_agents"]);
    Assert.Equal(0L, await ScalarAsync(
        "SELECT COUNT(*) FROM agent_events WHERE agent_id NOT IN (SELECT id FROM agents);")
        .ConfigureAwait(true));
    Assert.Equal(0L, await ScalarAsync(
        "SELECT COUNT(*) FROM background_agents WHERE agent_session_id NOT IN (SELECT id FROM agents) "
        + "OR parent_session_id NOT IN (SELECT id FROM agents);").ConfigureAwait(true));
  }

  /// <summary>Tables that hold current state rather than history are untouched by the sweep,
  ///     however old their rows are.</summary>
  [Fact]
  public async Task BoundedTables_AreUntouchedByTheSweep()
  {
    DateTimeOffset old = _clock.GetUtcNow().AddDays(-400);
    string stamp = old.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
    await ExecuteRawAsync("INSERT INTO app_preferences (key, value, updated_at) VALUES ('k', 'v', $at);",
        ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync("INSERT INTO recent_workspaces (root, opened_at) VALUES ('C:\\ws', $at);",
        ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync("INSERT INTO workspace_identities (id, root, bound_at) VALUES ('i', 'C:\\ws', $at);",
        ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO mcp_servers (name, transport, command_or_url, args_json, env_json, headers_json, "
        + "workspace_id, approval_state, pinned_version, created_at) "
        + "VALUES ('m', 'stdio', 'cmd', '[]', '{}', '{}', NULL, 'approved', NULL, $at);",
        ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO skill_installations (kind, name, scope, workspace_id, target_path, source_address, "
        + "installed_by, installed_at) VALUES ('k', 'n', 's', NULL, NULL, 'src', 'user', $at);",
        ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO file_claims (workspace_id, path, session_id, expiry) VALUES ('w', 'p', 's', $at);",
        ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO model_catalog_cache (provider, payload_json, fetched_at) VALUES ('p', '{}', $at);",
        ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO migration_reports (migration_version, payload_json, recorded_at) VALUES (999, '{}', $at);",
        ("$at", stamp)).ConfigureAwait(true);
    await SeedWorkflowAsync(1, old).ConfigureAwait(true);

    Result<RetentionRun> run = await _sweep.RunAsync(TimeSpan.FromDays(30),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM app_preferences WHERE key = 'k';").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM recent_workspaces WHERE root = 'C:\\ws';").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM workspace_identities WHERE id = 'i';").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM mcp_servers WHERE name = 'm';").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM skill_installations WHERE name = 'n';").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM file_claims WHERE path = 'p';").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM model_catalog_cache WHERE provider = 'p';").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM migration_reports WHERE migration_version = 999;").ConfigureAwait(true));
    Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM workflows WHERE id = 1;").ConfigureAwait(true));
    Assert.False(run.Value.Deleted.ContainsKey("workflows"));
  }

  private async Task<string> AgentIdAsync(string label)
  {
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT id FROM agents WHERE label = $label;";
    _ = command.Parameters.AddWithValue("$label", label);
    return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)
        .ConfigureAwait(true))!;
  }

  private Task SeedAgentEventAsync(string agentId, DateTimeOffset at)
    => ExecuteRawAsync(
        "INSERT INTO agent_events (agent_id, occurred_at, type, payload_json) VALUES ($a, $at, 'usage', '{}');",
        ("$a", agentId), ("$at", at.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

  private Task SeedBackgroundLinkAsync(string childId, string parentId, DateTimeOffset at)
    => ExecuteRawAsync(
        "INSERT INTO background_agents (agent_session_id, parent_session_id, created_at) VALUES ($c, $p, $at);",
        ("$c", childId), ("$p", parentId),
        ("$at", at.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

  private Task SeedStateEventAsync(string kind, DateTimeOffset at)
    => ExecuteRawAsync(
        "INSERT INTO state_events (workspace_id, kind, payload_json, occurred_at) VALUES ('w', $k, '{}', $at);",
        ("$k", kind), ("$at", at.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

  private Task SeedTransitionAsync(string status, DateTimeOffset at)
    => ExecuteRawAsync(
        "INSERT INTO transitions (id, workspace_id, from_state, to_state, summary, evidence_json, status, created_at) "
        + "VALUES ($id, 'w', 'a', 'b', 's', '{}', $s, $at);",
        ("$id", Guid.NewGuid().ToString()), ("$s", status),
        ("$at", at.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

  private Task SeedMcpDecisionAsync(DateTimeOffset at)
    => ExecuteRawAsync(
        "INSERT INTO mcp_decisions (server_id, decision, detail, created_at) VALUES (1, 'allow', NULL, $at);",
        ("$at", at.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

  private Task SeedWorkflowAsync(int id, DateTimeOffset at)
    => ExecuteRawAsync(
        "INSERT INTO workflows (id, workspace_id, name, description, yaml, version, evidence_json, "
        + "max_concurrency, created_at, updated_at, script_path) "
        + "VALUES ($id, 'w', 'wf', NULL, 'name: wf', 1, NULL, 1, $at, $at, NULL);",
        ("$id", id), ("$at", at.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

  private Task SeedWorkflowRunAsync(int id, DateTimeOffset startedAt)
    => ExecuteRawAsync(
        "INSERT INTO workflow_runs (id, workspace_id, workflow_id, definition_version, status, started_at, "
        + "ended_at, session_id, script_fingerprint, exit_value) "
        + "VALUES ($id, 'w', 1, 1, 'completed', $at, $at, NULL, NULL, NULL);",
        ("$id", id), ("$at", startedAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

  private async Task SeedWorkflowChildRowsAsync(int runId, DateTimeOffset? at, DateTimeOffset logAt)
  {
    string suffix = at is null ? "null" : "set";
    object? stamp = at?.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
    await ExecuteRawAsync(
        "INSERT INTO workflow_nodes (run_id, action_id, status, started_at, ended_at, detail) "
        + "VALUES ($r, $a, 'completed', $at, NULL, NULL);",
        ("$r", runId), ("$a", suffix), ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO workflow_steps (run_id, step_id, kind, status, value_json, started_at, ended_at, detail, ordinal) "
        + "VALUES ($r, $s, 'k', 'completed', NULL, $at, NULL, NULL, 0);",
        ("$r", runId), ("$s", suffix), ("$at", stamp)).ConfigureAwait(true);
    await ExecuteRawAsync(
        "INSERT INTO workflow_run_log (run_id, at, kind, text, step_id) VALUES ($r, $at, 'k', 't', NULL);",
        ("$r", runId),
        ("$at", logAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture))).ConfigureAwait(true);
  }

  private Task SeedWorkflowReviewAsync(int workflowId, DateTimeOffset at)
    => ExecuteRawAsync(
        "INSERT INTO workflow_reviews (workflow_id, workflow_version, verdict, reviewer_session_id, "
        + "reviewer_model, requirement_coverage, testability, blast_radius, step_design, findings_json, notes, created_at) "
        + "VALUES ($w, 1, 'approve', 's', NULL, 1, 1, 1, 1, '[]', NULL, $at);",
        ("$w", workflowId), ("$at", at.ToString("o", System.Globalization.CultureInfo.InvariantCulture)));

  private async Task ExecuteRawAsync(string sql, params (string Name, object? Value)[] parameters)
  {
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the caller passes a literal from this test file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    foreach ((string name, object? value) in parameters)
    {
      _ = command.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    _ = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
  }
  private async Task SeedAgentAsync(string label, DateTimeOffset createdAt, int bodySize = 256)
  {
    string id = Guid.NewGuid().ToString();
    await ExecuteAsync(
        "INSERT INTO agents (id, status, failure_reason, model_used, label, task_prompt, created_at, "
        + "completed_at, final_report, workspace_id, provider, attempts, phase, contract) "
        + "VALUES ($id, 2, NULL, 'provider/model', $label, 'task', $at, NULL, NULL, NULL, NULL, 0, NULL, NULL);",
        createdAt, ("$id", id), ("$label", label)).ConfigureAwait(true);
    await ExecuteAsync(
        "INSERT INTO agent_messages (agent_id, seq, role, content, meta_json) "
        + "VALUES ($id, 0, 'Assistant', $body, '{\"Timestamp\":\"2026-01-01T00:00:00+00:00\",\"ToolCalls\":null,\"ToolCallId\":null}');",
        createdAt, ("$id", id), ("$body", new string('x', bodySize))).ConfigureAwait(true);
  }

  private async Task<IReadOnlyList<string>> AgentIdsAsync()
  {
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT label FROM agents ORDER BY label;";
    using SqliteDataReader reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    List<string> labels = [];
    while (await reader.ReadAsync(TestContext.Current.CancellationToken).ConfigureAwait(true))
    {
      labels.Add(reader.GetString(0));
    }

    return labels;
  }

  private async Task<long> ScalarAsync(string sql)
  {
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the caller passes a literal from this test file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)
        .ConfigureAwait(true), System.Globalization.CultureInfo.InvariantCulture);
  }

  private async Task ExecuteAsync(string sql, DateTimeOffset at,
      params (string Name, string Value)[] parameters)
  {
#pragma warning disable CA2007
    await using SqliteConnection connection = _database.Open();
#pragma warning restore CA2007
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the caller passes a literal from this test file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    _ = command.Parameters.AddWithValue("$at", at.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
    foreach ((string name, string value) in parameters)
    {
      _ = command.Parameters.AddWithValue(name, value);
    }

    _ = await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
  }


  /// <summary>A fixed clock, so a window is a fact about the fixture rather than about today.
  ///     </summary>
  private sealed class FixedClock(DateTimeOffset now) : TimeProvider
  {
    public override DateTimeOffset GetUtcNow() => now;
  }

  /// <summary>An in-memory preference store, so a window can be set without a database.</summary>
  private sealed class MemoryPreferences : IAppPreferenceStore
  {
    private readonly Dictionary<string, string> _values = [];

    public Task<string?> GetAsync(string key, CancellationToken ct = default)
        => Task.FromResult(_values.TryGetValue(key, out string? value) ? value : null);

    public Task<bool> SetAsync(string key, string value, CancellationToken ct = default)
    {
      _values[key] = value;
      return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
      => Task.FromResult(_values.Remove(key));
  }
}
