
using eThangAgent.TestSupport;

namespace eThangAgent.Api.Tests;

/// <summary>The workspace's own UI, served by the harness's own surface.
///     <para>EVERY TEST HERE OPENS A LISTENER AND RUNS A COMPILER, which is why the class
///     carries the Process trait: the fast tier is a negative filter over the suite, so an
///     untagged listener test would run on every edit.</para></summary>
[Trait("Category", "Process")]
public class WorkspaceUiServerTests
{
  /// <summary>A workspace that authored a UI is served its shell, its module and its files,
  ///     all on one origin under one token.</summary>
  [Fact]
  public Task StartAsync_ServesTheShellTheModuleAndTheWorkspace()
      => WithUiAsync(async running =>
      {
        string page = await running.GetAsync("ui/?" + Token(running)).ConfigureAwait(false);
        Assert.Contains("<div id=\"app\"></div>", page, StringComparison.Ordinal);
        Assert.Contains("main.js", page, StringComparison.Ordinal);

        string module = await running.GetAsync("ui/main.js?" + Token(running))
            .ConfigureAwait(false);
        Assert.Contains("served", module, StringComparison.Ordinal);

        string tree = await running.GetAsync("ui/tree?" + Token(running)).ConfigureAwait(false);
        Assert.Contains("notes.md", tree, StringComparison.Ordinal);

        string file = await running.GetAsync("ui/file?" + Token(running) + "&path=notes.md")
            .ConfigureAwait(false);
        Assert.Contains("# hello", file, StringComparison.Ordinal);
      });

  /// <summary>The token is the boundary: without it the surface answers nothing.</summary>
  [Fact]
  public Task StartAsync_WhenTheTokenIsMissing_Refuses()
      => WithUiAsync(async running =>
      {
        using HttpClient client = new();
        using HttpResponseMessage response = await client
            .GetAsync(new Uri(running.BaseAddress, "ui/tree"),
                TestContext.Current.CancellationToken).ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
      });

  /// <summary>A page cannot read outside the workspace it was served for.</summary>
  [Fact]
  public Task StartAsync_WhenThePathEscapes_Refuses()
      => WithUiAsync(async running =>
      {
        using HttpClient client = new();
        using HttpResponseMessage response = await client.GetAsync(new Uri(running.BaseAddress,
            "ui/file?" + Token(running) + "&path=../outside.txt"),
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string body = await response.Content
            .ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        Assert.Contains("UiPathOutsideWorkspace", body, StringComparison.Ordinal);
      });

  /// <summary>A workspace with no UI answers the shell route with a page saying so rather
  ///     than a blank one.</summary>
  [Fact]
  public Task StartAsync_WhenTheWorkspaceHasNoUi_SaysSo()
      => WithUiAsync(async running =>
      {
        string page = await running.GetAsync("ui/?" + Token(running)).ConfigureAwait(false);
        Assert.Contains("UiNotPresent", page, StringComparison.Ordinal);
      }, authorUi: false);

  /// <summary>A UI that imports a stylesheet is served it, and the shell and its assets
  ///     are uncacheable so a reload always fetches the module a rebuild produced.</summary>
  [Fact]
  public Task StartAsync_WhenTheUiImportsAStylesheet_ServesItUncacheable()
      => WithUiAsync(async running =>
      {
        string page = await running.GetAsync("ui/?" + Token(running)).ConfigureAwait(false);
        Assert.Contains("href=\"/ui/main.css?", page, StringComparison.Ordinal);

        string css = await running.GetAsync("ui/main.css?" + Token(running))
            .ConfigureAwait(false);
        Assert.Contains("color", css, StringComparison.Ordinal);

        using HttpClient client = new();
        using HttpResponseMessage module = await client
            .GetAsync(new Uri(running.BaseAddress, "ui/main.js?" + Token(running)),
                TestContext.Current.CancellationToken).ConfigureAwait(false);
        Assert.True(module.IsSuccessStatusCode, $"GET ui/main.js answered {module.StatusCode}");
        Assert.Contains("no-store", module.Headers.CacheControl?.ToString() ?? "",
            StringComparison.Ordinal);
      }, stylesheet: true);

  /// <summary>Runs one body against a server serving a workspace that authored a UI.
  ///     </summary>
  /// <param name="body">What to do with the running server.</param>
  /// <param name="authorUi">False to serve a workspace that has no UI.</param>
  /// <param name="stylesheet">True to author a stylesheet the entry imports.</param>
  /// <returns>The body's task.</returns>
  private static async Task WithUiAsync(Func<RunningUi, Task> body, bool authorUi = true,
      bool stylesheet = false)
  {
    ArgumentNullException.ThrowIfNull(body);

    using UiWorkspace workspace = new();
    if (authorUi)
    {
      if (stylesheet)
      {
        _ = workspace.Write(".ethang/ui/style.css", ".view { color: #e8e8f0; }");
      }

      _ = workspace.Write(".ethang/ui/main.ts",
          (stylesheet ? "import \"./style.css\"\n" : string.Empty)
          + "import { Effect, Layer } from \"effect\"\n"
          + "import { BrowserHost, Html } from \"@effect/ui/html\"\n"
          + "const App = Html.component({ name: \"App\" }).make({\n"
          + "  init: () => ({}), update: ($) => $.model,\n"
          + "  view: (h) => h.h1(\"served\")\n"
          + "})\n"
          + "Effect.runFork(Layer.launch(BrowserHost.mount(App, {}, "
          + "document.getElementById(\"app\")!)))\n");
      _ = workspace.Write("notes.md", "# hello");
    }

    Result<WorkspaceUiServerHandle> started = await WorkspaceUiServer.StartAsync(
        new WorkspaceUiServerOptions(workspace.Root, workspace.DatabasePath),
        TestContext.Current.CancellationToken).ConfigureAwait(false);
    Assert.True(started.IsSuccess, started.IsSuccess ? "" : started.Error.Message);

    RunningUi running = new(started.Value);
    try
    {
      await body(running).ConfigureAwait(false);
    }
    finally
    {
      await running.DisposeAsync().ConfigureAwait(false);
    }
  }

  /// <summary>The query parameter a browser navigation carries the token in.</summary>
  /// <param name="running">The running server.</param>
  /// <returns>The parameter, ready to append to a URL.</returns>
  private static string Token(RunningUi running) =>
      "token=" + Uri.EscapeDataString(running.Handle.BearerToken);

  /// <summary>A running server, disposed when the test ends.</summary>
  /// <param name="handle">The handle the server returned.</param>
  private sealed class RunningUi(WorkspaceUiServerHandle handle) : IAsyncDisposable
  {
    /// <summary>The handle the server returned.</summary>
    public WorkspaceUiServerHandle Handle { get; } = handle;

    /// <summary>The origin the server listens on.</summary>
    public Uri BaseAddress => Handle.BaseAddress;

    /// <summary>Reads one path and asserts it answered 200.</summary>
    /// <param name="path">The path, relative to the origin.</param>
    /// <returns>The body.</returns>
    public async Task<string> GetAsync(string path)
    {
      using HttpClient client = new();
      using HttpResponseMessage response = await client.GetAsync(new Uri(BaseAddress, path),
          TestContext.Current.CancellationToken).ConfigureAwait(false);
      string body = await response.Content
          .ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
      Assert.True(response.IsSuccessStatusCode,
          $"GET {path} answered {(int)response.StatusCode}: {body}");
      return body;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Handle.DisposeAsync();
  }

  /// <summary>A workspace and an app database on disk, removed when the test ends.</summary>
  private sealed class UiWorkspace : IDisposable
  {
    private bool _disposed;

    /// <summary>Creates an empty workspace with its own database path.</summary>
    public UiWorkspace()
    {
      Root = TestTempRoot.CreateDirectory("ethang-ui-api-workspace").FullName;
      DatabasePath = TestTempRoot.FilePath(
          "ethang-ui-api-" + Guid.NewGuid().ToString("N",
              System.Globalization.CultureInfo.InvariantCulture) + ".db");
    }

    /// <summary>The workspace root.</summary>
    public string Root { get; }

    /// <summary>The app database this test serves from, so it never touches the real one.
    ///     </summary>
    public string DatabasePath { get; }

    /// <summary>Writes one file, creating the directories it needs.</summary>
    /// <param name="relativePath">The path, relative to the root.</param>
    /// <param name="content">The file's text.</param>
    /// <returns>The absolute path written.</returns>
    public string Write(string relativePath, string content)
    {
      string path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
      _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, content);
      return path;
    }

    /// <inheritdoc />
    public void Dispose()
    {
      if (_disposed)
      {
        return;
      }

      _disposed = true;
      foreach (string path in new[] { Root, DatabasePath })
      {
        try
        {
          if (Directory.Exists(path))
          {
            Directory.Delete(path, true);
          }
          else if (File.Exists(path))
          {
            File.Delete(path);
          }
        }
        catch (IOException)
        {
          // A file the OS still holds is the OS's to collect.
        }
        catch (UnauthorizedAccessException)
        {
          // As above.
        }
      }

      GC.SuppressFinalize(this);
    }
  }
}
