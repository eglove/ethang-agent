using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.Transport.ACL;

namespace eThangAgent.Desktop.Tests;

/// <summary>The desktop's plan-mode control: the status bar shows "plan · read-only" while the
///     session's flag is on, and the exit action clears the flag, persists it, and submits the
///     approval message. Nothing here turns the flag on.</summary>
public class PlanModeControlTests
{
  [Fact]
  public void EnabledPlanMode_ShowsReadOnlyInTheStatusBar()
  {
    PlanModeState state = new();
    state.Enter();
    AgentSessionViewModel vm = Build(state, []);

    Assert.Equal("plan · read-only", vm.Status.PlanMode);
  }

  [Fact]
  public async Task ExitPlanMode_ClearsPersistsAndSubmitsApproval()
  {
    PlanModeState state = new();
    state.Enter();
    List<bool> persisted = [];
    List<string> sent = [];
    AgentSessionViewModel vm = Build(state, persisted, sent);

    await vm.ExitPlanModeAsync();
    await vm.WaitForTurnAsync();

    Assert.False(state.Enabled);
    Assert.Equal([false], persisted);
    Assert.Equal(string.Empty, vm.Status.PlanMode);
    Assert.Contains(AgentSessionViewModel.PlanModeApprovalMessage, sent);
  }

  [Fact]
  public async Task ExitPlanMode_WhenNotInPlanMode_DoesNothing()
  {
    PlanModeState state = new();
    List<bool> persisted = [];
    List<string> sent = [];
    AgentSessionViewModel vm = Build(state, persisted, sent);

    await vm.ExitPlanModeAsync();

    Assert.Empty(persisted);
    Assert.Empty(sent);
  }

  [Fact]
  public async Task SettledTurn_RefreshesThePlanModeReadout()
  {
    PlanModeState state = new();
    AgentSessionViewModel vm = Build(state, []);
    state.Enter();

    await vm.SubmitAsync("plan something");
    await vm.WaitForTurnAsync();

    Assert.Equal("plan · read-only", vm.Status.PlanMode);
  }

  [Fact]
  public async Task Approve_ExitsPersistsAndSubmitsApproval()
  {
    PlanModeState state = new();
    state.Enter();
    List<bool> persisted = [];
    List<string> sent = [];
    AgentSessionViewModel vm = Build(state, persisted, sent);

    await vm.SubmitAsync("/approve").ConfigureAwait(true);
    await vm.WaitForTurnAsync().ConfigureAwait(true);

    Assert.False(state.Enabled);
    Assert.Equal([false], persisted);
    Assert.Equal(string.Empty, vm.Status.PlanMode);
    Assert.Contains(AgentSessionViewModel.PlanModeApprovalMessage, sent);
  }

  [Fact]
  public async Task Approve_WhenNotInPlanMode_Refused()
  {
    PlanModeState state = new();
    List<bool> persisted = [];
    List<string> sent = [];
    AgentSessionViewModel vm = Build(state, persisted, sent);

    await vm.SubmitAsync("/approve").ConfigureAwait(true);
    await vm.WaitForTurnAsync().ConfigureAwait(true);

    Assert.Contains(vm.Transcript.Notices(),
        n => n.Contains("not in plan mode", StringComparison.Ordinal));
    Assert.Empty(persisted);
    Assert.Empty(sent);
  }

  [Fact]
  public async Task Approve_WithArguments_Refused()
  {
    PlanModeState state = new();
    state.Enter();
    List<bool> persisted = [];
    List<string> sent = [];
    AgentSessionViewModel vm = Build(state, persisted, sent);

    await vm.SubmitAsync("/approve now").ConfigureAwait(true);
    await vm.WaitForTurnAsync().ConfigureAwait(true);

    Assert.Contains(vm.Transcript.Notices(),
        n => n.Contains("takes no arguments", StringComparison.Ordinal));
    Assert.True(state.Enabled);
    Assert.Empty(persisted);
    Assert.Empty(sent);
  }

  [Fact]
  public async Task Approve_WithHostChannel_SendsExitBeforeTheApprovalTurn()
  {
    PlanModeState state = new();
    state.Enter();
    List<bool> persisted = [];
    FakeRootTurnChannel channel = new([], holdOpen: false);
    AgentSessionViewModel vm = Build(state, persisted, channel: channel);

    await vm.SubmitAsync("/approve").ConfigureAwait(true);
    await vm.WaitForTurnAsync().ConfigureAwait(true);

    Assert.Equal([false], channel.PlanModeRequests);
    RootTurnRequest request = Assert.IsType<RootTurnRequest>(channel.LastRequest);
    Assert.Equal(AgentSessionViewModel.PlanModeApprovalMessage, request.Input);
    Assert.False(request.PlanMode);
    Assert.False(state.Enabled);
    Assert.Equal(string.Empty, vm.Status.PlanMode);
  }

  [Fact]
  public async Task HostPlanModeEvent_ShowsReadOnlyInTheStatusBar()
  {
    PlanModeState state = new();
    FakeRootTurnChannel channel = new([], holdOpen: false);
    channel.Script.Add(new RootTurnEvent("turn", "plan-mode",
        RootTurnPlanModePayload.Serialize(true), 0));
    AgentSessionViewModel vm = Build(state, [], channel: channel);

    await vm.SubmitAsync("plan it").ConfigureAwait(true);
    await vm.WaitForTurnAsync().ConfigureAwait(true);

    Assert.True(state.Enabled);
    Assert.Equal("plan · read-only", vm.Status.PlanMode);
  }

  private static AgentSessionViewModel Build(PlanModeState state, List<bool> persisted,
      List<string>? sent = null, IRootTurnChannel? channel = null)
  {
    Task<Result<string>> Runner(SendMessageCommand command, CancellationToken ct,
        TurnCallbacks? callbacks, Action<string>? onTurnQueued)
    {
      _ = ct;
      _ = callbacks;
      onTurnQueued?.Invoke(command.Text);
      sent?.Add(command.Text);
      return Task.FromResult(Result.Success("done"));
    }

    return new AgentSessionViewModel(
        Runner,
        new RootSessionLifecycle(new TestFixtures.StubStore()),
        AgentId.NewId(),
        new Conversation(),
        modelId: "test/model",
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = @"C:\work\demo",
          RootTurnChannel = channel,
          PlanMode = state,
          PersistPlanMode = enabled =>
          {
            persisted.Add(enabled);
            return Task.CompletedTask;
          },
        });
  }
}
