using CsCheck;

namespace eThangAgent.WorkflowDomain.Tests;

/// <summary>The journal's identity rule over arbitrary record sequences: a step id names one
///     call, so recording the same id twice replaces its row in place, the order is
///     first-seen, and a replay answers from the last record for that id.</summary>
[Trait("Category", "Property")]
public class WorkflowJournalPropertyTests
{
  private static readonly Gen<string> GenId = Gen.Int[0, 4].Select(i => "step-" + i);

  private static readonly Gen<WorkflowNodeStatus> GenStatus =
      Gen.Int[0, 2].Select(i => new[]
      {
        WorkflowNodeStatus.Succeeded,
        WorkflowNodeStatus.Failed,
        WorkflowNodeStatus.Skipped,
      }[i]);

  private static readonly Gen<WorkflowStepState> GenStep =
      from id in GenId
      from status in GenStatus
      select WorkflowStepState.Checked(id, WorkflowStepKind.Step, status, null, null, null, null);

  [Fact]
  public void Record_ArbitrarySequence_KeepsOneRowPerIdInFirstSeenOrder()
  {
    GenStep.Array[0, 6].Sample(steps =>
    {
      WorkflowJournal journal = WorkflowJournal.Empty;
      foreach (WorkflowStepState step in steps)
      {
        journal = journal.Record(step);
      }

      string[] expectedOrder = [.. steps.Select(step => step.StepId).Distinct(StringComparer.Ordinal)];
      Assert.Equal(expectedOrder, journal.Steps.Select(step => step.StepId));

      foreach (WorkflowStepState recorded in journal.Steps)
      {
        WorkflowStepState last = steps.Last(step => string.Equals(step.StepId, recorded.StepId, StringComparison.Ordinal));
        Assert.Equal(last, recorded);
        Assert.Equal(last.IsSucceeded, journal.IsReplayable(recorded.StepId));
      }
    });
  }
}
