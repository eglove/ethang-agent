using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace eThangAgent.Evals.Tests;

/// <summary>The deterministic metric: true when an expected skill activated, or when the
///     prompt expects none and nothing activated; never true for a session that failed or a
///     scenario with no expectation.</summary>
public class SkillActivationEvaluatorTests
{
  private const string Metric = SkillActivationEvaluator.MetricName;

  private static ChatResponse Response(params string[] skills)
  {
    ChatMessage message = new(ChatRole.Assistant, string.Empty);
    foreach (string skill in skills)
    {
      message.Contents.Add(new FunctionCallContent($"call:{skill}", "skill_view", new Dictionary<string, object?> { ["name"] = skill }));
    }

    return new ChatResponse(message);
  }

  private static async Task<bool?> ScoreAsync(SkillActivationContext expectation, ChatResponse response)
  {
    SkillActivationEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
        [new ChatMessage(ChatRole.User, "prompt")], response, additionalContext: [expectation],
        cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
    return result.Get<BooleanMetric>(Metric).Value;
  }

  [Fact]
  public async Task AnExpectedSkillActivated_IsTrue()
  {
    bool? score = await ScoreAsync(new SkillActivationContext(["plan"], expectNone: false, error: null), Response("plan"));

    Assert.True(score);
  }

  [Fact]
  public async Task OneOfSeveralExpectedSkills_IsTrue()
  {
    bool? score = await ScoreAsync(new SkillActivationContext(["plan", "writing-workflows"], expectNone: false, error: null), Response("writing-workflows"));

    Assert.True(score);
  }

  [Fact]
  public async Task AnExtraUnrelatedSkillBesideTheExpectedOne_IsStillTrue()
  {
    bool? score = await ScoreAsync(
        new SkillActivationContext(["plan"], expectNone: false, error: null), Response("using-skills", "plan"));

    Assert.True(score);
  }

  [Fact]
  public async Task NoExpectedSkillActivated_IsFalse()
  {
    bool? score = await ScoreAsync(new SkillActivationContext(["plan"], expectNone: false, error: null), Response("using-skills"));

    Assert.False(score);
  }

  [Fact]
  public async Task AnAbstentionPrompt_WithNothingActivated_IsTrue()
  {
    bool? score = await ScoreAsync(new SkillActivationContext([], expectNone: true, error: null), Response());

    Assert.True(score);
  }

  [Fact]
  public async Task AnAbstentionPrompt_WithASkillActivated_IsFalse()
  {
    bool? score = await ScoreAsync(new SkillActivationContext([], expectNone: true, error: null), Response("plan"));

    Assert.False(score);
  }

  [Fact]
  public async Task AFailedSession_IsNeverTrue_EvenOnAnAbstentionPrompt()
  {
    bool? score = await ScoreAsync(new SkillActivationContext([], expectNone: true, error: "budget exhausted"), Response());

    Assert.False(score);
  }

  [Fact]
  public async Task AScenarioWithNoExpectation_IsUnscored()
  {
    SkillActivationEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
        [new ChatMessage(ChatRole.User, "prompt")], Response("plan"),
        cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Null(result.Get<BooleanMetric>(Metric).Value);
  }
}
