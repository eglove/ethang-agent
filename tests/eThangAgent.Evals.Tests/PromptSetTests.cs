namespace eThangAgent.Evals.Tests;

/// <summary>The prompt set and the run's scoping: an id the set does not carry is refused
///     rather than ignored, and a selection keeps the file's order.</summary>
public class PromptSetTests
{
  private static readonly string Json = System.Text.Json.JsonSerializer.Serialize(new object[]
  {
    new { id = "A", prompt = "first", expected = new[] { "plan" }, expectNone = false },
    new { id = "B", prompt = "second", expected = Array.Empty<string>(), expectNone = true },
    new { id = "C", prompt = "third", expected = new[] { "writing-workflows" }, expectNone = false },
  });

  [Fact]
  public void Parse_ReadsEveryEntry()
  {
    List<EvalPrompt> prompts = PromptSet.Parse(Json);

    Assert.Equal(["A", "B", "C"], prompts.Select(prompt => prompt.Id));
    Assert.True(prompts[1].ExpectNone);
    Assert.Equal(["plan"], prompts[0].Expected);
  }

  [Fact]
  public void AnEmptySelection_SelectsEveryPromptInFileOrder()
  {
    List<EvalPrompt> prompts = PromptSet.Parse(Json);

    Assert.True(PromptSet.TrySelect(prompts, [], out List<EvalPrompt> selected, out string? error));
    Assert.Null(error);
    Assert.Equal(["A", "B", "C"], selected.Select(prompt => prompt.Id));
  }

  [Fact]
  public void ANamedSelection_SelectsThosePromptsInFileOrder()
  {
    List<EvalPrompt> prompts = PromptSet.Parse(Json);

    Assert.True(PromptSet.TrySelect(prompts, ["C", "A"], out List<EvalPrompt> selected, out _));
    Assert.Equal(["A", "C"], selected.Select(prompt => prompt.Id));
  }

  [Fact]
  public void AnUnknownId_IsRefusedByName()
  {
    List<EvalPrompt> prompts = PromptSet.Parse(Json);

    Assert.False(PromptSet.TrySelect(prompts, ["A", "ZZ"], out List<EvalPrompt> selected, out string? error));
    Assert.Empty(selected);
    Assert.Contains("ZZ", error, StringComparison.Ordinal);
  }
}
