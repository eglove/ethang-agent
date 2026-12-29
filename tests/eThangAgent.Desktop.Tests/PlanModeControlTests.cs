using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;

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

  private static AgentSessionViewModel Build(PlanModeState state, List<bool> persisted,
      List<string>? sent = null)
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
          PlanMode = state,
          PersistPlanMode = enabled =>
          {
            persisted.Add(enabled);
            return Task.CompletedTask;
          },
        });
  }
}
