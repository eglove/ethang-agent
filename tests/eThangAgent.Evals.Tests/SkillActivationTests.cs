using eThangAgent.ConversationDomain;

namespace eThangAgent.Evals.Tests;

/// <summary>The skill names a session activated are read from the tool calls the model made,
///     in every form the harness accepts a skill_view call in. A call that names no skill
///     contributes nothing, and malformed arguments never throw.</summary>
public class SkillActivationTests
{
  private static Message Assistant(params ToolCall[] calls) =>
      new(Role.Assistant, string.Empty, DateTimeOffset.UtcNow, ToolCalls: calls);

  [Fact]
  public void ADirectSkillViewCall_ActivatesTheNamedSkill()
  {
    Message message = Assistant(new ToolCall("c1", "skill_view", SkillViewArguments("plan")));

    Assert.Equal(["plan"], SkillActivation.Extract([message]));
  }

  [Fact]
  public void AnExecProgram_InvokingSkillViewThroughToolsInvoke_ActivatesTheNamedSkill()
  {
    string program = "var body = Tools.Invoke(\"skill_view\", new { name = \"systematic-debugging\" });\nOutput(body);";
    Message message = Assistant(new ToolCall("c1", "exec", ExecArguments(program)));

    Assert.Equal(["systematic-debugging"], SkillActivation.Extract([message]));
  }

  [Fact]
  public void AnExecProgram_CallingTheSkillViewGlobal_WithAnObject_ActivatesTheNamedSkill()
  {
    Message message = Assistant(new ToolCall("c1", "exec", ExecArguments("var body = skill_view(new { name = \"writing-workflows\" });")));

    Assert.Equal(["writing-workflows"], SkillActivation.Extract([message]));
  }

  [Fact]
  public void AnExecProgram_CallingTheSkillViewGlobal_WithALiteral_ActivatesTheNamedSkill()
  {
    Message message = Assistant(new ToolCall("c1", "exec", ExecArguments("var body = skill_view(\"using-skills\");")));

    Assert.Equal(["using-skills"], SkillActivation.Extract([message]));
  }

  [Fact]
  public void AToolCallThatIsNotSkillView_ActivatesNothing()
  {
    Message message = Assistant(new ToolCall("c1", "exec", ExecArguments("Output(\"skill_view is not called here\");")));

    Assert.Empty(SkillActivation.Extract([message]));
  }

  [Fact]
  public void TheSameSkillActivatedTwice_IsNamedOnce()
  {
    Message first = Assistant(new ToolCall("c1", "skill_view", SkillViewArguments("plan")));
    Message second = Assistant(new ToolCall("c2", "skill_view", SkillViewArguments("PLAN")));

    Assert.Equal(["plan"], SkillActivation.Extract([first, second]));
  }

  [Fact]
  public void MalformedArguments_ActivateNothing_AndDoNotThrow()
  {
    Message message = Assistant(new ToolCall("c1", "skill_view", "not json at all"));

    Assert.Empty(SkillActivation.Extract([message]));
  }

  private static string ExecArguments(string program) =>
      System.Text.Json.JsonSerializer.Serialize(new { timeoutSeconds = 30, title = "t", program });

  private static string SkillViewArguments(string name) =>
      System.Text.Json.JsonSerializer.Serialize(new { timeoutSeconds = 30, name });
}
