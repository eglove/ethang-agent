using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>agent.launch records the successor on the turn's ledger ONLY during a handoff
///     turn. In an ordinary turn a launch is the pre-existing act - a sibling starts and the
///     turn continues - so nothing is recorded and the loop's finish path is untouched.
///     <para>The distinction is the whole of the handoff contract: a launch that always
///     recorded would end every turn that started a sibling.</para></summary>
public class AgentLaunchHandoffRecordingTests
{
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

  private static AgentCapabilityProvider Make(IAgentLaunchCommand launcher)
      => new(new AgentProviderServices(new NoQueries(), Launcher: launcher));

  [Fact]
  public async Task HandoffTurn_RecordsTheLaunchedId()
  {
    AgentId created = AgentId.NewId();
    AgentCapabilityProvider provider = Make(new FakeLauncher(created));

    using (HandoffLedger.Push())
    {
      HandoffLedger ledger = HandoffLedger.Current!;
      ledger.RequestHandoff();

      CapabilityInvocationResult result = await provider.InvokeAsync("launch",
          /*lang=json,strict*/
          """{"prompt":"finish the parser","requestedBy":"self"}""", TestContext.Current.CancellationToken);

      Assert.False(result.IsError, result.Content);
      Assert.Equal(created, ledger.Launched);
    }
  }

  [Fact]
  public async Task OrdinaryTurn_RecordsNothing()
  {
    AgentId created = AgentId.NewId();
    AgentCapabilityProvider provider = Make(new FakeLauncher(created));

    using (HandoffLedger.Push())
    {
      HandoffLedger ledger = HandoffLedger.Current!;

      CapabilityInvocationResult result = await provider.InvokeAsync("launch",
          /*lang=json,strict*/
          """{"prompt":"audit the retry path","requestedBy":"self"}""", TestContext.Current.CancellationToken);

      Assert.False(result.IsError, result.Content);
      Assert.Equal($"id={created} status=running", result.Content);
      Assert.Null(ledger.Launched);
      Assert.False(ledger.IsHandoffTurn);
    }
  }
}
