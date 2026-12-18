using Avalonia.Controls;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;
using Xunit;

namespace eThangAgent.WorkspaceUi.ACL.Tests;

/// <summary>Loading a compiled UI and asking it for the control its tab shows.
///     </summary>
public sealed class WorkspaceUiLoaderTests
{
  /// <summary>The entry the UI defines is created and asked for its control.</summary>
  [Fact]
  public void Load_WhenTheEntryIsValid_BuildsItsControl()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(WorkspaceUiCompilerTests.ValidUi);

    Result<WorkspaceUiAssembly> loaded = WorkspaceUiLoader.Load(
        WorkspaceUiCompilerTests.Source(workspace), TestContext.Current.CancellationToken);

    Assert.True(loaded.IsSuccess, loaded.IsSuccess ? string.Empty : loaded.Error.Message);
    using WorkspaceUiAssembly assembly = loaded.Value;
    Control control = assembly.Create(Context(workspace.Root));
    Assert.Equal(workspace.Root, Assert.IsType<TextBlock>(control).Text);
  }

  /// <summary>A source with no entry is refused by name: the tab shows why rather than an
  ///     empty pane.</summary>
  [Fact]
  public void Load_WhenTheSourceDefinesNoEntry_Refuses()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi("public static class Nothing { }");

    Result<WorkspaceUiAssembly> loaded = WorkspaceUiLoader.Load(
        WorkspaceUiCompilerTests.Source(workspace), TestContext.Current.CancellationToken);

    Assert.False(loaded.IsSuccess);
    Assert.Equal("UiEntryMissing", loaded.Error.Code);
  }

  /// <summary>Two entries are refused rather than picked between: what the tab shows is
  ///     never a guess.</summary>
  [Fact]
  public void Load_WhenTheSourceDefinesTwoEntries_Refuses()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(WorkspaceUiCompilerTests.ValidUi);
    _ = workspace.Write(".ethang/ui/Second.cs", string.Join("\n",
        "using Avalonia.Controls;",
        "using eThangAgent.WorkspaceUi.ACL;",
        "",
        "public sealed class Second : IWorkspaceUiEntry",
        "{",
        "  public Control Create(IWorkspaceUiContext context) => new TextBlock();",
        "}"));

    Result<WorkspaceUiAssembly> loaded = WorkspaceUiLoader.Load(
        WorkspaceUiCompilerTests.Source(workspace), TestContext.Current.CancellationToken);

    Assert.False(loaded.IsSuccess);
    Assert.Equal("UiEntryAmbiguous", loaded.Error.Code);
  }

  /// <summary>An entry the harness cannot construct is refused before the tab offers it.
  ///     </summary>
  [Fact]
  public void Load_WhenTheEntryHasNoParameterlessConstructor_Refuses()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(string.Join("\n",
        "using Avalonia.Controls;",
        "using eThangAgent.WorkspaceUi.ACL;",
        "",
        "public sealed class WorkspaceUi(int seed) : IWorkspaceUiEntry",
        "{",
        "  public Control Create(IWorkspaceUiContext context) => new TextBlock();",
        "}"));

    Result<WorkspaceUiAssembly> loaded = WorkspaceUiLoader.Load(
        WorkspaceUiCompilerTests.Source(workspace), TestContext.Current.CancellationToken);

    Assert.False(loaded.IsSuccess);
    Assert.Equal("UiEntryInvalid", loaded.Error.Code);
  }

  /// <summary>Compiling again after an edit shows the edited UI: the rebuild replaces the
  ///     assembly rather than keeping the first one.</summary>
  [Fact]
  public void Load_AfterTheSourceChanges_BuildsTheNewControl()
  {
    using TempWorkspace workspace = new();
    _ = workspace.WriteUi(WorkspaceUiCompilerTests.ValidUi);
    WorkspaceUiSource source = WorkspaceUiCompilerTests.Source(workspace);

    Result<WorkspaceUiAssembly> first = WorkspaceUiLoader.Load(source,
        TestContext.Current.CancellationToken);
    Assert.True(first.IsSuccess);
    first.Value.Dispose();

    _ = workspace.WriteUi(string.Join("\n",
        "using Avalonia.Controls;",
        "using eThangAgent.WorkspaceUi.ACL;",
        "",
        "public sealed class WorkspaceUi : IWorkspaceUiEntry",
        "{",
        "  public Control Create(IWorkspaceUiContext context) => new Border();",
        "}"));
    Result<WorkspaceUiAssembly> second = WorkspaceUiLoader.Load(source,
        TestContext.Current.CancellationToken);

    Assert.True(second.IsSuccess, second.IsSuccess ? string.Empty : second.Error.Message);
    using WorkspaceUiAssembly assembly = second.Value;
    _ = Assert.IsType<Border>(assembly.Create(Context(workspace.Root)));
  }

  /// <summary>The seams a test's UI is handed: the workspace it belongs to and nothing
  ///     else, because these UIs read none of them.</summary>
  /// <param name="root">The workspace root.</param>
  /// <returns>The context.</returns>
  private static WorkspaceUiContext Context(string root) => new()
  {
    WorkspaceRoot = root,
    WorkspaceId = "test",
    Git = null!,
    Ledger = null!,
    Workflows = null!,
    WorkflowRuns = null!,
    Database = null!,
    State = null!,
    Usage = null!,
    Files = null!,
    FileWrites = null!,
    FileEdits = null!,
    Agents = null!,
    AgentTurns = null!,
    Navigation = null!,
  };
}
