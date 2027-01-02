using System.Globalization;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop.Tests;

/// <summary>The retention sweep over the composed host's own temporary SQLite database with the
///     mock provider running: cumulative history older than the window goes, rows inside it
///     stay, a parent row takes its children with it, and current-state tables are untouched.
///     </summary>
[Collection("Desktop E2E")]
[Trait("Category", "Process")]
public sealed class RetentionSweepE2ETests
{
  [Fact]
  public async Task TheComposedHostDatabase_SweepsCumulativeHistory_OlderThanTheWindow()
  {
#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
    await using E2E.HostHarness host = new();
#pragma warning restore CA2007
    host.ClaimHostsForCurrentTest();
    _ = await host.StartAsync();

    DateTimeOffset now = DateTimeOffset.UtcNow;
    DateTimeOffset old = now.AddDays(-40);
    DateTimeOffset recent = now.AddDays(-1);
    string dbPath = host.DatabasePath;

    Execute(dbPath,
        "INSERT INTO agents (id, status, failure_reason, model_used, label, task_prompt, created_at, "
        + "completed_at, final_report, workspace_id, provider, attempts, phase, contract) "
        + "VALUES ('e2e-old', 2, NULL, 'provider/model', 'old', 'task', $at, NULL, NULL, NULL, NULL, 0, NULL, NULL);",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO agents (id, status, failure_reason, model_used, label, task_prompt, created_at, "
        + "completed_at, final_report, workspace_id, provider, attempts, phase, contract) "
        + "VALUES ('e2e-new', 2, NULL, 'provider/model', 'new', 'task', $at, NULL, NULL, NULL, NULL, 0, NULL, NULL);",
        ("$at", recent));
    // An old agent's event and link go with the agent even though their own timestamps are inside
    // the window; a new agent's old event goes by its own timestamp and its recent event stays.
    Execute(dbPath,
        "INSERT INTO agent_events (agent_id, occurred_at, type, payload_json) VALUES ('e2e-old', $at, 'usage', '{}');",
        ("$at", recent));
    Execute(dbPath,
        "INSERT INTO agent_events (agent_id, occurred_at, type, payload_json) VALUES ('e2e-old', $at, 'usage', '{}');",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO agent_events (agent_id, occurred_at, type, payload_json) VALUES ('e2e-new', $at, 'usage', '{}');",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO agent_events (agent_id, occurred_at, type, payload_json) VALUES ('e2e-new', $at, 'usage', '{}');",
        ("$at", recent));
    Execute(dbPath,
        "INSERT INTO background_agents (agent_session_id, parent_session_id, created_at) "
        + "VALUES ('e2e-old', 'e2e-new', $at);",
        ("$at", recent));
    Execute(dbPath,
        "INSERT INTO state_events (workspace_id, kind, payload_json, occurred_at) VALUES ('w', 'k', '{}', $at);",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO transitions (id, workspace_id, from_state, to_state, summary, evidence_json, status, created_at) "
        + "VALUES ('e2e-t', 'w', 'a', 'b', 's', '{}', 'pending', $at);",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO mcp_decisions (server_id, decision, detail, created_at) VALUES (1, 'allow', NULL, $at);",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO workflows (id, workspace_id, name, description, yaml, version, evidence_json, "
        + "max_concurrency, created_at, updated_at, script_path) "
        + "VALUES (1001, 'w', 'wf', NULL, 'name: wf', 1, NULL, 1, $at, $at, NULL);",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO workflow_runs (id, workspace_id, workflow_id, definition_version, status, started_at, "
        + "ended_at, session_id, script_fingerprint, exit_value) "
        + "VALUES (2001, 'w', 1001, 1, 'completed', $at, $at, NULL, NULL, NULL);",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO workflow_run_log (run_id, at, kind, text, step_id) VALUES (2001, $at, 'k', 't', NULL);",
        ("$at", recent));
    Execute(dbPath,
        "INSERT INTO workflow_steps (run_id, step_id, kind, status, value_json, started_at, ended_at, detail, ordinal) "
        + "VALUES (2001, 's', 'k', 'completed', NULL, $at, NULL, NULL, 0);",
        ("$at", recent));
    Execute(dbPath,
        "INSERT INTO workflow_reviews (workflow_id, workflow_version, verdict, reviewer_session_id, "
        + "reviewer_model, requirement_coverage, testability, blast_radius, step_design, findings_json, notes, created_at) "
        + "VALUES (1001, 1, 'approve', 's', NULL, 1, 1, 1, 1, '[]', NULL, $at);",
        ("$at", old));
    Execute(dbPath,
        "INSERT INTO app_preferences (key, value, updated_at) VALUES ('e2e.keep', 'v', $at);",
        ("$at", old));

    AppDatabase database = host.Services.GetRequiredService<AppDatabase>();
    RetentionSweep sweep = new(database, host.Store, TimeProvider.System);

    Result<RetentionRun?> run = await sweep.RunOnceAsync(TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.True(run.IsSuccess, run.Error?.Message);
    RetentionRun report = Assert.IsType<RetentionRun>(run.Value);
    Assert.Equal(1, report.Deleted["agents"]);
    Assert.Equal(3, report.Deleted["agent_events"]);
    Assert.Equal(1, report.Deleted["background_agents"]);
    Assert.Equal(1, report.Deleted["state_events"]);
    Assert.Equal(1, report.Deleted["transitions"]);
    Assert.Equal(1, report.Deleted["mcp_decisions"]);
    Assert.Equal(1, report.Deleted["workflow_runs"]);
    Assert.Equal(1, report.Deleted["workflow_run_log"]);
    Assert.Equal(1, report.Deleted["workflow_steps"]);
    Assert.Equal(1, report.Deleted["workflow_reviews"]);
    Assert.False(report.Deleted.ContainsKey("workflows"));

    Assert.Equal(0L, Scalar(dbPath, "SELECT COUNT(*) FROM agents WHERE id = 'e2e-old';"));
    Assert.Equal(1L, Scalar(dbPath, "SELECT COUNT(*) FROM agents WHERE id = 'e2e-new';"));
    Assert.Equal(1L, Scalar(dbPath,
        "SELECT COUNT(*) FROM agent_events WHERE agent_id = 'e2e-new' AND occurred_at = $at;", ("$at", recent)));
    Assert.Equal(0L, Scalar(dbPath,
        "SELECT COUNT(*) FROM agent_events WHERE agent_id NOT IN (SELECT id FROM agents);"));
    Assert.Equal(0L, Scalar(dbPath,
        "SELECT COUNT(*) FROM background_agents WHERE agent_session_id NOT IN (SELECT id FROM agents);"));
    Assert.Equal(0L, Scalar(dbPath,
        "SELECT COUNT(*) FROM workflow_run_log WHERE run_id NOT IN (SELECT id FROM workflow_runs);"));
    Assert.Equal(1L, Scalar(dbPath, "SELECT COUNT(*) FROM workflows WHERE id = 1001;"));
    Assert.Equal(1L, Scalar(dbPath, "SELECT COUNT(*) FROM app_preferences WHERE key = 'e2e.keep';"));
  }

  private static void Execute(string dbPath, string sql, params (string Name, object Value)[] parameters)
  {
    using SqliteConnection connection = new("Data Source=" + dbPath + ";Pooling=False");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the caller passes a literal from this test file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    AddParameters(command, parameters);
    _ = command.ExecuteNonQuery();
  }

  private static long Scalar(string dbPath, string sql, params (string Name, object Value)[] parameters)
  {
    using SqliteConnection connection = new("Data Source=" + dbPath + ";Pooling=False");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the caller passes a literal from this test file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    AddParameters(command, parameters);
    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
  }

  private static void AddParameters(SqliteCommand command, (string Name, object Value)[] parameters)
  {
    foreach ((string name, object value) in parameters)
    {
      object stored = value is DateTimeOffset at
          ? at.ToString("o", CultureInfo.InvariantCulture)
          : value;
      _ = command.Parameters.AddWithValue(name, stored);
    }
  }
}
