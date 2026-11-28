using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

public class ContextEditToolTests
{
  private sealed class FakeContextService : IConversationContextService
  {
    public string Listed { get; set; } = "[context: no trimmable tool results]";
    public string CalledList { get; set; } = "List";
    public Result<string> RemoveResult { get; set; } = Result.Success("[context: shrank 2 message(s): removed last 2.]");
    public Result<string> ShortenResult { get; set; } = Result.Success("[context: shrank 1 message(s): message 1 shortened.]");
    public List<string> TrimCalls { get; } = [];

    public string List() => Listed;

    public string ListTrimmable() => CalledList == "ListTrimmable" ? "ListTrimmable" : Listed;

    public Result<string> Remove(string selection) => RemoveResult;

    public Result<string> Shorten(string selection, string text) => ShortenResult;

    public Result<string> TrimToolResults(string selection)
    {
      TrimCalls.Add(selection);
      return Result.Success("[context: shrank 1 message(s): trimmed r1.]");
    }
  }


  private static RawToolInput Input(string json) => new("context_edit", json);

  [Fact]
  public void Definition_ExposesThreeActions_RequiresOnlyTimeout()
  {
    ContextEditTool tool = new(new FakeContextService());
    Assert.Equal("context_edit", tool.Definition.Name);
    Assert.Equal(["timeoutSeconds", "action"], tool.Definition.RequiredParameters);
    Assert.Equal(4, tool.Definition.Parameters.Count);
  }

  [Fact]
  public async Task List_ReturnsVerbatimRender()
  {
    FakeContextService service = new();
    ContextEditTool tool = new(service);
    ToolResult result = await tool.ExecuteAsync(Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "List" }"""), TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Equal("[context: no trimmable tool results]", result.Content);
  }

  [Fact]
  public async Task Remove_PassesSelection_ReturnsSentinelVerbatim()
  {
    FakeContextService service = new();
    ContextEditTool tool = new(service);
    ToolResult result = await tool.ExecuteAsync(Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Remove", "selection": "last 2" }"""), TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Contains("[context: shrank 2 message(s)", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Shorten_PassesSelectionAndText()
  {
    FakeContextService service = new();
    ContextEditTool tool = new(service);
    ToolResult result = await tool.ExecuteAsync(Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Shorten", "selection": "4", "text": "condensed" }"""), TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Equal("[context: shrank 1 message(s): message 1 shortened.]", result.Content);
  }

  [Fact]
  public async Task ServiceFailure_SurfacesAsErrorResult_Verbatim()
  {
    FakeContextService service = new()
    {
      RemoveResult = Result.Failure<string>(new DomainError("UnansweredToolCall", "Assistant tool call c1 at position 2 has no later tool result.")),
    };
    ContextEditTool tool = new(service);
    ToolResult result = await tool.ExecuteAsync(Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Remove", "selection": "3" }"""), TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.Equal("Error [UnansweredToolCall]: Assistant tool call c1 at position 2 has no later tool result.", result.Content);
  }

  [Fact]
  public async Task MissingAction_Fails_MissingParameter()
  {
    ContextEditTool tool = new(new FakeContextService());
    ToolResult result = await tool.ExecuteAsync(Input(/*lang=json,strict*/"""{"timeoutSeconds":5}"""), TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.StartsWith("Error [MissingParameter]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownAction_Fails_InvalidParameterValue()
  {
    ContextEditTool tool = new(new FakeContextService());
    ToolResult result = await tool.ExecuteAsync(Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Nuke" }"""), TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidParameterValue]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RemoveWithoutSelection_Fails_MissingParameter()
  {
    ContextEditTool tool = new(new FakeContextService());
    ToolResult result = await tool.ExecuteAsync(Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Remove" }"""), TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.StartsWith("Error [MissingParameter]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ShortenWithoutText_Fails_MissingParameter()
  {
    ContextEditTool tool = new(new FakeContextService());
    ToolResult result = await tool.ExecuteAsync(Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Shorten", "selection": "1" }"""), TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.StartsWith("Error [MissingParameter]", result.Content, StringComparison.Ordinal);
  }


  [Fact]
  public void Definition_ExposesFourActions_RequiresOnlyTimeoutAndAction()
  {
    // Trim's selection is optional (omitted means every trimmable result outside the
    // recent tail), so 'selection' must NOT be declared required.
    ContextEditTool tool = new(new FakeContextService());
    Assert.Equal(["timeoutSeconds", "action"], tool.Definition.RequiredParameters);
    Assert.Equal(4, tool.Definition.Parameters.Count);
    Assert.Contains("Trim", tool.Definition.Description, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Trim_PassesSelectionToService()
  {
    FakeContextService service = new();
    ContextEditTool tool = new(service);
    ToolResult result = await tool.ExecuteAsync(
        Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Trim", "selection": "r3,r7" }"""),
        TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Equal(["r3,r7"], service.TrimCalls);
  }

  [Fact]
  public async Task Trim_WithoutSelection_PassesEmptyString_SoTheDefaultApplies()
  {
    FakeContextService service = new();
    ContextEditTool tool = new(service);
    ToolResult result = await tool.ExecuteAsync(
        Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Trim" }"""),
        TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    string selection = Assert.Single(service.TrimCalls);
    Assert.True(string.IsNullOrEmpty(selection),
        "the omitted selection must reach the service as empty so the default applies");
  }

  [Fact]
  public async Task Trim_RejectsText_InvalidParameterValue()
  {
    ContextEditTool tool = new(new FakeContextService());
    ToolResult result = await tool.ExecuteAsync(
        Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "Trim", "text": "excerpt" }"""),
        TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidParameterValue]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ActionNames_AreCaseInsensitive()
  {
    FakeContextService service = new();
    ContextEditTool tool = new(service);
    ToolResult lowered = await tool.ExecuteAsync(
        Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "trim", "selection": "r1" }"""),
        TestContext.Current.CancellationToken);
    Assert.False(lowered.IsError);
    Assert.Equal(["r1"], service.TrimCalls);
  }

  [Fact]
  public async Task List_RendersTheTrimmableListing_NotEveryMessage()
  {
    FakeContextService service = new() { CalledList = "ListTrimmable" };
    ContextEditTool tool = new(service);
    ToolResult result = await tool.ExecuteAsync(
        Input(/*lang=json,strict*/"""{"timeoutSeconds":5, "action": "List" }"""),
        TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Contains("ListTrimmable", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public void Definition_Documents_AboveNAndAll_AsTrimSelections()
  {
    // A selection form the description does not name is a form the model will never
    // use, and the description is the contract.
    ContextEditTool tool = new(new FakeContextService());
    string description = tool.Definition.Description;
    Assert.Contains("'above N'", description, StringComparison.Ordinal);
    Assert.Contains("'all'", description, StringComparison.Ordinal);
    Assert.Contains("'above 0' and 'all' select the same results", description, StringComparison.Ordinal);
    Assert.Contains("At most 40 rows", description, StringComparison.Ordinal);
    Assert.Contains("the size range among them", description, StringComparison.Ordinal);
    ToolParameter selection = Assert.Single(tool.Definition.Parameters, p => p.Name == "selection");
    Assert.Contains("'above N'", selection.Description, StringComparison.Ordinal);
    Assert.Contains("'all'", selection.Description, StringComparison.Ordinal);
  }

  [Fact]
  public void Definition_Carries_Milestone_Timing_Guidance()
  {
    ContextEditTool tool = new(new FakeContextService());
    // Grand-plan follow-up (arXiv 2606.23525, SelfCompact): the model must know
    // WHEN to shrink - at closed sub-tasks, never mid-exploration - and what a
    // good shrink preserves.
    Assert.Contains("milestone", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("mid-exploration", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("concrete identifiers", tool.Definition.Description, StringComparison.Ordinal);
  }
}
