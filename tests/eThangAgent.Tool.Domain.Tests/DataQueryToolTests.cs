using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

public class DataQueryToolTests
{
  private const string Root = @"C:\ws";

  private static JsonElement Doc(string json)
  {
    using JsonDocument doc = JsonDocument.Parse(json);
    return doc.RootElement.Clone();
  }

  private static (DataQueryTool Tool, FakeStructuredDataAccess Fake) Make(
      Result<JsonElement>? parse = null, Result<string>? render = null)
  {
    FakeStructuredDataAccess fake = new()
    {
      ParseOutcome = parse ?? Result.Success(Doc(/*lang=json,strict*/ "{\"a\":1}")),
      RenderOutcome = render ?? Result.Success("rendered"),
    };
    return (new DataQueryTool(new WorkspacePathResolver(Root), fake), fake);
  }

  private static Task<ToolResult> Call(DataQueryTool tool, string args) =>
      tool.ExecuteAsync(new RawToolInput("data_query", args), ct: TestContext.Current.CancellationToken);

  [Fact]
  public async Task MissingPath_ReturnsError()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"validate\"}");
    Assert.True(result.IsError);
    Assert.Contains("path", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MissingAction_ReturnsError()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.json\"}");
    Assert.True(result.IsError);
    Assert.Contains("action", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownAction_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.json\",\"action\":\"delete\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidParameterValue]", result.Content, StringComparison.Ordinal);
    Assert.Contains("delete", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task QueryActionWithoutQuery_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.json\",\"action\":\"query\"}");
    Assert.True(result.IsError);
    Assert.Contains("query", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownParameter_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.json\",\"action\":\"validate\",\"verbose\":true}");
    Assert.True(result.IsError);
    Assert.Contains("Unknown parameter", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task PathOutsideWorkspace_Rejected_AccessNeverCalled()
  {
    (DataQueryTool tool, FakeStructuredDataAccess fake) = Make();
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"C:\\\\elsewhere\\\\a.json\",\"action\":\"validate\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [PathOutsideWorkspace]", result.Content, StringComparison.Ordinal);
    Assert.Null(fake.ParsedPath);
  }

  [Fact]
  public async Task Validate_ValidDocument_ReportsValid()
  {
    (DataQueryTool tool, FakeStructuredDataAccess fake) = Make();
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"data/a.json\",\"action\":\"validate\"}");
    Assert.False(result.IsError);
    Assert.Equal("[data_query C:\\ws\\data\\a.json json validate]\nvalid", result.Content);
    Assert.Equal(StructuredDataFormat.Json, fake.ParsedFormat);
  }

  [Fact]
  public async Task Validate_InvalidDocument_SurfacesError()
  {
    (DataQueryTool tool, _) = Make(parse: Result.Failure<JsonElement>(new DomainError("InvalidData", "Invalid JSON: bad")));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"data/a.json\",\"action\":\"validate\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidData]: Invalid JSON: bad", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Query_Found_ReturnsRenderedValue()
  {
    (DataQueryTool tool, FakeStructuredDataAccess fake) = Make(
        parse: Result.Success(Doc(/*lang=json,strict*/ "{\"scripts\":{\"build\":\"tsc\"}}")),
        render: Result.Success("\"tsc\""));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"package.json\",\"action\":\"query\",\"query\":\"scripts.build\"}");
    Assert.False(result.IsError);
    Assert.Equal("[data_query C:\\ws\\package.json json query]\n\"tsc\"", result.Content);
    Assert.True(fake.RenderedDocument.HasValue);
  }

  [Fact]
  public async Task Query_NotFound_SurfacesQueryNotFound()
  {
    (DataQueryTool tool, _) = Make(parse: Result.Success(Doc(/*lang=json,strict*/ "{\"scripts\":{}}")));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"package.json\",\"action\":\"query\",\"query\":\"scripts.missing\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [QueryNotFound]", result.Content, StringComparison.Ordinal);
    Assert.Contains("missing", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Format_RendersFormattedText()
  {
    (DataQueryTool tool, FakeStructuredDataAccess fake) = Make(render: Result.Success(/*lang=json,strict*/ "{\n  \"a\": 1\n}"));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"a.json\",\"action\":\"format\"}");
    Assert.False(result.IsError);
    Assert.Equal("[data_query C:\\ws\\a.json json format]\n{\n  \"a\": 1\n}", result.Content);
    Assert.Equal(StructuredDataFormat.Json, fake.RenderedFormat);
  }

  [Fact]
  public async Task YamlExtension_SelectsYamlFormat()
  {
    (DataQueryTool tool, FakeStructuredDataAccess fake) = Make();
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"config.yml\",\"action\":\"validate\"}");
    Assert.False(result.IsError);
    Assert.Equal(StructuredDataFormat.Yaml, fake.ParsedFormat);
  }

  [Fact]
  public async Task UnknownExtensionWithoutFormat_Rejected()
  {
    (DataQueryTool tool, FakeStructuredDataAccess fake) = Make();
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"data.txt\",\"action\":\"validate\"}");
    Assert.True(result.IsError);
    Assert.Contains("format", result.Content, StringComparison.Ordinal);
    Assert.Null(fake.ParsedPath);
  }

  [Fact]
  public async Task ExplicitFormatOverridesExtension()
  {
    (DataQueryTool tool, FakeStructuredDataAccess fake) = Make();
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"path\":\"data.txt\",\"action\":\"validate\",\"format\":\"json\"}");
    Assert.False(result.IsError);
    Assert.Equal(StructuredDataFormat.Json, fake.ParsedFormat);
  }

  private sealed class FakeStructuredDataAccess : IStructuredDataAccess
  {
    public Result<JsonElement> ParseOutcome { get; set; } =
        Result.Success(Doc("{}"));

    public Result<string> RenderOutcome { get; set; } = Result.Success("rendered");

    public string? ParsedPath { get; private set; }

    public StructuredDataFormat? ParsedFormat { get; private set; }

    public JsonElement? RenderedDocument { get; private set; }

    public StructuredDataFormat? RenderedFormat { get; private set; }

    public Task<Result<JsonElement>> ParseAsync(string path, StructuredDataFormat format, CancellationToken ct = default)
    {
      ParsedPath = path;
      ParsedFormat = format;
      return Task.FromResult(ParseOutcome);
    }

    public Task<Result<string>> RenderAsync(JsonElement document, StructuredDataFormat format, CancellationToken ct = default)
    {
      RenderedDocument = document;
      RenderedFormat = format;
      return Task.FromResult(RenderOutcome);
    }
  }
}
