namespace eThangAgent.AgentDomain.Tests;

/// <summary>The session's plan-mode flag: a new flag starts disabled, entering and exiting
///     each raise one change carrying the new value, repeating the value the flag already
///     holds raises nothing, and loading seeds the flag from a stored row by the same rule.</summary>
public class PlanModeStateTests
{
  [Fact]
  public void ANewState_IsDisabled()
  {
    PlanModeState state = new();

    Assert.False(state.Enabled);
  }

  [Fact]
  public void Entering_EnablesTheFlag_AndRaisesTheNewValue()
  {
    PlanModeState state = new();
    List<bool> changes = [];
    state.Changed += (_, e) => changes.Add(e.Enabled);

    state.Enter();

    Assert.True(state.Enabled);
    Assert.Equal([true], changes);
  }

  [Fact]
  public void EnteringWhileEnabled_IsANoOp()
  {
    PlanModeState state = new();
    state.Enter();
    List<bool> changes = [];
    state.Changed += (_, e) => changes.Add(e.Enabled);

    state.Enter();

    Assert.True(state.Enabled);
    Assert.Empty(changes);
  }

  [Fact]
  public void Exiting_DisablesTheFlag_AndRaisesTheNewValue()
  {
    PlanModeState state = new();
    state.Enter();
    List<bool> changes = [];
    state.Changed += (_, e) => changes.Add(e.Enabled);

    state.Exit();

    Assert.False(state.Enabled);
    Assert.Equal([false], changes);
  }

  [Fact]
  public void ExitingWhileDisabled_IsANoOp()
  {
    PlanModeState state = new();
    List<bool> changes = [];
    state.Changed += (_, e) => changes.Add(e.Enabled);

    state.Exit();

    Assert.False(state.Enabled);
    Assert.Empty(changes);
  }

  [Fact]
  public void LoadingAChangedValue_SeedsTheFlag_AndRaisesTheSeededValue()
  {
    PlanModeState state = new();
    List<bool> changes = [];
    state.Changed += (_, e) => changes.Add(e.Enabled);

    state.Load(true);

    Assert.True(state.Enabled);
    Assert.Equal([true], changes);
  }

  [Fact]
  public void LoadingTheValueTheFlagAlreadyHolds_RaisesNothing()
  {
    PlanModeState state = new();
    state.Enter();
    List<bool> changes = [];
    state.Changed += (_, e) => changes.Add(e.Enabled);

    state.Load(true);

    Assert.True(state.Enabled);
    Assert.Empty(changes);
  }

  [Fact]
  public void TheChange_NamesTheStateAsSender_AndCarriesTheNewValue()
  {
    PlanModeState state = new();
    object? sender = null;
    bool? carried = null;
    state.Changed += (s, e) =>
    {
      sender = s;
      carried = e.Enabled;
    };

    state.Enter();

    Assert.Same(state, sender);
    Assert.True(carried);
  }
}
