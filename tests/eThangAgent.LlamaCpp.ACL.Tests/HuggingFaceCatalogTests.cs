using System.Net;
using System.Text;
using eThangAgent.SharedKernel;

#pragma warning disable CA2007 // test code does not need ConfigureAwait
#pragma warning disable CA2000 // HttpClient owns the handler; test lifetime bounds it
#pragma warning disable IDE0350 // the explicit parameter type is the process-tier marker the doctrine check reads

namespace eThangAgent.LlamaCpp.ACL.Tests;

[Trait("Category", "Process")]
public sealed class HuggingFaceCatalogTests
{
  private const string SearchBody = /*lang=json,strict*/ """
    [
      { "id": "bartowski/Qwen2.5-7B-Instruct-GGUF", "downloads": 12000, "likes": 42 },
      { "id": "not a repo", "downloads": 5, "likes": 1 },
      { "id": "unsloth/Llama-3.2-3B-Instruct-GGUF", "downloads": 900, "likes": 7 }
    ]
    """;

  private const string TreeBody = /*lang=json,strict*/ """
    [
      { "type": "file", "path": "qwen-Q4_K_M.gguf", "size": 4680000000 },
      { "type": "file", "path": "qwen-Q8_0.gguf", "size": 8100000000 },
      { "type": "file", "path": "qwen-Q4_K_M-00001-of-00002.gguf", "size": 4000000000 },
      { "type": "file", "path": "README.md", "size": 1200 },
      { "type": "directory", "path": "imatrix", "size": 0 }
    ]
    """;

  [Fact]
  public async Task Search_ReadsTheReposHuggingFaceAnswers()
  {
    using SandboxServer server = SandboxServer.Serving("application/json", SearchBody);
    using HttpClient http = new();
    HuggingFaceCatalog catalog = new(http, server.BaseUrl);

    Result<IReadOnlyList<ModelRepo>> found = await catalog.SearchAsync("qwen",
        TestContext.Current.CancellationToken);

    Assert.True(found.IsSuccess);
    Assert.Equal(2, found.Value.Count);
    Assert.Equal("bartowski/Qwen2.5-7B-Instruct-GGUF", found.Value[0].Id);
    Assert.Equal(12000, found.Value[0].Downloads);
    Assert.Equal(42, found.Value[0].Likes);
  }

  [Fact]
  public async Task Search_RefusesABlankQuery()
  {
    using SandboxServer server = SandboxServer.Serving("application/json", "[]");
    using HttpClient http = new();
    HuggingFaceCatalog catalog = new(http, server.BaseUrl);

    Result<IReadOnlyList<ModelRepo>> found = await catalog.SearchAsync("  ",
        TestContext.Current.CancellationToken);

    Assert.False(found.IsSuccess);
    Assert.Equal("EmptyQuery", found.Error.Code);
  }

  [Fact]
  public async Task ListFiles_KeepsOnlyWholeGgufFilesSmallestFirst()
  {
    using SandboxServer server = SandboxServer.Serving("application/json", TreeBody);
    using HttpClient http = new();
    HuggingFaceCatalog catalog = new(http, server.BaseUrl);

    Result<IReadOnlyList<ModelRepoFile>> files =
        await catalog.ListFilesAsync("bartowski/Qwen2.5-7B-Instruct-GGUF",
            TestContext.Current.CancellationToken);

    Assert.True(files.IsSuccess);
    Assert.Equal(2, files.Value.Count);
    Assert.Equal("qwen-Q4_K_M.gguf", files.Value[0].FileName);
    Assert.Equal("Q4_K_M", files.Value[0].Quant);
    Assert.Equal("qwen-Q8_0.gguf", files.Value[1].FileName);
  }

  [Theory]
  [InlineData("../secrets")]
  [InlineData("owner/name/extra")]
  [InlineData("owner")]
  [InlineData("")]
  public async Task ListFiles_RefusesARepoIdThatIsNotOwnerSlashName(string repoId)
  {
    using SandboxServer server = SandboxServer.Serving("application/json", TreeBody);
    using HttpClient http = new();
    HuggingFaceCatalog catalog = new(http, server.BaseUrl);

    Result<IReadOnlyList<ModelRepoFile>> files = await catalog.ListFilesAsync(repoId,
        TestContext.Current.CancellationToken);

    Assert.False(files.IsSuccess);
    Assert.Equal(HuggingFaceCatalog.InvalidRepoCode, files.Error.Code);
  }

  [Fact]
  public async Task Search_SendsTheTokenWhenOneIsConfigured()
  {
    string? authorization = null;
    using SandboxServer server = new((HttpListenerContext context) =>
    {
      authorization = context.Request.Headers["Authorization"];
      byte[] bytes = Encoding.UTF8.GetBytes("[]");
      context.Response.StatusCode = 200;
      context.Response.ContentType = "application/json";
      context.Response.ContentLength64 = bytes.Length;
      context.Response.OutputStream.Write(bytes, 0, bytes.Length);
    });
    using HttpClient http = new();
    HuggingFaceCatalog catalog = new(http, server.BaseUrl, "hf_test_token");

    _ = await catalog.SearchAsync("qwen", TestContext.Current.CancellationToken);

    Assert.Equal("Bearer hf_test_token", authorization);
  }

  [Fact]
  public async Task Search_ReportsARefusalFromHuggingFace()
  {
    using SandboxServer server = SandboxServer.Serving("application/json", "{}", 401);
    using HttpClient http = new();
    HuggingFaceCatalog catalog = new(http, server.BaseUrl);

    Result<IReadOnlyList<ModelRepo>> found = await catalog.SearchAsync("qwen",
        TestContext.Current.CancellationToken);

    Assert.False(found.IsSuccess);
    Assert.Equal(HuggingFaceCatalog.UnavailableCode, found.Error.Code);
    Assert.Contains("token", found.Error.Message, StringComparison.OrdinalIgnoreCase);
  }
}
