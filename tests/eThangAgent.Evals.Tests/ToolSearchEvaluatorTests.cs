using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace eThangAgent.Evals.Tests;

/// <summary>The deterministic tool-search metric: true when the session invoked an expected
///     action, searched first when the prompt requires it, and did not fail; never true for a
///     failed session or a scenario with no expectation.</summary>
public class ToolSearchEvaluatorTests
{
  private const string Metric = ToolSearchEvaluator.MetricName;

  private static ChatResponse Response(params string[] programs)
  {
    ChatMessage message = new(ChatRole.Assistant, string.Empty);
    for (int i = 0; i < programs.Length; i++)
    {
      message.Contents.Add(new FunctionCallContent($"exec:{i}", "exec",
          new Dictionary<string, object?> { ["program"] = programs[i] }));
    }

    return new ChatResponse(message);
  }

  private static async Task<bool?> ScoreAsync(ToolSearchContext expectation, ChatResponse response)
  {
    ToolSearchEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
        [new ChatMessage(ChatRole.User, "prompt")], response, additionalContext: [expectation],
        cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
    return result.Get<BooleanMetric>(Metric).Value;
  }

  private static ToolSearchContext Context(string[] expected, bool requireSearch, string? error = null) =>
      new(expected, requireSearch, [], false, error);

  [Fact]
  public async Task ExpectedAction_AfterASearchCall_IsTrue()
  {
    bool? score = await ScoreAsync(Context(["web_search"], requireSearch: true),
        Response("var found = Tools.Search(\"web search\"); return Tools.Invoke(\"web_search\", new { query = \"sqlite\" });"));

    Assert.True(score);
  }

  [Fact]
  public async Task ExpectedAction_WithoutTheRequiredSearch_IsFalse()
  {
    bool? score = await ScoreAsync(Context(["web_search"], requireSearch: true),
        Response("return Tools.web_search(new { query = \"sqlite\" });"));

    Assert.False(score);
  }

  [Fact]
  public async Task ExpectedAction_WithoutSearch_WhenNotRequired_IsTrue()
  {
    bool? score = await ScoreAsync(Context(["read"], requireSearch: false),
        Response("return Tools.read(new { path = \"README.md\" });"));

    Assert.True(score);
  }

  [Fact]
  public async Task WrongAction_EvenWithASearchCall_IsFalse()
  {
    bool? score = await ScoreAsync(Context(["web_search"], requireSearch: true),
        Response("Output(Tools.Search(\"web search\")); return Tools.web_fetch(new { url = \"https://example.com\" });"));

    Assert.False(score);
  }

  [Fact]
  public async Task OneOfSeveralExpectedActions_IsTrue()
  {
    bool? score = await ScoreAsync(Context(["grep", "find_files"], requireSearch: false),
        Response("return Tools.find_files(new { pattern = \"*.ts\" });"));

    Assert.True(score);
  }

  [Fact]
  public async Task AFailedSession_IsFalse_WhateverThePrograms()
  {
    bool? score = await ScoreAsync(Context(["web_search"], requireSearch: true, error: "provider exploded"),
        Response("Output(Tools.Search(\"web search\")); return Tools.web_search(new { query = \"x\" });"));

    Assert.False(score);
  }

  [Fact]
  public async Task NoExpectation_IsInconclusive()
  {
    ToolSearchEvaluator evaluator = new();
    EvaluationResult result = await evaluator.EvaluateAsync(
        [new ChatMessage(ChatRole.User, "prompt")], Response(), cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Null(result.Get<BooleanMetric>(Metric).Value);
  }
}
