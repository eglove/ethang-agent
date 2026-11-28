using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>Completing a REFINE step moves the chain, and it does so WITHOUT the refiner writing
///     a plan step Done.
///     <para>THE DEFECT THESE PIN: the only completion the harness understood was a plan step
///     marked Done, and a refine step sits at a plan position carrying implementation work - so
///     chain #59's refiner marked plan step 1 Done before any implementation commit existed. The
///     plan record read Done for work nobody had done.</para>
///     <para>EVERY TEST HERE COMPLETES A REFINE STEP AND ASSERTS THE CHAIN MOVED WITHOUT ANY PLAN
///     WRITE. That is the whole contract.</para></summary>
public class ChainRefineServiceTests
{
  private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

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
            : Result.Failure<Chain>(new DomainError("ChainNotFound", $"no chain #{id}")));

    public Task<Result<ChainCatalog>> ListAsync(ChainStatus? status, CancellationToken ct = default)
        => Task.FromResult(Result.Success(new ChainCatalog(
            [.. _chains.Values.Where(c => status is null || c.Status == status)], [])));

    public Task<Result<Chain>> SaveAsync(Chain chain, int expectedVersion, CancellationToken ct = default)
    {
      if (!_chains.TryGetValue(chain.Id, out Chain? current))
      {
        return Task.FromResult(Result.Failure<Chain>(new DomainError("ChainNotFound", "gone")));
      }

      if (current.Version != expectedVersion)
      {
        return Task.FromResult(Result.Failure<Chain>(new DomainError("VersionConflict", "stale")));
      }

      Chain saved = chain with { Version = current.Version + 1 };
      _chains[saved.Id] = saved;
      return Task.FromResult(Result.Success(saved));
    }

    public Task<Result<Chain?>> FindBySessionAsync(string sessionId, CancellationToken ct = default)
        => Task.FromResult(Result.Success(_chains.Values.FirstOrDefault(chain => chain.Steps
            .Any(step => string.Equals(step.SessionId, sessionId, StringComparison.Ordinal)))));
  }

  private sealed class FakeLaunch : IChainResumeLaunchPort
  {
    public List<ChainStepAssignment> Started { get; } = [];

    public Task<Result<string>> StartResumedSessionAsync(ChainStepAssignment assignment,
        CancellationToken ct = default)
    {
      Started.Add(assignment);
      return Task.FromResult(Result.Success("session-" + assignment.Position));
    }
  }

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }

  /// <summary>A chain whose step 1 is a refine and step 2 is the implementation, with the refine
  ///     step claimed by a session.</summary>
  private static async Task<(ChainRefineService Service, ChainService Chains, FakeStore Store,
      FakeLaunch Launch, Chain Chain)> NewAsync()
  {
    FakeStore store = new();
    FakeLaunch launch = new();
    ChainService chains = new(store);
    Chain chain = Must(await chains.CreateAsync(new ChainCreation("C:\\ws", 3, 1, "t",
        "session-root",
        [new ChainStepSeed(1, ChainStepRole.Refine), new ChainStepSeed(2, ChainStepRole.Implement)]),
        T0, TestContext.Current.CancellationToken).ConfigureAwait(true));
    Chain claimed = Must(await store.SaveAsync(chain.ClaimStep(1, "session-refine", T0),
        chain.Version, TestContext.Current.CancellationToken).ConfigureAwait(true));
    return (new ChainRefineService(chains, launch), chains, store, launch, claimed);
  }

  [Fact]
  public async Task CompletingARefineStep_SettlesItAndStartsTheNext_WithNoPlanWrite()
  {
    // THE ONE ACT. The refiner calls chain.refine and the chain moves; nothing writes a plan
    // step, which is the whole point of the role having its own completion.
    (ChainRefineService service, _, FakeStore store, FakeLaunch launch, Chain chain) =
        await NewAsync();

    ChainRefineOutcome outcome = Must(await service.CompleteAsync(chain.Id, "session-refine", T0,
        TestContext.Current.CancellationToken).ConfigureAwait(true));

    Assert.Equal(1, outcome.Position);
    Assert.Equal(2, outcome.StartedPosition);
    Assert.Equal(2, Assert.Single(launch.Started).Position);
    Chain stored = Must(await store.GetAsync(chain.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true));
    Assert.Equal(ChainStepStatus.Done, stored.StepAt(1)!.Status);
    Assert.Equal(ChainStepStatus.Running, stored.StepAt(2)!.Status);
  }

  [Fact]
  public async Task CompletingARefineStepTwice_MovesTheChainOnce()
  {
    // A refiner that retries after a fault must not start two successors for one piece of work.
    (ChainRefineService service, _, _, FakeLaunch launch, Chain chain) = await NewAsync();

    _ = Must(await service.CompleteAsync(chain.Id, "session-refine", T0,
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    ChainRefineOutcome second = Must(await service.CompleteAsync(chain.Id, "session-refine", T0,
        TestContext.Current.CancellationToken).ConfigureAwait(true));

    Assert.Equal(2, Assert.Single(launch.Started).Position);
    Assert.Contains("already settled", second.Reason!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ASessionThatHoldsNoRefineStep_IsRefusedByName()
  {
    // An implementer completes by marking its plan step Done; a reviewer through chain.judge.
    // Neither is a refine completion, and the refusal says so rather than moving the chain.
    (ChainRefineService service, _, _, FakeLaunch launch, Chain chain) = await NewAsync();

    Result<ChainRefineOutcome> outcome = await service.CompleteAsync(chain.Id, "session-impl", T0,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(outcome.IsSuccess);
    Assert.Equal(ChainRefineCode.NotARefineStep, outcome.Error.Code);
    Assert.Empty(launch.Started);
  }

  [Fact]
  public async Task TheLastRefineStep_CompletesTheChain()
  {
    (ChainRefineService service, ChainService chains, FakeStore store, FakeLaunch launch,
        Chain chain) = await NewAsync();
    // Settle the implement step so the refine is all that is left.
    Chain claimed2 = Must(await store.SaveAsync(chain.ClaimStep(2, "session-impl", T0),
        chain.Version, TestContext.Current.CancellationToken).ConfigureAwait(true));
    Chain done2 = Must(await store.SaveAsync(claimed2.SettleStep(2, ChainStepStatus.Done,
        ChainActor.Session("session-impl"), null, T0), claimed2.Version,
        TestContext.Current.CancellationToken).ConfigureAwait(true));

    ChainRefineOutcome outcome = Must(await service.CompleteAsync(done2.Id, "session-refine", T0,
        TestContext.Current.CancellationToken).ConfigureAwait(true));

    Assert.Null(outcome.StartedPosition);
    Assert.Empty(launch.Started);
    Chain stored = Must(await chains.GetAsync(done2.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true));
    Assert.Equal(ChainStatus.Completed, stored.Status);
  }
}
