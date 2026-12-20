using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;
using Xunit;

namespace eThangAgent.WorkspaceUi.ACL.Tests;

/// <summary>Compiling a workspace's own source against the assemblies the host already runs.
///     </summary>
public sealed class WorkspaceUiCompilerTests
{
  /// <summary>The UI every test here compiles: one entry that builds a control.</summary>
  internal static readonly string ValidUi = string.Join("\n",
      "using Avalonia.Controls;",
      "using eThangAgent.WorkspaceUi.ACL;",
      "",
      "public sealed class WorkspaceUi : IWorkspaceUiEntry",
      "{",
      "  public Control Create(IWorkspaceUiContext context) =>",
      "      new TextBlock { Text = context.WorkspaceRoot };",
      "}");

  /// <summary>A source that compiles produces an assembly the loader can read.</summary>
  [Fact]
  public void Compile_WhenTheSourceIsValid_ProducesAnAssembly()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(ValidUi);

    Result<byte[]> compiled = WorkspaceUiCompiler.Compile(Source(workspace), TestContext.Current.CancellationToken);

    Assert.True(compiled.IsSuccess, compiled.IsSuccess ? string.Empty : compiled.Error.Message);
    Assert.NotEmpty(compiled.Value);
  }

  /// <summary>A source that does not compile reports the compiler's own message, which is
  ///     what the tab shows the author.</summary>
  [Fact]
  public void Compile_WhenTheSourceIsBroken_ReportsTheCompilerMessage()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi("public sealed class WorkspaceUi { this is not C# }");

    Result<byte[]> compiled = WorkspaceUiCompiler.Compile(Source(workspace), TestContext.Current.CancellationToken);

    Assert.False(compiled.IsSuccess);
    Assert.Equal("UiCompileFailed", compiled.Error.Code);
    Assert.Contains("Main.cs", compiled.Error.Message, StringComparison.Ordinal);
  }

  /// <summary>A directory with no source is refused by name rather than compiled into an
  ///     empty assembly.</summary>
  [Fact]
  public void Compile_WhenThereIsNoSource_Refuses()
  {
    using TempWorkspace workspace = new();
    string directory = Directory.CreateDirectory(Path.Combine(workspace.Root, ".ethang", "ui")).FullName;
    WorkspaceUiSource source = new(workspace.Root, directory, Path.Combine(directory, "Main.cs"));

    Result<byte[]> compiled = WorkspaceUiCompiler.Compile(source,
        TestContext.Current.CancellationToken);

    Assert.False(compiled.IsSuccess);
    Assert.Equal("UiSourceEmpty", compiled.Error.Code);
  }

  /// <summary>Every source file in the directory is compiled together, so a UI is more than
  ///     its entry file.</summary>
  [Fact]
  public void Compile_WhenTheUiSpansSeveralFiles_CompilesThemTogether()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(ValidUi);
    _ = workspace.Write(".ethang/ui/Panel.cs",
        "public static class Panel { public static string Title => \"panel\"; }");

    Result<byte[]> compiled = WorkspaceUiCompiler.Compile(Source(workspace), TestContext.Current.CancellationToken);

    Assert.True(compiled.IsSuccess, compiled.IsSuccess ? string.Empty : compiled.Error.Message);
  }

  /// <summary>A build output directory under the UI's source is not the UI's source: a copy
  ///     of a file there would put every type in the UI twice.</summary>
  [Fact]
  public void Compile_WhenABuildOutputDirectoryHoldsSource_IgnoresIt()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(ValidUi);
    _ = workspace.Write(".ethang/ui/bin/Debug/Copy.cs", "public sealed class WorkspaceUi { this is not C# }");
    _ = workspace.Write(".ethang/ui/obj/Copy.cs", "public sealed class WorkspaceUi { this is not C# }");

    Result<byte[]> compiled = WorkspaceUiCompiler.Compile(Source(workspace), TestContext.Current.CancellationToken);

    Assert.True(compiled.IsSuccess, compiled.IsSuccess ? string.Empty : compiled.Error.Message);
  }

  /// <summary>A native library beside the app is not a reference: offering one to the
  ///     compiler fails the whole compile with CS0009 rather than dropping the file.</summary>
  [Fact]
  public void TryReference_WhenTheFileIsNative_ReturnsNothing()
  {
    string native = Path.Combine(Environment.SystemDirectory, "kernel32.dll");
    Assert.True(File.Exists(native), "the test needs a native PE image to read: " + native);

    Assert.Null(WorkspaceUiCompiler.TryReference(native));
  }

  /// <summary>A managed assembly beside the app is a reference the compiler can take.
  ///     </summary>
  [Fact]
  public void TryReference_WhenTheFileIsManaged_ReturnsAReference()
  {
    string managed = typeof(WorkspaceUiCompiler).Assembly.Location;

    Assert.NotNull(WorkspaceUiCompiler.TryReference(managed));
  }

  /// <summary>A native library the host lists as a trusted platform assembly is not a
  ///     reference: offering one to the compiler fails the whole compile with CS0009, which
  ///     hides the author's own error behind a page of metadata complaints.</summary>
  [Fact]
  public void Compile_WhenATrustedPlatformAssemblyIsNative_StillCompiles()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(ValidUi);
    string native = Path.Combine(Environment.SystemDirectory, "kernel32.dll");
    Assert.True(File.Exists(native), "the test needs a native PE image to read: " + native);

    string? platform = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
    Assert.False(string.IsNullOrEmpty(platform), "the test needs the host's platform assembly list");
    AppContext.SetData("TRUSTED_PLATFORM_ASSEMBLIES", platform + Path.PathSeparator + native);
    try
    {
      Result<byte[]> compiled = WorkspaceUiCompiler.Compile(Source(workspace),
          TestContext.Current.CancellationToken);

      Assert.True(compiled.IsSuccess, compiled.IsSuccess ? string.Empty : compiled.Error.Message);
    }
    finally
    {
      AppContext.SetData("TRUSTED_PLATFORM_ASSEMBLIES", platform);
    }
  }

  /// <summary>The source a test's workspace declares.</summary>
  /// <param name="workspace">The workspace on disk.</param>
  /// <returns>The located source.</returns>
  internal static WorkspaceUiSource Source(TempWorkspace workspace)
  {
    ArgumentNullException.ThrowIfNull(workspace);
    Result<WorkspaceUiSource?> located = new DirectoryWorkspaceUiLocator().Locate(workspace.Root);
    Assert.True(located.IsSuccess);
    return located.Value;
  }
}
