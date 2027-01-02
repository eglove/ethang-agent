using eThangAgent.AgentDomain;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>The retention run's reported totals: every table the sweep names counts toward the
///     run's row total, so the loop's report accounts for cumulative history as well as
///     transcripts and tool output.
///     </summary>
public class RetentionRunTests
{
  private static readonly DateTimeOffset Cutoff = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);

  [Fact]
  public void RowsDeleted_SumsTheCountOfEveryReportedTable()
  {
    Dictionary<string, int> deleted = new()
    {
      ["agents"] = 3,
      ["agent_messages"] = 5,
      ["agent_events"] = 11,
      ["background_agents"] = 2,
      ["command_runs"] = 1,
      ["state_keys"] = 4,
      ["state_events"] = 7,
      ["transitions"] = 6,
      ["watchdog_events"] = 8,
      ["mcp_decisions"] = 9,
      ["workflow_run_log"] = 10,
      ["workflow_nodes"] = 12,
      ["workflow_steps"] = 13,
      ["workflow_runs"] = 14,
      ["workflow_reviews"] = 15,
      ["tool_output_archive"] = 16,
    };
    RetentionRun run = new(TimeSpan.FromDays(30), Cutoff, deleted,
        2000, 1000, 0, null, Cutoff.AddMinutes(1));

    Assert.Equal(deleted.Values.Sum(), run.RowsDeleted);
  }

  [Fact]
  public void RowsDeleted_IsZero_WhenNoTableReportsARow()
  {
    RetentionRun run = new(TimeSpan.FromDays(30), Cutoff,
        new Dictionary<string, int> { ["agents"] = 0, ["agent_events"] = 0 },
        2000, 2000, 0, null, Cutoff.AddMinutes(1));

    Assert.Equal(0, run.RowsDeleted);
  }

  [Fact]
  public void BytesReclaimed_IsTheDifferenceBetweenTheBeforeAndAfterSizes()
  {
    const long before = 2000;
    const long after = 1000;
    RetentionRun run = new(TimeSpan.FromDays(30), Cutoff, new Dictionary<string, int>(),
        before, after, 0, null, Cutoff.AddMinutes(1));

    Assert.Equal(before - after, run.BytesReclaimed);
  }
}
