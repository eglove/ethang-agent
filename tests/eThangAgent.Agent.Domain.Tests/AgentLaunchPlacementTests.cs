#pragma warning disable JSON002 // Probable JSON string detected

using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>Where a launch puts the agent it starts: a cell beside the caller when the user
///     asked for it, the background when the model started it on its own initiative, and in
///     place of the caller's own cell during a context handoff.</summary>
public class AgentLaunchPlacementTests
{
  private sealed class NoQueries : IAgentQueries
  {
    public Task<Result<AgentRecord>> GetStatus(AgentId id, CancellationToken ct = default)
        => throw new NotSupportedException("not exercised");

    public Task<Result<string>> GetResult(AgentId id, CancellationToken ct = default)
        => throw new NotSupportedException("not exercised");
  }

  private sealed class FakeLauncher : IAgentLaunchCommand
  {
    public List<AgentLaunchRequest> Requests { get; } = [];

    public Task<Result<AgentId>> StartAsync(AgentLaunchRequest request, CancellationToken ct = default)
    {
      Requests.Add(request);
      return Task.FromResult(Result.Success(AgentId.NewId()));
    }
  }

  private static AgentCapabilityProvider Make(IAgentLaunchCommand launcher)
      => new(new AgentProviderServices(new NoQueries(), Launcher: launcher));

  private static Task<CapabilityInvocationResult> Launch(AgentCapabilityProvider provider, string json)
      => provider.InvokeAsync("launch", json, TestContext.Current.CancellationToken);

  [Fact]
  public async Task OrdinaryTurn_UserAskedForTheAgent_LaunchesBesideTheCaller()
  {
    FakeLauncher launcher = new();

    CapabilityInvocationResult result = await Launch(Make(launcher),
        """{"prompt":"go","requestedBy":"user"}""");

    Assert.False(result.IsError, result.Content);
    Assert.Equal(AgentLaunchPlacement.Cell, Assert.Single(launcher.Requests).Placement);
  }

  [Fact]
  public async Task OrdinaryTurn_ModelStartedTheAgent_LaunchesInTheBackground()
  {
    FakeLauncher launcher = new();

    CapabilityInvocationResult result = await Launch(Make(launcher),
        """{"prompt":"go","requestedBy":"self"}""");

    Assert.False(result.IsError, result.Content);
    Assert.Equal(AgentLaunchPlacement.Background, Assert.Single(launcher.Requests).Placement);
  }

  // NO DEFAULT: a launch that does not say who asked would silently pick a cell or the
  // background for the user, so it is refused and the model states it.
  [Theory]
  [InlineData("""{"prompt":"go"}""")]
  [InlineData("""{"prompt":"go","requestedBy":""}""")]
  [InlineData("""{"prompt":"go","requestedBy":"robot"}""")]
  [InlineData("""{"prompt":"go","requestedBy":1}""")]
  public async Task Launch_WithoutAValidRequestedBy_IsRefused_AndStartsNothing(string json)
  {
    FakeLauncher launcher = new();

    CapabilityInvocationResult result = await Launch(Make(launcher), json);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", result.Content, StringComparison.Ordinal);
    Assert.Contains("requestedBy", result.Content, StringComparison.Ordinal);
    Assert.Empty(launcher.Requests);
  }

  [Fact]
  public async Task HandoffTurn_ModelHandsTheWorkOver_ReplacesTheCallersCell()
  {
    FakeLauncher launcher = new();
    AgentCapabilityProvider provider = Make(launcher);

    using (HandoffLedger.Push())
    {
      HandoffLedger.Current!.RequestHandoff();

      CapabilityInvocationResult result = await Launch(provider,
          """{"prompt":"finish the parser","requestedBy":"self"}""");

      Assert.False(result.IsError, result.Content);
      Assert.Equal(AgentLaunchPlacement.Replace, Assert.Single(launcher.Requests).Placement);
    }
  }

  // A HANDOFF IS NOT THE USER ASKING FOR AN AGENT: the harness is replacing the caller's
  // cell, so a launch that claims the user asked for it is refused.
  [Fact]
  public async Task HandoffTurn_ClaimingTheUserAsked_IsRefused_AndStartsNothing()
  {
    FakeLauncher launcher = new();
    AgentCapabilityProvider provider = Make(launcher);

    using (HandoffLedger.Push())
    {
      HandoffLedger.Current!.RequestHandoff();

      CapabilityInvocationResult result = await Launch(provider,
          """{"prompt":"finish the parser","requestedBy":"user"}""");

      Assert.True(result.IsError);
      Assert.StartsWith("Error [InvalidActionInput]:", result.Content, StringComparison.Ordinal);
      Assert.Empty(launcher.Requests);
    }
  }

  [Fact]
  public void Launch_DeclaresRequestedBy_AndNamesBothPlacements()
  {
    ActionDescriptor launch = Assert.Single(Make(new FakeLauncher()).Actions, a => a.Name == "launch");

    Assert.Equal(["prompt", "requestedBy"], launch.RequiredParameters);
    Assert.Contains("requestedBy", launch.Description, StringComparison.Ordinal);
    Assert.Contains("background", launch.Description, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void HandoffInstruction_StatesTheHandoffShape()
  {
    Assert.Contains("requestedBy", HandoffInstruction.Text, StringComparison.Ordinal);
    Assert.Contains("replaces your cell", HandoffInstruction.Text, StringComparison.Ordinal);
  }
}
