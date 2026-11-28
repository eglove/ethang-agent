namespace eThangAgent.AgentDomain.Tests;

/// <summary>How a REFINE step completes.
///     <para>THE DEFECT THESE PIN: a refine step's session was told to mark its plan step Done, and
///     a refine step sits at a plan position that carries IMPLEMENTATION work. Chain #59's refiner
///     obeyed, so plan step 1 read Done before any implementation commit existed - the plan record,
///     which is the execution record a reader trusts, was false from the moment the chain
///     started.</para></summary>
public class ChainRefineCompletionTests
{
  [Fact]
  public void RefineBrief_CompletesThroughChainRefine_AndNeverWritesAPlanStepDone()
  {
    ChainBrief brief = ChainBriefRenderer.Render(Facts()).Value!;

    // The completion the brief instructs is the refine step's own, and it names the CHAIN.
    Assert.Contains("chain.refine id=7", brief.Content, StringComparison.Ordinal);
    Assert.DoesNotContain("plan.update-step", brief.Content, StringComparison.Ordinal);
  }

  [Fact]
  public void RefineBrief_ForbidsMarkingAnyStepDone_AndSaysWhy()
  {
    ChainBrief brief = ChainBriefRenderer.Render(Facts()).Value!;

    // The old brief carved an exception ('do not mark anything Done EXCEPT this step') and that
    // exception WAS the defect: 'this step' was an implementation step.
    Assert.Contains("do not mark any step Done", brief.Content, StringComparison.Ordinal);
    Assert.Contains("it stays Pending until that", brief.Content, StringComparison.Ordinal);
    Assert.DoesNotContain("Do not mark anything Done except this step", brief.Content,
        StringComparison.Ordinal);
  }

  [Fact]
  public void RefineContract_CompletesThroughChainRefine_AndForbidsThePlanWrite()
  {
    string text = ChainContractRenderer.Render(ChainContract.For(Facts()));

    // The contract is the copy that survives compaction, which is the one that mattered: the
    // refiner had already read its brief and still wrote the plan Done.
    Assert.Contains("complete your step with `chain.refine`", text, StringComparison.Ordinal);
    Assert.Contains("DO NOT MARK A PLAN STEP DONE", text, StringComparison.Ordinal);
    Assert.DoesNotContain("Then mark this step done", text, StringComparison.Ordinal);
  }

  [Fact]
  public void ImplementBrief_StillCompletesThroughThePlanWrite()
  {
    ChainBrief brief = ChainBriefRenderer.Render(Facts(role: ChainStepRole.Implement)).Value!;

    // FOR AN IMPLEMENT STEP THE PLAN WRITE IS THE COMPLETION FACT: it raises the plan-change
    // event the advance reads. The role fix must not touch it.
    Assert.Contains("plan.update-step id=104 position=3 status=Done", brief.Content,
        StringComparison.Ordinal);
    Assert.DoesNotContain("chain.refine", brief.Content, StringComparison.Ordinal);
  }

  private static ChainBriefFacts Facts(ChainStepRole? role = null) =>
      new(ChainId: 7, ChainTitle: "Refine completion", PlanId: 104, PlanVersion: 3,
          PlanGoal: "Make the plan executable.", AssignedPosition: 3,
          PlanSteps: [
            new ChainBriefPlanStep(1, "First", null),
            new ChainBriefPlanStep(2, "Second", null),
            new ChainBriefPlanStep(3, "Third", null),
          ],
          Predecessors: [], LedgerKey: "sci.refine-completion/ledger",
          Role: role ?? ChainStepRole.Refine);
}
