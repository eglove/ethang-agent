using System.Net;
using System.Text;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

#pragma warning disable CA2007 // test code does not need ConfigureAwait
#pragma warning disable CA2000 // HttpClient owns the handler; test lifetime bounds it
#pragma warning disable IDE0350 // the explicit parameter type is the process-tier marker the doctrine check reads

namespace eThangAgent.LlamaCpp.ACL.Tests;

[Trait("Category", "Process")]
public sealed class ModelDownloaderTests
{
  private const string RepoId = "bartowski/Qwen2.5-7B-Instruct-GGUF";
  private const string FileName = "qwen-Q4_K_M.gguf";

  [Fact]
  public async Task Download_WritesTheFileAndLeavesNoPartialBehind()
  {
    byte[] content = Encoding.UTF8.GetBytes("gguf-bytes");
    using SandboxServer server = Serving(content, rangeAware: false);
    using HttpClient http = new();
    ModelDownloader downloader = new(http, server.BaseUrl);
    string directory = TestTempRoot.CreateDirectory("models").FullName;
    List<ModelDownloadProgress> progress = [];
    ModelRepoFile file = new(RepoId, FileName, content.Length, "Q4_K_M");

    Result<InstalledModel> downloaded = await downloader.DownloadAsync(file, directory,
        new SynchronousProgress(progress.Add), TestContext.Current.CancellationToken);

    Assert.True(downloaded.IsSuccess);
    Assert.Equal(FileName, downloaded.Value.FileName);
    Assert.Equal(content.Length, downloaded.Value.SizeBytes);
    Assert.Equal("Q4_K_M", downloaded.Value.Quant);
    Assert.Equal(content, await File.ReadAllBytesAsync(downloaded.Value.FullPath,
        TestContext.Current.CancellationToken));
    Assert.False(File.Exists(downloaded.Value.FullPath + ModelDownloader.PartialSuffix));
    Assert.NotEmpty(progress);
    Assert.Equal(content.Length, progress[^1].BytesReceived);
  }

  [Fact]
  public async Task Download_ResumesAPartialFileWithARangeRequest()
  {
    byte[] content = Encoding.UTF8.GetBytes("0123456789");
    string? rangeHeader = null;
    using SandboxServer server = new((HttpListenerContext context) =>
    {
      rangeHeader = context.Request.Headers["Range"];
      int from = rangeHeader is null ? 0 : int.Parse(rangeHeader.Split('=')[1].TrimEnd('-'),
          System.Globalization.CultureInfo.InvariantCulture);
      byte[] rest = content[from..];
      context.Response.StatusCode = from > 0 ? 206 : 200;
      context.Response.ContentType = "application/octet-stream";
      context.Response.ContentLength64 = rest.Length;
      context.Response.OutputStream.Write(rest, 0, rest.Length);
    });
    using HttpClient http = new();
    ModelDownloader downloader = new(http, server.BaseUrl);
    string directory = TestTempRoot.CreateDirectory("models").FullName;
    string partial = Path.Combine(directory, FileName + ModelDownloader.PartialSuffix);
    await File.WriteAllBytesAsync(partial, content[..4], TestContext.Current.CancellationToken);
    ModelRepoFile file = new(RepoId, FileName, content.Length, "Q4_K_M");

    Result<InstalledModel> downloaded = await downloader.DownloadAsync(file, directory,
        null, TestContext.Current.CancellationToken);

    Assert.True(downloaded.IsSuccess);
    Assert.Equal("bytes=4-", rangeHeader);
    Assert.Equal(content, await File.ReadAllBytesAsync(downloaded.Value.FullPath,
        TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task Download_RefusesAFileThatIsNotGguf()
  {
    using SandboxServer server = Serving(Encoding.UTF8.GetBytes("x"), rangeAware: false);
    using HttpClient http = new();
    ModelDownloader downloader = new(http, server.BaseUrl);
    string directory = TestTempRoot.CreateDirectory("models").FullName;
    ModelRepoFile file = new(RepoId, "README.md", 1, "unknown");

    Result<InstalledModel> downloaded = await downloader.DownloadAsync(file, directory,
        null, TestContext.Current.CancellationToken);

    Assert.False(downloaded.IsSuccess);
    Assert.Equal(ModelDownloader.DownloadFailedCode, downloaded.Error.Code);
  }

  [Fact]
  public async Task Download_RefusesARepoIdThatIsNotOwnerSlashName()
  {
    using SandboxServer server = Serving(Encoding.UTF8.GetBytes("x"), rangeAware: false);
    using HttpClient http = new();
    ModelDownloader downloader = new(http, server.BaseUrl);
    string directory = TestTempRoot.CreateDirectory("models").FullName;
    ModelRepoFile file = new("../escape", FileName, 1, "Q4_K_M");

    Result<InstalledModel> downloaded = await downloader.DownloadAsync(file, directory,
        null, TestContext.Current.CancellationToken);

    Assert.False(downloaded.IsSuccess);
    Assert.Equal(HuggingFaceCatalog.InvalidRepoCode, downloaded.Error.Code);
  }

  [Fact]
  public async Task Download_RefusesADownloadTheDiskCannotHold()
  {
    using SandboxServer server = Serving(Encoding.UTF8.GetBytes("x"), rangeAware: false);
    using HttpClient http = new();
    ModelDownloader downloader = new(http, server.BaseUrl);
    string directory = TestTempRoot.CreateDirectory("models").FullName;
    ModelRepoFile file = new(RepoId, FileName, long.MaxValue / 2, "Q4_K_M");

    Result<InstalledModel> downloaded = await downloader.DownloadAsync(file, directory,
        null, TestContext.Current.CancellationToken);

    Assert.False(downloaded.IsSuccess);
    Assert.Equal(ModelDownloader.NotEnoughSpaceCode, downloaded.Error.Code);
  }

  private static SandboxServer Serving(byte[] content, bool rangeAware)
      => new(context =>
      {
        _ = rangeAware;
        context.Response.StatusCode = 200;
        context.Response.ContentType = "application/octet-stream";
        context.Response.ContentLength64 = content.Length;
        context.Response.OutputStream.Write(content, 0, content.Length);
      });

  /// <summary>Reports progress on the calling thread so a test observes it without
  ///     synchronization.</summary>
  /// <param name="sink">Where each report goes.</param>
  private sealed class SynchronousProgress(Action<ModelDownloadProgress> sink)
      : IProgress<ModelDownloadProgress>
  {
    public void Report(ModelDownloadProgress value) => sink(value);
  }
}
