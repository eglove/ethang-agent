using eThangAgent.AgentDomain;
using eThangAgent.PlanDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Composition.Tests;

/// <summary>Issue #301 D3: a session executing a chain step may complete only THAT step, and a
///     session executing none is unaffected - the ordinary way a plan is worked. Fakes only.</summary>
public class ChainStepOwnershipGateTests
{
  private static readonly DateTimeOffset T0 = new(2026, 10, 29, 10, 0, 0, TimeSpan.Zero);

  private sealed class FakeStore : IChainStore
  {
    private readonly Dictionary<int, Chain> _chains = [];
    private int _next = 1;

    public Task<Result<Chain>> CreateAsync(Chain draft, CancellationToken ct = default)
    {
      Chain saved = draft with { Id = _next++, Version = 1 };
      _chains[saved.Id] = saved;
      return Task.FromResult(Result.Success(saved));
    }

    public Task<Result<Chain>> GetAsync(int id, CancellationToken ct = default)
        => Task.FromResult(_chains.TryGetValue(id, out Chain? chain)
            ? Result.Success(chain)
            : Result.Failure<Chain>(new DomainError("ChainNotFound", "gone")));

    public Task<Result<ChainCatalog>> ListAsync(ChainStatus? status, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new ChainCatalog([.. _chains.Values], [])));

    public Task<Result<Chain>> SaveAsync(Chain chain, int expectedVersion, CancellationToken ct = default)
    {
      Chain saved = chain with { Version = current(chain.Id) + 1 };
      _chains[saved.Id] = saved;
      return Task.FromResult(Result.Success(saved));
    }

    public Task<Result<Chain?>> FindBySessionAsync(string sessionId, CancellationToken ct = default)
        => Task.FromResult(Result.Success(_chains.Values.FirstOrDefault(chain => chain.Steps
            .Any(step => string.Equals(step.SessionId, sessionId, StringComparison.Ordinal)))));

    private int current(int id) => _chains[id].Version;
  }

  private static async Task<ChainStepOwnershipGate> GateForAsync(Chain chain)
  {
    FakeStore store = new();
    _ = await store.CreateAsync(chain, TestContext.Current.CancellationToken).ConfigureAwait(true);
    return new ChainStepOwnershipGate(store);
  }

  private static Chain NewChain(int planId, params int[] positions)
      => Chain.New("C:\\ws", planId, 1, "t", "session-root",
          positions.Length == 0 ? [1] : positions, T0);

  [Fact]
  public async Task Evaluate_ForASessionOutsideAnyChain_Permits()
  {
    ChainStepOwnershipGate gate = await GateForAsync(NewChain(3, 1, 2));

    PlanStepOwnership ownership = await gate
        .EvaluateAsync(3, 1, "session-hand-started", TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    // The ordinary way a plan is worked must keep working: a session with no chain step is
    // not narrowed by a chain it is not part of.
    Assert.True(ownership.Allowed);
    Assert.Null(ownership.Code);
  }

  [Fact]
  public async Task Evaluate_ForTheAssignedStep_Permits()
  {
    Chain chain = NewChain(3, 1, 2).ClaimStep(2, "session-a", T0);
    ChainStepOwnershipGate gate = await GateForAsync(chain);

    PlanStepOwnership ownership = await gate
        .EvaluateAsync(3, 2, "session-a", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(ownership.Allowed);
  }

  [Fact]
  public async Task Evaluate_ForADifferentStep_RefusesNamingTheAssignedOne()
  {
    Chain chain = NewChain(3, 1, 2).ClaimStep(2, "session-a", T0);
    ChainStepOwnershipGate gate = await GateForAsync(chain);

    PlanStepOwnership ownership = await gate
        .EvaluateAsync(3, 1, "session-a", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(ownership.Allowed);
    Assert.Equal(ChainAdvanceCode.ForeignStep, ownership.Code);
    Assert.Contains("step 2", ownership.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Evaluate_ForTheSamePositionOnAnotherPlan_Refuses()
  {
    Chain chain = NewChain(3, 1, 2).ClaimStep(2, "session-a", T0);
    ChainStepOwnershipGate gate = await GateForAsync(chain);

    // The position alone is not the assignment.
    PlanStepOwnership ownership = await gate
        .EvaluateAsync(99, 2, "session-a", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(ownership.Allowed);
    Assert.Equal(ChainAdvanceCode.ForeignStep, ownership.Code);
  }

  [Fact]
  public async Task Evaluate_UnderAClaimTakenLongAgo_Permits_AClaimNeverExpires()
  {
    // A chain step has no time limit: the assignment recorded a year ago is still the
    // assignment, so the owning session may still complete its step.
    Chain chain = NewChain(3, 1, 2).ClaimStep(2, "session-a", T0.AddYears(-1));
    ChainStepOwnershipGate gate = await GateForAsync(chain);

    PlanStepOwnership ownership = await gate
        .EvaluateAsync(3, 2, "session-a", TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(ownership.Allowed);
  }

  [Fact]
  public async Task Evaluate_ForARefineSessionMarkingItsPlanStepDone_RefusesNamingChainRefine()
  {
    // THE DEFECT THIS CLOSES. A refine step sits at a plan position that carries
    // implementation work, and the refiner's assigned position IS that position - so the
    // wrong-step check permitted the write and chain #59's refiner marked plan step 1 Done
    // before any implementation commit existed.
    Chain chain = Chain.NewFromSeeds("C:\\ws", 3, 1, "t", "session-root",
        [new ChainStepSeed(1, ChainStepRole.Refine), ChainStepSeed.Implementing(2)], T0)
        .ClaimStep(1, "session-refiner", T0);
    ChainStepOwnershipGate gate = await GateForAsync(chain);

    PlanStepOwnership ownership = await gate
        .EvaluateAsync(3, 1, "session-refiner", TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.False(ownership.Allowed);
    Assert.Equal(ChainAdvanceCode.RoleCompletesItsOwnStep, ownership.Code);
    Assert.Contains("chain.refine", ownership.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Evaluate_ForAReviewSessionMarkingItsPlanStepDone_RefusesNamingChainJudge()
  {
    // The review role had the same defect and the same fix: its completion is chain.judge,
    // and a plan Done from a reviewer would claim work it did not do.
    Chain chain = Chain.NewFromSeeds("C:\\ws", 3, 1, "t", "session-root",
        [ChainStepSeed.Implementing(1), new ChainStepSeed(2, ChainStepRole.Review)], T0)
        .ClaimStep(2, "session-reviewer", T0);
    ChainStepOwnershipGate gate = await GateForAsync(chain);

    PlanStepOwnership ownership = await gate
        .EvaluateAsync(3, 2, "session-reviewer", TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.False(ownership.Allowed);
    Assert.Equal(ChainAdvanceCode.RoleCompletesItsOwnStep, ownership.Code);
    Assert.Contains("chain.judge", ownership.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Evaluate_ForAnImplementSessionMarkingItsOwnPlanStepDone_Permits()
  {
    // THE GATE MUST NOT DEADLOCK THE LEGAL PATH. For an implement step the plan write IS the
    // completion fact: it raises the plan-change event the advance reads, so at the moment of
    // the write the chain step is Running by construction.
    Chain chain = NewChain(3, 1).ClaimStep(1, "session-impl", T0);
    ChainStepOwnershipGate gate = await GateForAsync(chain);

    PlanStepOwnership ownership = await gate
        .EvaluateAsync(3, 1, "session-impl", TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.True(ownership.Allowed);
    Assert.False(ownership.BackedByThePlan);
  }
}
