using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Mirrors WriteToolTests: strict input validation at the tool boundary, verbatim
///     backend-error surfacing, and the exact output contracts for both modes
///     (return-normalized-markdown vs. write-to-file). The normalizer is a stub, so these tests
///     pin the tool's contract and nothing about markdown.</summary>
public class WriteMarkdownToolTests
{
  private const string Root = @"C:\ws";
  private const string Resolved = @"C:\ws\a.md";
  private const string Source = "# T\n\nB\n";
  private const string Normalized = "# T\n\nB\n";

  private static string Args(string extra = "") =>
      "{\"timeoutSeconds\":120,\"markdown\":\"# T\\n\\nB\\n\"" + extra + "}";

  private static WriteMarkdownTool MakeTool(Result<FileWriteOutcome>? outcome = null) =>
      new(new WorkspacePathResolver(Root), new FakeFileWriteAccess(outcome), new StubNormalizer());

  // ---- input validation ----

  [Fact]
  public async Task MissingMarkdown_ReturnsError()
  {
    ToolResult result = await MakeTool().ExecuteAsync(new RawToolInput("write_markdown",
                                 /*lang=json,strict*/
                                 """{"timeoutSeconds":120}"""), ct: TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.Contains("markdown", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Markdown_NotAString_Rejected()
  {
    ToolResult result = await MakeTool().ExecuteAsync(new RawToolInput("write_markdown",
                                 /*lang=json,strict*/
                                 """{"timeoutSeconds":120,"markdown":[1,2]}"""), ct: TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.Contains("must be a string", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownParameter_Rejected()
  {
    ToolResult result = await MakeTool().ExecuteAsync(new RawToolInput("write_markdown",
                                 /*lang=json,strict*/
                                 """{"timeoutSeconds":120,"markdown":"x","mode":"fancy"}"""), ct: TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.Contains("Unknown parameter", result.Content, StringComparison.Ordinal);
    Assert.Contains("mode", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task PathWithoutOverwrite_DefaultsToRefuse()
  {
    ToolResult result = await MakeTool(Result.Success<FileWriteOutcome>(new(true, 42, LineEnding.Lf)))
            .ExecuteAsync(new RawToolInput("write_markdown", Args(",\"path\":\"a.md\"")), ct: TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Equal($"[write_markdown {Resolved}] created, 42 bytes, LF line endings", result.Content);
  }

  [Fact]
  public async Task OverwriteWithoutPath_Rejected()
  {
    ToolResult result = await MakeTool().ExecuteAsync(new RawToolInput("write_markdown",
            Args(",\"overwrite\":false")), ct: TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.Contains("path", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task PathOutsideWorkspace_ReturnsResolverError()
  {
    ToolResult result = await MakeTool().ExecuteAsync(new RawToolInput("write_markdown",
            Args(",\"path\":\"..\\\\evil.md\",\"overwrite\":true")), ct: TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.Contains("PathOutsideWorkspace", result.Content, StringComparison.Ordinal);
  }

  // ---- return mode ----

  [Fact]
  public async Task NoPath_ReturnsNormalizedMarkdownVerbatim()
  {
    ToolResult result = await MakeTool().ExecuteAsync(new RawToolInput("write_markdown", Args()),
        ct: TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Equal(Normalized, result.Content);
  }

  [Fact]
  public async Task Normalizer_ReceivesTheSourceVerbatim()
  {
    StubNormalizer normalizer = new();
    WriteMarkdownTool tool = new(new WorkspacePathResolver(Root), new FakeFileWriteAccess(null), normalizer);
    _ = await tool.ExecuteAsync(new RawToolInput("write_markdown", Args()), ct: TestContext.Current.CancellationToken);
    Assert.Equal(Source, normalizer.LastInput);
  }

  // ---- write mode ----

  [Fact]
  public async Task WithPath_WritesAndFormatsAnnotationLine_Created()
  {
    ToolResult result = await MakeTool(Result.Success<FileWriteOutcome>(new(true, 42, LineEnding.Lf)))
            .ExecuteAsync(new RawToolInput("write_markdown",
                Args(",\"path\":\"a.md\",\"overwrite\":false")), ct: TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Equal($"[write_markdown {Resolved}] created, 42 bytes, LF line endings", result.Content);
  }

  [Fact]
  public async Task WithPath_Overwritten_FormatsAnnotationLine()
  {
    ToolResult result = await MakeTool(Result.Success<FileWriteOutcome>(new(false, 7, LineEnding.Lf)))
            .ExecuteAsync(new RawToolInput("write_markdown",
                Args(",\"path\":\"a.md\",\"overwrite\":true")), ct: TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Equal($"[write_markdown {Resolved}] overwritten, 7 bytes, LF line endings", result.Content);
  }

  [Fact]
  public async Task FileExists_SurfacesBackendError()
  {
    ToolResult result = await MakeTool(Result.Failure<FileWriteOutcome>(
                new DomainError("FileExists", "File already exists: a.md")))
            .ExecuteAsync(new RawToolInput("write_markdown",
                Args(",\"path\":\"a.md\",\"overwrite\":false")), ct: TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.Contains("Error [FileExists]", result.Content, StringComparison.Ordinal);
  }

  // ---- advertisement contract ----

  [Fact]
  public void OnlyTimeoutSecondsAndMarkdown_AreRequired()
  {
    WriteMarkdownTool tool = new(new UnrootedPathResolver(), new FakeFileWriteAccess(null), new StubNormalizer());
    Assert.Equal(["timeoutSeconds", "markdown"], tool.Definition.RequiredParameters);
  }

  [Fact]
  public void Description_StatesBothModesAndOverwriteGate()
  {
    WriteMarkdownTool tool = new(new UnrootedPathResolver(), new FakeFileWriteAccess(null), new StubNormalizer());
    Assert.Contains("verbatim", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("well-formed", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("Optional", Param(tool, "path").Description, StringComparison.Ordinal);
    Assert.Contains("Defaults to refusing", Param(tool, "overwrite").Description, StringComparison.Ordinal);
  }

  private static ToolParameter Param(WriteMarkdownTool tool, string name) =>
      Assert.Single(tool.Definition.Parameters, p => p.Name == name);

  private sealed class StubNormalizer : IMarkdownNormalizer
  {
    public string? LastInput { get; private set; }

    public string Normalize(string markdown)
    {
      LastInput = markdown;
      return markdown == Source ? Normalized : markdown;
    }
  }

  private sealed class FakeFileWriteAccess(Result<FileWriteOutcome>? outcome) : IFileWriteAccess
  {
    public Task<Result<FileWriteOutcome>> WriteFileLinesAsync(
        string path, IReadOnlyList<string> lines, bool overwrite, CancellationToken ct = default)
        => throw new NotSupportedException();
    public Task<Result<FileWriteOutcome>> WriteFileBytesAsync(
        string path, byte[] bytes, bool overwrite, CancellationToken ct = default)
        => throw new NotImplementedException();

    public Task<Result<FileWriteOutcome>> WriteFileAsync(
        string path, string content, bool overwrite, CancellationToken ct = default)
        => Task.FromResult(outcome ?? Result.Failure<FileWriteOutcome>(new DomainError("Unused", "not exercised")));
  }
}
