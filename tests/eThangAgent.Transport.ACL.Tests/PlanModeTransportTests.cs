using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Transport.ACL.Tests;

/// <summary>The plan-mode half of the root-turn wire: the strict kind set recognizes the
///     payload, the host applies the flag a request carries before running the turn, and a
///     mid-turn change is relayed to the app.</summary>
[Trait("Category", "Process")]
public sealed class PlanModeTransportTests
{
  [Fact]
  public void PlanModePayload_RoundTrips_AndKindIsRecognized()
  {
    Assert.Contains("plan-mode", RootTurnProtocol.EventKinds);
    string payload = RootTurnPlanModePayload.Serialize(true);
    RootTurnPlanModePayload parsed = Assert.IsType<RootTurnPlanModePayload>(
        RootTurnPlanModePayload.Parse(payload));
    Assert.True(parsed.Enabled);
    Assert.Null(RootTurnPlanModePayload.Parse("not-json"));
  }

  [Fact]
  public async Task RunTurn_PlanModeEnteredMidTurn_EmitsPlanModeEvents()
  {
    PlanModeState state = new();
    using ScriptedRootHost host = ScriptedRootHost.Start("done", ["a", "b"],
        betweenDeltas: () => state.Enter(),
        options: new ScriptedOptions(PlanMode: state));
    List<RootTurnEvent> events = [];

    Result<string> result = await host.RunTurnAsync(
        new RootTurnRequest("turn-plan", "plan it", []) { PlanMode = false }, events.Add,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.True(state.Enabled);
    Assert.Equal([false, true], events.Where(e => e.Kind == "plan-mode")
        .Select(e => RootTurnPlanModePayload.Parse(e.Payload)!.Enabled));
  }

  [Fact]
  public async Task RunTurn_RequestCarriesPlanMode_AppliesItBeforeTheTurn()
  {
    PlanModeState state = new();
    using ScriptedRootHost host = ScriptedRootHost.Start("done", [""],
        options: new ScriptedOptions(PlanMode: state));
    List<RootTurnEvent> events = [];

    Result<string> result = await host.RunTurnAsync(
        new RootTurnRequest("turn-plan-on", "plan it", []) { PlanMode = true }, events.Add,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess, result.Error?.Message);
    Assert.True(state.Enabled);
    Assert.Contains(events, e => e.Kind == "plan-mode"
        && RootTurnPlanModePayload.Parse(e.Payload) is { Enabled: true });
  }
}
