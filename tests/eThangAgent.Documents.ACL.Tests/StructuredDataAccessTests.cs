using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Documents.ACL.Tests;

public sealed class StructuredDataAccessTests
{
  private readonly StructuredDataAccess _access = new();

  private static string WriteTemp(string name, string content)
  {
    DirectoryInfo dir = TestTempRoot.CreateDirectory("data-query");
    string path = Path.Combine(dir.FullName, name);
    File.WriteAllText(path, content);
    return path;
  }

  private async Task<JsonElement> ParseAsync(string path, StructuredDataFormat format)
  {
    Result<JsonElement> result = await _access.ParseAsync(path, format, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, result.Error?.Message);
    return result.Value;
  }

  [Fact]
  public async Task ParseJson_SelectsNestedValue()
  {
    string path = WriteTemp("package.json", /*lang=json,strict*/ "{\"scripts\":{\"build\":\"tsc\"}}");
    JsonElement doc = await ParseAsync(path, StructuredDataFormat.Json);
    Result<JsonElement> selected = StructuredDataPath.Select(doc, "scripts.build");
    Assert.True(selected.IsSuccess);
    Assert.Equal("tsc", selected.Value.GetString());
  }

  [Fact]
  public async Task ParseJson_Invalid_ReturnsInvalidData()
  {
    string path = WriteTemp("broken.json", "{ not json");
    Result<JsonElement> result = await _access.ParseAsync(path, StructuredDataFormat.Json, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(result.IsSuccess);
    Assert.Equal("InvalidData", result.Error?.Code);
  }

  [Fact]
  public async Task ParseJson_AllowsCommentsAndTrailingCommas()
  {
    string path = WriteTemp("tsconfig.json", /*lang=json*/ "{\n  // a comment\n  \"strict\": true,\n}");
    JsonElement doc = await ParseAsync(path, StructuredDataFormat.Json);
    Assert.True(doc.GetProperty("strict").GetBoolean());
  }

  [Fact]
  public async Task ParseYaml_BuildsJsonTree()
  {
    string path = WriteTemp("config.yaml", "name: demo\nitems:\n  - one\n  - two\nenabled: true\ncount: 3\n");
    JsonElement doc = await ParseAsync(path, StructuredDataFormat.Yaml);
    Assert.Equal("demo", doc.GetProperty("name").GetString());
    Assert.Equal("two", doc.GetProperty("items")[1].GetString());
    Assert.True(doc.GetProperty("enabled").GetBoolean());
    Assert.Equal(3, doc.GetProperty("count").GetInt32());
  }

  [Fact]
  public async Task ParseYaml_Invalid_ReturnsInvalidData()
  {
    string path = WriteTemp("broken.yaml", "name: [unterminated\n");
    Result<JsonElement> result = await _access.ParseAsync(path, StructuredDataFormat.Yaml, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(result.IsSuccess);
    Assert.Equal("InvalidData", result.Error?.Code);
  }

  [Fact]
  public async Task Parse_MissingFile_ReturnsQueryFailed()
  {
    string path = Path.Combine(TestTempRoot.Root, "does-not-exist-" + Guid.NewGuid().ToString("N") + ".json");
    Result<JsonElement> result = await _access.ParseAsync(path, StructuredDataFormat.Json, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(result.IsSuccess);
    Assert.Equal("QueryFailed", result.Error?.Code);
  }

  [Fact]
  public async Task RenderJson_PrettyPrints()
  {
    string path = WriteTemp("a.json", /*lang=json,strict*/ "{\"a\":1}");
    JsonElement doc = await ParseAsync(path, StructuredDataFormat.Json);
    Result<string> rendered = await _access.RenderAsync(doc, StructuredDataFormat.Json, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(rendered.IsSuccess);
    Assert.Contains("\n", rendered.Value, StringComparison.Ordinal);
    Assert.Contains("\"a\": 1", rendered.Value, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RenderYaml_EmitsYaml()
  {
    string path = WriteTemp("a.json", /*lang=json,strict*/ "{\"name\":\"demo\",\"count\":3}");
    JsonElement doc = await ParseAsync(path, StructuredDataFormat.Json);
    Result<string> rendered = await _access.RenderAsync(doc, StructuredDataFormat.Yaml, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(rendered.IsSuccess);
    Assert.Contains("name: demo", rendered.Value, StringComparison.Ordinal);
    Assert.Contains("count: 3", rendered.Value, StringComparison.Ordinal);
  }
}
