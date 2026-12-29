namespace eThangAgent.AgentDomain.Tests;

/// <summary>Input-shape failures with fresh arguments do not feed the cross-argument breaker:
///     the model is iterating on its arguments, not looping. Repeating the identical broken
///     call still escalates, and environmental failures keep the breaker unchanged.</summary>
public class ToolRepeatGuardInputShapeTests
{
  private const string BadArgs = "Error [InvalidParameterValue]: 'title' must be a non-empty string.";

  [Fact]
  public void VariedInputShapeFailures_NeverEscalate()
  {
    ToolRepeatGuard guard = new();

    for (int i = 0; i < 20; i++)
    {
      GuardOutcome outcome = guard.Observe("exec", "args-" + i, isError: true, BadArgs);
      Assert.False(outcome.Critical);
      Assert.False(outcome.EndTurn);
      Assert.Null(outcome.NudgeLine);
    }
  }

  [Fact]
  public void VariedExecParseFailures_NeverEscalate()
  {
    ToolRepeatGuard guard = new();

    for (int i = 0; i < 20; i++)
    {
      GuardOutcome outcome = guard.Observe("exec", "program-" + i, isError: true,
          "exec error [ExecParseError]: line 1, col 1: ; expected");
      Assert.False(outcome.Critical);
      Assert.False(outcome.EndTurn);
    }
  }

  [Fact]
  public void IdenticalInputShapeFailure_StillEscalates()
  {
    ToolRepeatGuard guard = new();
    GuardOutcome last = GuardOutcome.Quiet;

    for (int i = 0; i < ToolRepeatGuard.BreakerCriticalAt; i++)
    {
      last = guard.Observe("exec", "same-args", isError: true, BadArgs);
    }

    Assert.True(last.Critical);
  }

  [Fact]
  public void VariedEnvironmentalFailures_StillNudgeAtTheBreakerThreshold()
  {
    ToolRepeatGuard guard = new();

    for (int i = 0; i < ToolRepeatGuard.BreakerNudgeAt; i++)
    {
      GuardOutcome outcome = guard.Observe("exec", "args-" + i, isError: true,
          "Error [FileNotFound]: File not found: x.txt");
      if (i == ToolRepeatGuard.BreakerNudgeAt - 1)
      {
        Assert.NotNull(outcome.NudgeLine);
      }
    }
  }
}
