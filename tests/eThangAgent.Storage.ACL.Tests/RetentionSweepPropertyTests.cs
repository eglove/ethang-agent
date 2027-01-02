using System.Globalization;
using CsCheck;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using Microsoft.Data.Sqlite;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The retention sweep over arbitrary row timestamps: after a run no row in a swept
///     table is older than the cutoff, a row inside the window survives unless its parent row
///     was deleted, and no child row outlives the agent or run it belongs to.
///     </summary>
[Trait("Category", "Property")]
public sealed class RetentionSweepPropertyTests : IDisposable
{
  private const int WindowDays = 30;
  private static readonly DateTimeOffset Now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
  private readonly List<string> _paths = [];

  public void Dispose()
  {
    SqliteConnection.ClearAllPools();
    foreach (string path in _paths)
    {
      // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
      try
      {
        File.Delete(path);
      }
      catch
      {
      }
#pragma warning restore CA1031, S108
    }

    GC.SuppressFinalize(this);
  }

  private static readonly Gen<(int Agent, int Event, int Run, int Child, int StateEvent, int Transition, int Decision)> GenRows =
      from agent in Gen.Int[0, 60]
      from evt in Gen.Int[0, 60]
      from run in Gen.Int[0, 60]
      from child in Gen.Int[0, 60]
      from stateEvent in Gen.Int[0, 60]
      from transition in Gen.Int[0, 60]
      from decision in Gen.Int[0, 60]
      select (agent, evt, run, child, stateEvent, transition, decision);

  [Fact]
  public void Sweep_LeavesNoRowOlderThanTheCutoff_AndNoChildWithoutItsParent()
  {
    int verified = 0;
    GenRows.Sample(sample =>
    {
      VerifySample(sample);
      verified++;
    });
    Assert.True(verified > 0, "the property ran at least one sample");
  }

  private void VerifySample(
      (int Agent, int Event, int Run, int Child, int StateEvent, int Transition, int Decision) sample)
  {
    string path = TemplateDatabase.Copy();
    _paths.Add(path);
    AppDatabase database = new(path);
    string agentId = Guid.NewGuid().ToString();

    SeedSample(database, agentId, sample);

    RetentionSweep sweep = new(database, new NoPreferences(), new FixedClock(Now));
    Result<RetentionRun?> run = sweep.RunOnceAsync(TestContext.Current.CancellationToken)
        .GetAwaiter().GetResult();
    Assert.True(run.IsSuccess, run.Error?.Message);

    AssertNothingOlderThanTheCutoff(database, Now.AddDays(-WindowDays));
    AssertNoOrphans(database);
    AssertSurvival(database, agentId, sample);
  }

  private static void SeedSample(AppDatabase database, string agentId,
      (int Agent, int Event, int Run, int Child, int StateEvent, int Transition, int Decision) sample)
  {
    Sql(database,
        "INSERT INTO agents (id, status, failure_reason, model_used, label, task_prompt, created_at, "
        + "completed_at, final_report, workspace_id, provider, attempts, phase, contract) "
        + "VALUES ($id, 2, NULL, 'provider/model', 'prop', 'task', $at, NULL, NULL, NULL, NULL, 0, NULL, NULL);",
        ("$id", agentId), ("$at", At(sample.Agent)));
    Sql(database,
        "INSERT INTO agent_events (agent_id, occurred_at, type, payload_json) VALUES ($id, $at, 'usage', '{}');",
        ("$id", agentId), ("$at", At(sample.Event)));
    Sql(database,
        "INSERT INTO background_agents (agent_session_id, parent_session_id, created_at) VALUES ($id, $id, $at);",
        ("$id", agentId), ("$at", At(sample.Event)));
    Sql(database,
        "INSERT INTO workflows (id, workspace_id, name, description, yaml, version, evidence_json, "
        + "max_concurrency, created_at, updated_at, script_path) "
        + "VALUES (1001, 'w', 'wf', NULL, 'name: wf', 1, NULL, 1, $now, $now, NULL);",
        ("$now", At(0)));
    Sql(database,
        "INSERT INTO workflow_runs (id, workspace_id, workflow_id, definition_version, status, started_at, "
        + "ended_at, session_id, script_fingerprint, exit_value) "
        + "VALUES (2001, 'w', 1001, 1, 'completed', $at, NULL, NULL, NULL, NULL);",
        ("$at", At(sample.Run)));
    Sql(database,
        "INSERT INTO workflow_run_log (run_id, at, kind, text, step_id) VALUES (2001, $at, 'k', 't', NULL);",
        ("$at", At(sample.Child)));
    Sql(database,
        "INSERT INTO workflow_steps (run_id, step_id, kind, status, value_json, started_at, ended_at, detail, ordinal) "
        + "VALUES (2001, 's', 'k', 'completed', NULL, $at, NULL, NULL, 0);",
        ("$at", At(sample.Child)));
    Sql(database,
        "INSERT INTO workflow_reviews (workflow_id, workflow_version, verdict, reviewer_session_id, "
        + "reviewer_model, requirement_coverage, testability, blast_radius, step_design, findings_json, notes, created_at) "
        + "VALUES (1001, 1, 'approve', 's', NULL, 1, 1, 1, 1, '[]', NULL, $at);",
        ("$at", At(sample.Decision)));
    Sql(database,
        "INSERT INTO state_events (workspace_id, kind, payload_json, occurred_at) VALUES ('w', 'k', '{}', $at);",
        ("$at", At(sample.StateEvent)));
    Sql(database,
        "INSERT INTO transitions (id, workspace_id, from_state, to_state, summary, evidence_json, status, created_at) "
        + "VALUES ('t', 'w', 'a', 'b', 's', '{}', 'pending', $at);",
        ("$at", At(sample.Transition)));
    Sql(database,
        "INSERT INTO mcp_decisions (server_id, decision, detail, created_at) VALUES (1, 'allow', NULL, $at);",
        ("$at", At(sample.Decision)));
  }

  private static void AssertNothingOlderThanTheCutoff(AppDatabase database, DateTimeOffset cutoff)
  {
    string stamp = cutoff.ToString("o", CultureInfo.InvariantCulture);
    ExpectRowCount(database, "agents", "SELECT COUNT(*) FROM agents WHERE created_at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "agent_events", "SELECT COUNT(*) FROM agent_events WHERE occurred_at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "background_agents", "SELECT COUNT(*) FROM background_agents WHERE created_at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "workflow_runs", "SELECT COUNT(*) FROM workflow_runs WHERE started_at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "workflow_run_log", "SELECT COUNT(*) FROM workflow_run_log WHERE at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "workflow_steps", "SELECT COUNT(*) FROM workflow_steps WHERE started_at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "workflow_reviews", "SELECT COUNT(*) FROM workflow_reviews WHERE created_at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "state_events", "SELECT COUNT(*) FROM state_events WHERE occurred_at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "transitions", "SELECT COUNT(*) FROM transitions WHERE created_at < $p;", 0, ("$p", stamp));
    ExpectRowCount(database, "mcp_decisions", "SELECT COUNT(*) FROM mcp_decisions WHERE created_at < $p;", 0, ("$p", stamp));
  }

  private static void AssertNoOrphans(AppDatabase database)
  {
    ExpectRowCount(database, "agent_events orphans",
        "SELECT COUNT(*) FROM agent_events WHERE agent_id NOT IN (SELECT id FROM agents);", 0);
    ExpectRowCount(database, "background_agents orphans",
        "SELECT COUNT(*) FROM background_agents WHERE agent_session_id NOT IN (SELECT id FROM agents) "
        + "OR parent_session_id NOT IN (SELECT id FROM agents);", 0);
    ExpectRowCount(database, "workflow_run_log orphans",
        "SELECT COUNT(*) FROM workflow_run_log WHERE run_id NOT IN (SELECT id FROM workflow_runs);", 0);
    ExpectRowCount(database, "workflow_steps orphans",
        "SELECT COUNT(*) FROM workflow_steps WHERE run_id NOT IN (SELECT id FROM workflow_runs);", 0);
  }

  private static void AssertSurvival(AppDatabase database, string agentId,
      (int Agent, int Event, int Run, int Child, int StateEvent, int Transition, int Decision) sample)
  {
    bool agentStays = sample.Agent <= WindowDays;
    bool eventStays = sample.Event <= WindowDays && agentStays;
    bool runStays = sample.Run <= WindowDays;
    bool childStays = sample.Child <= WindowDays && runStays;
    ExpectSurvival(database, agentStays, "SELECT COUNT(*) FROM agents WHERE id = $p;", ("$p", agentId));
    ExpectSurvival(database, eventStays, "SELECT COUNT(*) FROM agent_events WHERE agent_id = $p;", ("$p", agentId));
    ExpectSurvival(database, eventStays, "SELECT COUNT(*) FROM background_agents WHERE agent_session_id = $p;", ("$p", agentId));
    ExpectSurvival(database, runStays, "SELECT COUNT(*) FROM workflow_runs WHERE id = 2001;");
    ExpectSurvival(database, childStays, "SELECT COUNT(*) FROM workflow_run_log WHERE run_id = 2001;");
    ExpectSurvival(database, childStays, "SELECT COUNT(*) FROM workflow_steps WHERE run_id = 2001;");
    ExpectSurvival(database, sample.Decision <= WindowDays, "SELECT COUNT(*) FROM workflow_reviews WHERE workflow_id = 1001;");
    ExpectSurvival(database, sample.StateEvent <= WindowDays, "SELECT COUNT(*) FROM state_events WHERE workspace_id = 'w';");
    ExpectSurvival(database, sample.Transition <= WindowDays, "SELECT COUNT(*) FROM transitions WHERE id = 't';");
    ExpectSurvival(database, sample.Decision <= WindowDays, "SELECT COUNT(*) FROM mcp_decisions WHERE server_id = 1;");
  }

  private static void ExpectSurvival(AppDatabase database, bool survives, string sql,
      params (string Name, string Value)[] parameters) =>
      ExpectRowCount(database, sql, sql, survives ? 1 : 0, parameters);

  private static void ExpectRowCount(AppDatabase database, string label, string sql, long expected,
      params (string Name, string Value)[] parameters) =>
      Assert.True(expected == Scalar(database, sql, parameters),
          label + ": expected " + expected.ToString(CultureInfo.InvariantCulture)
              + " but read " + Scalar(database, sql, parameters).ToString(CultureInfo.InvariantCulture));

  private static string At(int daysAgo) =>
      Now.AddDays(-daysAgo).ToString("o", CultureInfo.InvariantCulture);

  private static void Sql(AppDatabase database, string sql, params (string Name, string Value)[] parameters)
  {
    using SqliteConnection connection = database.Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the caller passes a literal from this test file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    foreach ((string name, string value) in parameters)
    {
      _ = command.Parameters.AddWithValue(name, value);
    }

    _ = command.ExecuteNonQuery();
  }

  private static long Scalar(AppDatabase database, string sql,
      params (string Name, string Value)[] parameters)
  {
    using SqliteConnection connection = database.Open();
    using SqliteCommand command = connection.CreateCommand();
    // Named decision (CA2100): the caller passes a literal from this test file.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
    command.CommandText = sql;
#pragma warning restore CA2100
    foreach ((string name, string value) in parameters)
    {
      _ = command.Parameters.AddWithValue(name, value);
    }

    return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
  }

  /// <summary>A fixed clock, so the cutoff is a fact about the fixture rather than about today.
  ///     </summary>
  private sealed class FixedClock(DateTimeOffset now) : TimeProvider
  {
    public override DateTimeOffset GetUtcNow() => now;
  }

  /// <summary>An empty preference store: the window is the thirty-day default.
  ///     </summary>
  private sealed class NoPreferences : IAppPreferenceStore
  {
    public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult<string?>(null);

    public Task<bool> SetAsync(string key, string value, CancellationToken ct = default) => Task.FromResult(true);

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default) => Task.FromResult(true);
  }
}
