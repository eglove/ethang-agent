using Xunit;

namespace eThangAgent.PlanDomain.Tests;

/// <summary>The brief is the WHOLE instruction a launched session gets: it inherits no
///     transcript from the session that wrote the plan, so everything it needs has to be in
///     this text.
///     <para>IT IS RENDERED, NOT WRITTEN. The same step always produces the same brief, so a
///     session cannot be told a contract the runner does not enforce - and the contract here
///     says the harness launches the next step, which is what the runner does.</para></summary>
public class PlanStepBriefTests
{
  private static Plan PlanWith(params (string Title, string? Detail)[] steps)
  {
    Plan plan = Plan.New("Plan title", "The goal body", "session-1", DateTimeOffset.UtcNow);
    foreach ((string title, string? detail) in steps)
    {
      plan = plan.AddStep(title, detail);
    }

    return plan;
  }

  [Fact]
  public void Render_NamesThePlanTheStepAndTheRequirement()
  {
    Plan plan = PlanWith(("migrate the table", "Add the column and backfill it."), ("next", null));
    string brief = PlanStepBrief.Render(plan, plan.Steps[0]);

    Assert.Contains("Plan #0, step 1 of 2: migrate the table", brief, StringComparison.Ordinal);
    Assert.Contains("The goal body", brief, StringComparison.Ordinal);
    Assert.Contains("Add the column and backfill it.", brief, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_SaysACompletingStepStartsTheNextOne()
  {
    Plan plan = PlanWith(("first", null), ("second", null));
    string brief = PlanStepBrief.Render(plan, plan.Steps[0]);

    Assert.Contains("Completing this step is what starts step 2", brief, StringComparison.Ordinal);
    Assert.Contains("The harness launches it", brief, StringComparison.Ordinal);
    Assert.Contains("you do not start another agent yourself", brief, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_SaysTheLastStepHasNothingLeftToRun()
  {
    Plan plan = PlanWith(("first", null), ("second", null));
    string brief = PlanStepBrief.Render(plan, plan.Steps[1]);

    Assert.Contains("last step the harness has to launch", brief, StringComparison.Ordinal);
    Assert.DoesNotContain("starts step", brief, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_StatesTheCompletionContractAndTheSkippedExit()
  {
    Plan plan = PlanWith(("only", null));
    string brief = PlanStepBrief.Render(plan, plan.Steps[0]);

    Assert.Contains("Mark step 1 InProgress", brief, StringComparison.Ordinal);
    Assert.Contains("CompletionGateNotFresh", brief, StringComparison.Ordinal);
    Assert.Contains("mark it Skipped", brief, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_SaysSoWhenAStepCarriesNoDetail()
  {
    Plan plan = PlanWith(("only", null));
    string brief = PlanStepBrief.Render(plan, plan.Steps[0]);

    Assert.Contains("carries no detail", brief, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_IsDeterministic()
  {
    Plan plan = PlanWith(("a", "do a"), ("b", null));
    Assert.Equal(PlanStepBrief.Render(plan, plan.Steps[0]),
        PlanStepBrief.Render(plan, plan.Steps[0]));
  }
}
