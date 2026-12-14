using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;
using Xunit;

namespace eThangAgent.WorkspaceUi.ACL.Tests;

/// <summary>Compiling a workspace's UI with the bundler the app ships.
///     <para>THESE TESTS SPAWN THE COMPILER, so they carry the process trait and stay out of
///     the fast loop. What they prove is the whole claim the feature rests on: a workspace
///     with no Node, no package manager and no install compiles against the framework the
///     app carries.</para></summary>
public sealed class EsbuildWorkspaceUiBuilderTests
{
  /// <summary>A real Effect UI app - the framework imported by name, mounted into the
  ///     document - compiles to one module.</summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task BuildAsync_WhenTheSourceMountsAnApp_CompilesOneModule()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(AppSource("workspace ui"));

    Result<WorkspaceUiBundle> built = await BuildAsync(workspace);

    Assert.True(built.IsSuccess, built.IsSuccess ? "" : built.Error.Message);
    Assert.Contains("workspace ui", built.Value.JavaScript, StringComparison.Ordinal);
    // The framework is IN the module: a few kilobytes would mean it resolved to nothing.
    Assert.True(built.Value.JavaScript.Length > 100_000,
        $"the module is only {built.Value.JavaScript.Length} characters.");
    Assert.Null(built.Value.Css);
  }

  /// <summary>A stylesheet the source imports comes back as the bundle's own.</summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task BuildAsync_WhenTheSourceImportsCss_ReturnsTheStylesheet()
  {
    using TempWorkspace workspace = new();
    _ = workspace.Write(".ethang/ui/style.css", "h1 { color: rebeccapurple; }");
    _ = workspace.WriteUi("import \"./style.css\"\n" + AppSource("styled"));

    Result<WorkspaceUiBundle> built = await BuildAsync(workspace);

    Assert.True(built.IsSuccess, built.IsSuccess ? "" : built.Error.Message);
    string css = Assert.IsType<string>(built.Value.Css);
    Assert.Contains("rebeccapurple", css, StringComparison.Ordinal);
  }

  /// <summary>A source that does not compile is a result carrying the compiler's own words,
  ///     so the panel can show the author what is wrong instead of failing silently.
  ///     </summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task BuildAsync_WhenTheSourceIsBroken_ReturnsTheCompilerComplaint()
  {
    using TempWorkspace workspace = new();
    // A syntax error is the plainest thing a compiler can refuse, and the one an author
    // actually makes; a missing import that nothing uses is elided and never resolved.
    _ = workspace.WriteUi("export const broken = {");

    Result<WorkspaceUiBundle> built = await BuildAsync(workspace);

    Assert.False(built.IsSuccess);
    Assert.Equal("UiBuildFailed", built.Error.Code);
    Assert.Contains("main.ts", built.Error.Message, StringComparison.Ordinal);
  }

  /// <summary>Compiles one workspace's UI through the locator, the way the harness does.
  ///     </summary>
  /// <param name="workspace">The workspace holding the UI.</param>
  /// <returns>The compile's result.</returns>
  private static async Task<Result<WorkspaceUiBundle>> BuildAsync(TempWorkspace workspace)
  {
    Result<WorkspaceUiSource?> located = new DirectoryWorkspaceUiLocator().Locate(workspace.Root);
    Assert.True(located.IsSuccess);
    WorkspaceUiSource source = Assert.IsType<WorkspaceUiSource>(located.Value);
    return await new EsbuildWorkspaceUiBuilder()
        .BuildAsync(source, TestContext.Current.CancellationToken).ConfigureAwait(false);
  }

  /// <summary>The smallest real Effect UI app: a component mounted into the document.
  ///     </summary>
  /// <param name="heading">The text the component renders.</param>
  /// <returns>The module's source.</returns>
  private static string AppSource(string heading) =>
      "import { Effect, Layer } from \"effect\"\n"
      + "import { BrowserHost, Html } from \"@effect/ui/html\"\n"
      + "const App = Html.component({ name: \"App\" }).make({\n"
      + "  init: () => ({}),\n"
      + "  update: ($) => $.model,\n"
      + $"  view: (h) => h.h1(\"{heading}\")\n"
      + "})\n"
      + "Effect.runFork(Layer.launch(BrowserHost.mount(App, {}, document.getElementById(\"app\")!)))\n";
}
