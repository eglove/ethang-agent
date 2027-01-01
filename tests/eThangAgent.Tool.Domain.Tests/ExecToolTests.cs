using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Tool.Domain.Tests;

public class ExecToolTests
{
  private readonly ExecOptions _options = ExecOptions.Default;

  [Fact]
  public void Definition_IsExec_OneRequiredProgramParameter()
  {
    ExecTool tool = CreateTool();

    Assert.Equal("exec", tool.Definition.Name);
    Assert.Equal(["timeoutSeconds", "title", "program"],
        [.. tool.Definition.Parameters.Select(p => p.Name)]);
    Assert.Equal(ToolParameterType.Text,
        tool.Definition.Parameters.Single(p => p.Name == "program").Type);
  }

  [Fact]
  public void Definition_DescribesFormatContractVerbatim()
  {
    ExecTool tool = CreateTool();

    Assert.Contains("THIS IS THE ONLY TOOL", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("Tools.Search(", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("Tools.Describe(", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("WRITE THE ARGUMENTS AS THIS MARKDOWN TEMPLATE", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("title: <short imperative label", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("timeoutSeconds: <whole seconds, 1..3600>", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("```csharp", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("no JSON escaping", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("timeoutSeconds is the only execution budget", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("skill_view(\"exec-guide\")", tool.Definition.Description, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MalformedJsonArguments_ReturnsError_DoesNotCallEngine()
  {
    FakeExecEngine engine = new();
    ExecTool tool = CreateTool(engine);

    ToolResult result = await tool.ExecuteAsync(new RawToolInput("exec", "{\"title\":"), ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidJsonArguments]:", result.Content, StringComparison.Ordinal);
    Assert.Empty(engine.ValidateCalls);
  }

  [Fact]
  public async Task OversizedProgram_ReturnsExecProgramTooLarge_DoesNotValidate()
  {
    FakeExecEngine engine = new();
    ExecOptions options = new() { MaxProgramChars = 5 };
    ExecTool tool = CreateTool(engine, options);

    ToolResult result = await tool.ExecuteAsync(
            new RawToolInput("exec", /*lang=json,strict*/ "{\"timeoutSeconds\":120,\"title\":\"t\",\"program\":\"abcdef\"}"), ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Contains("exec error [ExecProgramTooLarge]:", result.Content, StringComparison.Ordinal);
    Assert.Empty(engine.ValidateCalls);
  }

  [Fact]
  public async Task Parse_Failure_On_Raw_String_Program_Includes_Hint()
  {
    FakeExecEngine engine = new();
    engine.ParseErrors.Add(new ExecParseError(2, 71, "Unterminated raw string literal."));
    ExecTool tool = CreateTool(engine);
    string json = System.Text.Json.JsonSerializer.Serialize(new
    {
      timeoutSeconds = 120,
      title = "t",
      program = "var s = \"\"\"broken",
    });

    ToolResult result = await tool.ExecuteAsync(
        new RawToolInput("exec", json), ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Contains("hint (line 1)", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ParseErrors_ShortCircuit_BeforeExecution()
  {
    FakeExecEngine engine = new();
    engine.ParseErrors.Add(new ExecParseError(1, 1, "syntax"));
    ExecTool tool = CreateTool(engine);

    ToolResult result = await tool.ExecuteAsync(
            new RawToolInput("exec", /*lang=json,strict*/ "{\"timeoutSeconds\":120,\"title\":\"t\",\"program\":\"if (x {\"}"), ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Contains("exec error [ExecParseError]:", result.Content, StringComparison.Ordinal);
    Assert.Empty(engine.ExecuteCalls);
  }

  [Fact]
  public async Task CompletedRun_FormatsAndRecordsActivity()
  {
    FakeExecEngine engine = new();
    RecordingActivitySink activity = new();
    ExecTool tool = CreateTool(engine, activity: activity);

    ToolResult result = await tool.ExecuteAsync(
            new RawToolInput("exec", /*lang=json,strict*/ "{\"timeoutSeconds\":120,\"title\":\"t\",\"program\":\"Write-Output 'hi'\"}"), ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsError);
    Assert.StartsWith("hi", result.Content, StringComparison.Ordinal);
    Assert.Contains("of 120s budget]", result.Content, StringComparison.Ordinal);
    ExecActivity record = Assert.Single(activity.Records);
    Assert.Equal(ExecRunStatus.Completed, record.Status);
    Assert.False(record.IsError);
    Assert.Equal(2, record.OutputChars);
  }

  [Fact]
  public async Task OversizedOutput_PassesThroughInFull()
  {
    FakeExecEngine engine = new()
    {
      Output = new string('x', 60 * 1024)
    };
    ExecTool tool = CreateTool(engine);

    ToolResult result = await tool.ExecuteAsync(
            new RawToolInput("exec", /*lang=json,strict*/ "{\"timeoutSeconds\":120,\"title\":\"t\",\"program\":\"x\"}"), ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsError);
    Assert.StartsWith(new string('x', 60 * 1024), result.Content, StringComparison.Ordinal);
    Assert.Contains("of 120s budget]", result.Content, StringComparison.Ordinal);
  }

  private ExecTool CreateTool(
      FakeExecEngine? engine = null,
      ExecOptions? options = null,
      IExecActivitySink? activity = null)
      => new(engine ?? new FakeExecEngine(), options ?? _options,
          activity ?? NullExecActivitySink.Instance);

  private sealed class FakeExecEngine : IExecEngine
  {
    public List<string> ValidateCalls { get; } = [];
    public List<string> ExecuteCalls { get; } = [];
    public List<ExecParseError> ParseErrors { get; } = [];
    public string Output { get; set; } = "hi";

    public Task<Result<IReadOnlyList<ExecParseError>>> ValidateAsync(ExecProgram program, CancellationToken ct = default)
    {
      ValidateCalls.Add(program.Text);
      return Task.FromResult(Result.Success<IReadOnlyList<ExecParseError>>([.. ParseErrors]));
    }

    public Task<ExecRunResult> ExecuteAsync(ExecProgram program, CancellationToken ct = default)
    {
      ExecuteCalls.Add(program.Text);
      return Task.FromResult(ExecRunResult.Completed(Output));
    }
  }

  private sealed class RecordingActivitySink : IExecActivitySink
  {
    public List<ExecActivity> Records { get; } = [];
    public Task RecordAsync(ExecActivity activity, CancellationToken ct = default)
    {
      Records.Add(activity);
      return Task.CompletedTask;
    }
  }
}
