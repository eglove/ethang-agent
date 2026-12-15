using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUi.ACL;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Cli;

/// <summary>Compiles one workspace's UI with the desktop's own compiler and prints the
///     compiler's answer.
///     <para>IT OPENS NO WINDOW AND WRITES NOTHING: the same source the desktop tab would
///     compile is compiled here, so a UI can be checked without opening the app.</para>
///     </summary>
internal static class WorkspaceUiCheck
{
  /// <summary>Compiles the UI under <paramref name="workspaceRoot"/> and prints the answer.
  ///     </summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="output">Where the answer goes.</param>
  /// <returns>True when the UI compiles, or when the workspace authors none.</returns>
  internal static bool Run(string workspaceRoot, TextWriter output)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(output);

    Result<WorkspaceUiSource?> located = new DirectoryWorkspaceUiLocator().Locate(workspaceRoot);
    if (!located.IsSuccess)
    {
      output.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
          $"[workspace-ui] {located.Error.Code}: {located.Error.Message}"));
      return false;
    }

    if (located.Value is not { } source)
    {
      output.WriteLine($"[workspace-ui] no UI: {workspaceRoot} has no .ethang/ui/Main.cs");
      return true;
    }

    Result<byte[]> compiled = WorkspaceUiCompiler.Compile(source, CancellationToken.None);
    if (compiled.IsSuccess)
    {
      output.WriteLine("[workspace-ui] compiles");
      return true;
    }

    output.WriteLine($"[workspace-ui] {compiled.Error.Code}:");
    output.WriteLine(compiled.Error.Message);
    return false;
  }
}
