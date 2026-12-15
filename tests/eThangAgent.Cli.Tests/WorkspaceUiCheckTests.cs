using eThangAgent.TestSupport;

namespace eThangAgent.Cli.Tests;

/// <summary>Compiling a workspace's UI from the command line: the same compiler the desktop
///     tab runs, with the compiler's own answer printed and nothing written.</summary>
public sealed class WorkspaceUiCheckTests : IDisposable
{
  private readonly string _root = TestTempRoot.CreateDirectory("ethang-ui-check").FullName;

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, true);
    }
    catch (IOException)
    {
      // A directory the OS still holds is the OS's to collect.
    }
    catch (UnauthorizedAccessException)
    {
      // As above.
    }
  }

  /// <summary>A workspace with no UI says so, and is not a failure.</summary>
  [Fact]
  public void Run_WhenTheWorkspaceHasNoUi_SaysSoAndSucceeds()
  {
    using StringWriter output = new();

    bool ok = WorkspaceUiCheck.Run(_root, output);

    Assert.True(ok);
    Assert.Contains("no UI", output.ToString(), StringComparison.Ordinal);
  }

  /// <summary>A UI that compiles says so.</summary>
  [Fact]
  public void Run_WhenTheUiCompiles_SaysSo()
  {
    _ = WriteUi(ValidUi);
    using StringWriter output = new();

    bool ok = WorkspaceUiCheck.Run(_root, output);

    Assert.True(ok);
    Assert.Contains("[workspace-ui] compiles", output.ToString(), StringComparison.Ordinal);
  }

  /// <summary>A UI that does not compile prints the compiler's own message and fails.</summary>
  [Fact]
  public void Run_WhenTheUiDoesNotCompile_PrintsTheCompilerMessage()
  {
    _ = WriteUi("public sealed class WorkspaceUi { this is not C# }");
    using StringWriter output = new();

    bool ok = WorkspaceUiCheck.Run(_root, output);

    Assert.False(ok);
    Assert.Contains("UiCompileFailed", output.ToString(), StringComparison.Ordinal);
    Assert.Contains("Main.cs", output.ToString(), StringComparison.Ordinal);
  }

  /// <summary>The UI every compiling test here writes: one entry that builds a control.</summary>
  private const string ValidUi = """
    using Avalonia.Controls;
    using eThangAgent.WorkspaceUi.ACL;

    public sealed class WorkspaceUi : IWorkspaceUiEntry
    {
      public Control Create(IWorkspaceUiContext context) => new TextBlock { Text = context.WorkspaceRoot };
    }
    """;

  /// <summary>Writes the UI's entry file.</summary>
  /// <param name="source">The source's text.</param>
  private string WriteUi(string source)
  {
    string directory = Directory.CreateDirectory(Path.Combine(_root, ".ethang", "ui")).FullName;
    string entry = Path.Combine(directory, "Main.cs");
    File.WriteAllText(entry, source);
    return entry;
  }
}
