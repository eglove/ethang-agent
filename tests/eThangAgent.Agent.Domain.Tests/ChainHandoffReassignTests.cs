using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>A chain step's claim follows its handoff: an agent that holds a LIVE chain step
///     claim and launches a successor moves that claim to the new session, on the same
///     position, keeping the attempt count and the claim clock.
///     <para>THE LOOKUP IS BY THE LAUNCHING SESSION. The successor has no claim yet, so
///     finding the chain by the launched id would find nothing and the claim would stay
///     behind on a session whose turn is ending.</para>
///     <para>A REASSIGN FAILURE DOES NOT FAIL THE LAUNCH: the successor exists, the launch
///     result stands, and the failure is reported as a notice line beside it.</para></summary>
public class ChainHandoffReassignTests
{
  private static readonly DateTimeOffset T0 = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

  private const string Launching = "session-launching";

  /// <summary>The store the provider reads and writes: it counts the lookup and the saves so
  ///     a test can state 'read once, written never' rather than infer it.</summary>
  private sealed class RecordingStore : IChainStore
  {
    private readonly Dictionary<int, Chain> _chains = [];
    private int _next = 1;

    public int Lookups { get; private set; }

    public int Saves { get; private set; }

    /// <summary>When set, the next save fails with this error instead of landing.</summary>
    public DomainError? RefuseSave { get; set; }

    public void ResetCounters()
    {
      Lookups = 0;
      Saves = 0;
    }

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
      Saves++;
      if (RefuseSave is { } refusal)
      {
        RefuseSave = null;
        return Task.FromResult(Result.Failure<Chain>(refusal));
      }

      if (!_chains.TryGetValue(chain.Id, out Chain? current))
      {
        return Task.FromResult(Result.Failure<Chain>(
            new DomainError("ChainNotFound", $"no chain #{chain.Id}")));
      }

      if (current.Version != expectedVersion)
      {
        return Task.FromResult(Result.Failure<Chain>(new DomainError("VersionConflict",
            $"chain #{chain.Id} is at v{current.Version}; expectedVersion was {expectedVersion}")));
      }

      Chain saved = chain with { Version = current.Version + 1 };
      _chains[saved.Id] = saved;
      return Task.FromResult(Result.Success(saved));
    }

    public Task<Result<Chain?>> FindBySessionAsync(string sessionId, CancellationToken ct = default)
    {
      Lookups++;
      return Task.FromResult(Result.Success(_chains.Values.FirstOrDefault(chain => chain.Steps
          .Any(step => string.Equals(step.SessionId, sessionId, StringComparison.Ordinal)))));
    }
  }

  private sealed class NoQueries : IAgentQueries
  {
    public Task<Result<AgentRecord>> GetStatus(AgentId id, CancellationToken ct = default)
        => throw new NotSupportedException("not exercised");

    public Task<Result<string>> GetResult(AgentId id, CancellationToken ct = default)
        => throw new NotSupportedException("not exercised");
  }

  private sealed class FakeLauncher(AgentId id) : IAgentLaunchCommand
  {
    public Task<Result<AgentId>> StartAsync(AgentLaunchRequest request, CancellationToken ct = default)
        => Task.FromResult(Result.Success(id));
  }

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }

  /// <summary>A chain of <paramref name="positions"/> steps in a fake store, at T0.</summary>
  private static async Task<Chain> NewChainAsync(ChainService service, params int[] positions)
  {
    Result<Chain> created = await service.CreateAsync(
        ChainCreation.Implementing("ws-1", 7, 1, "Handoff", Launching,
            positions.Length == 0 ? [1, 2] : positions),
        T0, TestContext.Current.CancellationToken).ConfigureAwait(false);
    return Must(created);
  }

  /// <summary>A provider whose launch seam answers with <paramref name="successor"/> and
  ///     whose chain lookup runs against <paramref name="service"/> as the launching session.</summary>
  private static AgentCapabilityProvider Provider(ChainService? service, AgentId successor,
      Func<string?>? sessionId = null)
      => new(new AgentProviderServices(new NoQueries(),
          Launcher: new FakeLauncher(successor),
          Chains: service,
          SessionId: sessionId ?? (() => Launching)));

  private static Task<CapabilityInvocationResult> LaunchAsync(AgentCapabilityProvider provider)
      => provider.InvokeAsync("launch",
          /*lang=json,strict*/
          """{"prompt":"continue the parser"}""", TestContext.Current.CancellationToken);

  /// <summary>The claim that is live when the handoff happens: chain 7 position 2, attempt 1.
  ///     The attempt count and the claim clock are read back from the record the tests assert
  ///     against, so 'unchanged' means unchanged in the store rather than in a local copy.</summary>
  private static async Task<(ChainService Service, RecordingStore Store, Chain Chain)>
      ChainClaimedAtPositionTwoAsync()
  {
    RecordingStore store = new();
    ChainService service = new(store);
    Chain chain = await NewChainAsync(service, 1, 2).ConfigureAwait(false);
    _ = Must(await service.ClaimStepAsync(chain.Id, 2, Launching, T0,
        TestContext.Current.CancellationToken).ConfigureAwait(false));
    store.ResetCounters();
    Chain claimed = Must(await service.GetAsync(chain.Id, TestContext.Current.CancellationToken)
        .ConfigureAwait(false));
    return (service, store, claimed);
  }

  [Fact]
  public async Task Launch_FromASessionHoldingALiveClaim_MovesTheClaimToTheSuccessor()
  {
    (ChainService service, RecordingStore store, Chain chain) =
        await ChainClaimedAtPositionTwoAsync();
    AgentId successor = AgentId.NewId();

    CapabilityInvocationResult result =
        await LaunchAsync(Provider(service, successor));

    Assert.False(result.IsError, result.Content);
    Chain after = Must(await service.GetAsync(chain.Id, TestContext.Current.CancellationToken)
        );
    ChainStep step = after.Steps.First(candidate => candidate.Position == 2);
    Assert.Equal(ChainStepStatus.Running, step.Status);
    Assert.Equal(successor.ToString(), step.SessionId);
    Assert.Equal(1, store.Saves);
  }

  /// <summary>A handoff is the SAME ATTEMPT CONTINUING. Incrementing the count would let a
  ///     long step exhaust its attempt bound by handing off, which is the trap the reassign
  ///     exists to avoid - so the count and the claim clock are both pinned here.</summary>
  [Fact]
  public async Task Launch_FromASessionHoldingALiveClaim_KeepsTheAttemptCountAndTheClaimClock()
  {
    (ChainService service, _, Chain chain) =
        await ChainClaimedAtPositionTwoAsync();
    ChainStep before = chain.Steps.First(candidate => candidate.Position == 2);
    Assert.Equal(1, before.Attempts);

    _ = await LaunchAsync(Provider(service, AgentId.NewId()));

    Chain after = Must(await service.GetAsync(chain.Id, TestContext.Current.CancellationToken)
        );
    ChainStep step = after.Steps.First(candidate => candidate.Position == 2);
    Assert.Equal(1, step.Attempts);
    Assert.Equal(before.ClaimedAt, step.ClaimedAt);
  }

  [Fact]
  public async Task Launch_FromASessionHoldingNoClaim_ReadsTheChainOnceAndWritesNever()
  {
    RecordingStore store = new();
    ChainService service = new(store);
    _ = await NewChainAsync(service, 1, 2);
    store.ResetCounters();

    CapabilityInvocationResult result = await LaunchAsync(
        Provider(service, AgentId.NewId(), () => "session-stranger"));

    Assert.False(result.IsError, result.Content);
    Assert.Equal(1, store.Lookups);
    Assert.Equal(0, store.Saves);
  }

  /// <summary>A claim RELEASED before the launch names no session any more, so the lookup
  ///     finds nothing and the launch writes nothing - and, crucially, reports no error.</summary>
  [Fact]
  public async Task Launch_AfterTheClaimWasReleased_ReassignsNothingAndReportsNoError()
  {
    RecordingStore store = new();
    ChainService service = new(store);
    Chain chain = await NewChainAsync(service, 1, 2);
    _ = Must(await service.ClaimStepAsync(chain.Id, 2, Launching, T0,
        TestContext.Current.CancellationToken));
    _ = Must(await service.ReleaseStepAsync(chain.Id, 2, ChainActor.Harness, T0,
        TestContext.Current.CancellationToken));
    store.ResetCounters();

    CapabilityInvocationResult result =
        await LaunchAsync(Provider(service, AgentId.NewId()));

    Assert.False(result.IsError, result.Content);
    Assert.Equal(0, store.Saves);
    Chain after = Must(await service.GetAsync(chain.Id, TestContext.Current.CancellationToken)
        );
    ChainStep step = after.Steps.First(candidate => candidate.Position == 2);
    Assert.Equal(ChainStepStatus.Pending, step.Status);
    Assert.Null(step.SessionId);
  }

  /// <summary>Only a RUNNING step's claim belongs to a session. A settled step still names
  ///     the session that ran it, so the lookup finds it - and it must not be reassigned.
  ///     </summary>
  [Fact]
  public async Task Launch_WhenTheHeldStepIsNotRunning_ReassignsNothing()
  {
    RecordingStore store = new();
    ChainService service = new(store);
    Chain chain = await NewChainAsync(service, 1, 2);
    _ = Must(await service.ClaimStepAsync(chain.Id, 2, Launching, T0,
        TestContext.Current.CancellationToken));
    _ = Must(await service.SettleStepAsync(chain.Id, 2, ChainStepStatus.Done,
        ChainActor.Session(Launching), "landed", T0,
        TestContext.Current.CancellationToken));
    store.ResetCounters();

    CapabilityInvocationResult result =
        await LaunchAsync(Provider(service, AgentId.NewId()));

    Assert.False(result.IsError, result.Content);
    Assert.Equal(0, store.Saves);
    Chain after = Must(await service.GetAsync(chain.Id, TestContext.Current.CancellationToken)
        );
    ChainStep step = after.Steps.First(candidate => candidate.Position == 2);
    Assert.Equal(ChainStepStatus.Done, step.Status);
    Assert.Equal(Launching, step.SessionId);
  }

  /// <summary>THE LAUNCH STANDS. The successor exists and its id is valid, so a chain write
  ///     that did not land is reported beside the result rather than turned into a refusal
  ///     that would claim nothing was started.</summary>
  [Fact]
  public async Task Launch_WhoseReassignFails_StillReportsTheLaunch_AndNamesWhatDidNotLand()
  {
    (ChainService service, RecordingStore store, Chain chain) =
        await ChainClaimedAtPositionTwoAsync();
    AgentId successor = AgentId.NewId();
    store.RefuseSave = new DomainError("ChainUnavailable", "the chain table is locked");

    CapabilityInvocationResult result =
        await LaunchAsync(Provider(service, successor));

    Assert.False(result.IsError, result.Content);
    string[] lines = result.Content.Split(Environment.NewLine);
    Assert.Equal($"id={successor} status=running", lines[0]);
    Assert.Contains("step 2 of chain #" + chain.Id, lines[1], StringComparison.Ordinal);
    Assert.Contains("ChainUnavailable", lines[1], StringComparison.Ordinal);
    Chain after = Must(await service.GetAsync(chain.Id, TestContext.Current.CancellationToken)
        );
    Assert.Equal(Launching, after.Steps.First(candidate => candidate.Position == 2).SessionId);
  }

  /// <summary>A host that wired no chain service launches exactly as it always did: the
  ///     launch is not gated on a record the host never had.</summary>
  [Fact]
  public async Task Launch_WithNoChainServiceWired_ReportsTheLaunchUnchanged()
  {
    AgentId successor = AgentId.NewId();

    CapabilityInvocationResult result = await LaunchAsync(
        Provider(null, successor));

    Assert.False(result.IsError, result.Content);
    Assert.Equal($"id={successor} status=running", result.Content);
  }
};
