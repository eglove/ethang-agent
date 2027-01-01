using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Tool.Domain.Tests;

/// <summary>The exec arguments template: the model writes the call literally as markdown —
///     '---' front matter carrying title and timeoutSeconds, then one fenced code block holding
///     the program verbatim — and the harness converts it to the JSON arguments object.</summary>
public class ExecCallTemplateTests
{
  private const string ProgramText = "var r = Shell(\"dotnet\", \"test\");\nreturn Tail(r.Stdout, 2000);";

  private static string Template(string title, int timeoutSeconds, string program, string fence = "```")
      => "---\ntitle: " + title + "\ntimeoutSeconds: " + timeoutSeconds + "\n---\n\n" + fence + "csharp\n" + program + "\n" + fence;

  private static ExecTool CreateTool(IExecEngine? engine = null)
      => new(engine ?? new StubEngine(), ExecOptions.Default, NullExecActivitySink.Instance);

  [Fact]
  public void Parse_ValidTemplate_YieldsPartsVerbatim()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(Template("count failing tests", 90, ProgramText));

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal("count failing tests", parsed.Value.Title);
    Assert.Equal(90, parsed.Value.TimeoutSeconds);
    Assert.Equal(ProgramText, parsed.Value.Program);
  }

  [Fact]
  public void Parse_ProgramWithQuotesBackslashesTabsAndRawStrings_IsPreservedVerbatim()
  {
    string quote = new('"', 3);
    string program = "var q3 = " + quote + ";\n\tvar p = @\"C:\\proj\\x\";\nreturn q3 + p;";

    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(Template("quoting", 30, program));

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(program, parsed.Value.Program);
  }

  [Fact]
  public void Parse_ProgramContainingTripleBackticks_WithLongerFence_IsPreserved()
  {
    string quote = new('"', 3);
    string program = "var md = " + quote + "\n```csharp\nreturn 1;\n```\n" + quote + ";\nreturn md;";

    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(Template("nested fence", 30, program, "````"));

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(program, parsed.Value.Program);
  }

  [Fact]
  public void Parse_TildeFence_IsAccepted()
  {
    string template = "---\ntitle: tilde\ntimeoutSeconds: 30\n---\n\n~~~\nreturn 1;\n~~~";

    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(template);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal("return 1;", parsed.Value.Program);
  }

  [Fact]
  public void Parse_BareFenceWithoutInfoString_IsAccepted()
  {
    string template = "---\ntitle: bare\ntimeoutSeconds: 30\n---\n\n```\nreturn 1;\n```";

    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(template);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal("return 1;", parsed.Value.Program);
  }

  [Fact]
  public void Parse_CrLfTemplate_YieldsLfProgram()
  {
    string template = "---\r\ntitle: crlf\r\ntimeoutSeconds: 30\r\n---\r\n\r\n```csharp\r\nreturn 1;\r\n```\r\n";

    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(template);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal("return 1;", parsed.Value.Program);
  }

  [Fact]
  public void Parse_TitleWithColonAndQuotes_TakenLiterally()
  {
    string template = "---\ntitle: run: \"quoted\" label\ntimeoutSeconds: 30\n---\n\n```\nreturn 1;\n```";

    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(template);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal("run: \"quoted\" label", parsed.Value.Title);
  }

  [Fact]
  public void Parse_ProgramWithBlankLinesAndTabs_PreservedExactly()
  {
    string program = "var a = 1;\n\n\treturn a;\n";
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(Template("spacing", 30, program));

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(program, parsed.Value.Program);
  }

  [Theory]
  [InlineData("return 1;")]
  [InlineData("---\ntitle: t\ntimeoutSeconds: 30\nreturn 1;")]
  [InlineData("just some words")]
  public void Parse_WithoutTemplateShape_IsRejected_InvalidArgumentsTemplate(string raw)
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(raw);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
    Assert.Contains("title:", parsed.Error.Message, StringComparison.Ordinal);
    Assert.Contains("timeoutSeconds:", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_UnclosedFrontMatter_IsRejected()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse("---\ntitle: t");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
    Assert.Contains("not closed", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_BlankLineInsideFrontMatter_IsRejected()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\n\ntimeoutSeconds: 30\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
    Assert.Contains("blank line", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_FrontMatterLineWithoutColon_IsRejected()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeoutSeconds 30\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
  }

  [Fact]
  public void Parse_UnknownFrontMatterKey_IsRejected_UnknownParameter()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeout: 30\ntimeoutSeconds: 30\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("UnknownParameter", parsed.Error.Code);
    Assert.Contains("timeout", parsed.Error.Message, StringComparison.Ordinal);
    Assert.Contains("timeoutSeconds", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_DuplicateFrontMatterKey_IsRejected()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: a\ntitle: b\ntimeoutSeconds: 30\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
    Assert.Contains("title", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_MissingTitle_IsRejected_MissingParameter()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntimeoutSeconds: 30\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("MissingParameter", parsed.Error.Code);
    Assert.Contains("title", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_BlankTitle_IsRejected_InvalidParameterValue()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle:    \ntimeoutSeconds: 30\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidParameterValue", parsed.Error.Code);
    Assert.Contains("title", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_MissingTimeoutSeconds_IsRejected_MissingParameter()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("MissingParameter", parsed.Error.Code);
    Assert.Contains("timeoutSeconds", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData("30s")]
  [InlineData("1.5")]
  [InlineData("")]
  [InlineData("-5")]
  public void Parse_NonIntegerTimeout_IsRejected_InvalidParameterType(string value)
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeoutSeconds: " + value + "\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidParameterType", parsed.Error.Code);
    Assert.Contains("timeoutSeconds", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(3601)]
  [InlineData(999999999999)]
  public void Parse_OutOfRangeTimeout_IsRejected_InvalidParameterValue(long seconds)
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeoutSeconds: " + seconds + "\n---\n\n```\nreturn 1;\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidParameterValue", parsed.Error.Code);
    Assert.Contains("timeoutSeconds", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_MissingCodeFence_IsRejected_InvalidArgumentsTemplate()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeoutSeconds: 30\n---\n");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
    Assert.Contains("fence", parsed.Error.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void Parse_IndentedFence_IsRejected()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeoutSeconds: 30\n---\n\n  ```\nreturn 1;\n  ```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
  }

  [Fact]
  public void Parse_UnclosedFence_IsRejected_WithLongerFenceHint()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeoutSeconds: 30\n---\n\n```csharp\nreturn 1;");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
    Assert.Contains("fence", parsed.Error.Message, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("longer", parsed.Error.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void Parse_TrailingContentAfterClosingFence_IsRejected()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeoutSeconds: 30\n---\n\n```\nreturn 1;\n```\nstray words");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
    Assert.Contains("after the closing", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Parse_EmptyFence_IsRejected_InvalidParameterValue()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(
        "---\ntitle: t\ntimeoutSeconds: 30\n---\n\n```\n```");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidParameterValue", parsed.Error.Code);
    Assert.Contains("program", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void ToJson_RoundTripsThroughJson()
  {
    Result<ExecCallTemplate> parsed = ExecCallTemplate.Parse(Template("count failing tests", 90, ProgramText));
    Assert.True(parsed.IsSuccess, parsed.Error?.Message);

    using JsonDocument doc = JsonDocument.Parse(parsed.Value.ToJson());
    JsonElement root = doc.RootElement;

    Assert.Equal("count failing tests", root.GetProperty("title").GetString());
    Assert.Equal(90, root.GetProperty("timeoutSeconds").GetInt32());
    Assert.Equal(ProgramText, root.GetProperty("program").GetString());
  }

  [Fact]
  public void ExecToolInput_AcceptsTemplate()
  {
    Result<ExecToolInput> parsed = ExecToolInput.Create(Template("count failing tests", 90, ProgramText));

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal("count failing tests", parsed.Value.Title);
    Assert.Equal(ProgramText, parsed.Value.Program);
  }

  [Fact]
  public void ExecToolInput_MalformedTemplate_ReturnsTheTypedTemplateError()
  {
    Result<ExecToolInput> parsed = ExecToolInput.Create(
        "---\ntitle: t\ntimeoutSeconds: 30\n---\n\n```csharp\nreturn 1;");

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidArgumentsTemplate", parsed.Error.Code);
  }

  [Fact]
  public void ExecTool_DeclaresTheArgumentsTemplateSeam()
      => Assert.True(CreateTool() is IToolCallArgumentsTemplate);

  [Fact]
  public void NormalizeArguments_Template_ReturnsCanonicalJson()
  {
    ExecTool tool = CreateTool();

    string normalized = tool.NormalizeArguments(Template("count failing tests", 90, ProgramText));

    using JsonDocument doc = JsonDocument.Parse(normalized);
    Assert.Equal("count failing tests", doc.RootElement.GetProperty("title").GetString());
    Assert.Equal(90, doc.RootElement.GetProperty("timeoutSeconds").GetInt32());
    Assert.Equal(ProgramText, doc.RootElement.GetProperty("program").GetString());
  }

  [Fact]
  public void NormalizeArguments_JsonObject_ReturnsUnchanged()
  {
    const string json = /*lang=json,strict*/ "{\"timeoutSeconds\":30,\"title\":\"t\",\"program\":\"return 1;\"}";

    Assert.Equal(json, CreateTool().NormalizeArguments(json));
  }

  [Theory]
  [InlineData("not json")]
  [InlineData("[]")]
  [InlineData("---\ntitle: t\ntimeoutSeconds: 30\n---\n")]
  public void NormalizeArguments_UnusableText_ReturnsUnchanged(string raw)
      => Assert.Equal(raw, CreateTool().NormalizeArguments(raw));

  [Fact]
  public void CallIdentity_Template_YieldsTheProgram()
  {
    string template = Template("t", 30, "return 42;");

    Assert.Equal("return 42;", ExecTool.CallIdentity(template));
  }

  [Fact]
  public void CallIdentity_TemplateAndJsonOfSameProgram_AreIdentical()
  {
    string template = Template("template title", 30, "return 42;");
    string json = JsonSerializer.Serialize(new
    {
      timeoutSeconds = 120,
      title = "json title",
      program = "return 42;",
    });

    string? fromTemplate = ExecTool.CallIdentity(template);
    string? fromJson = ExecTool.CallIdentity(json);

    Assert.NotNull(fromTemplate);
    Assert.Equal(fromJson, fromTemplate);
  }

  [Fact]
  public async Task ExecuteAsync_TemplateArguments_RunsTheProgramWithTheStatedBudget()
  {
    CapturingEngine engine = new();
    ExecTool tool = CreateTool(engine);

    ToolResult result = await tool.ExecuteAsync(
        new RawToolInput("exec", Template("count failing tests", 90, ProgramText)),
        ct: TestContext.Current.CancellationToken);

    Assert.False(result.IsError, result.Content);
    Assert.Equal("count failing tests", result.Title);
    Assert.NotNull(engine.Seen);
    Assert.Equal(ProgramText, engine.Seen.Text);
    Assert.Equal(TimeSpan.FromSeconds(90), engine.Seen.Budget);
  }

  [Fact]
  public async Task ExecuteAsync_MalformedTemplate_ReportsTheTypedError()
  {
    ExecTool tool = CreateTool();

    ToolResult result = await tool.ExecuteAsync(
        new RawToolInput("exec", "not a template"),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidArgumentsTemplate]:", result.Content, StringComparison.Ordinal);
  }

  private sealed class StubEngine : IExecEngine
  {
    public Task<Result<IReadOnlyList<ExecParseError>>> ValidateAsync(ExecProgram program, CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<ExecParseError>>([]));

    public Task<ExecRunResult> ExecuteAsync(ExecProgram program, CancellationToken ct = default)
        => Task.FromResult(ExecRunResult.Completed("ok"));
  }

  private sealed class CapturingEngine : IExecEngine
  {
    public ExecProgram? Seen { get; private set; }

    public Task<Result<IReadOnlyList<ExecParseError>>> ValidateAsync(ExecProgram program, CancellationToken ct = default)
    {
      Seen = program;
      return Task.FromResult(Result.Success<IReadOnlyList<ExecParseError>>([]));
    }

    public Task<ExecRunResult> ExecuteAsync(ExecProgram program, CancellationToken ct = default)
      => Task.FromResult(ExecRunResult.Completed("ok"));
  }
}
