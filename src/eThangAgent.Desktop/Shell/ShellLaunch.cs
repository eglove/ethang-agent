using System.ComponentModel;
using System.Diagnostics;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Shell;

/// <summary>The desktop's <see cref="IShellLaunch"/>: Explorer with the file selected, and the
///     program Windows associates with the file's type.
///     <para>BOTH ACTS ARE THE OS'S: the harness asks the shell and reports what came back, and
///     a process that could not be started is a refusal rather than an exception.</para></summary>
internal sealed class ShellLaunch : IShellLaunch
{
  /// <inheritdoc />
  public Result<bool> OpenInExplorer(string fullPath)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    string explorer = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    return Start(new ProcessStartInfo(explorer) { Arguments = $"/select,\"{fullPath}\"" });
  }

  /// <inheritdoc />
  public Result<bool> OpenWithDefaultProgram(string fullPath)
  {
    ArgumentException.ThrowIfNullOrEmpty(fullPath);
    return Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
  }

  /// <summary>Starts one shell process and reports whether it started.</summary>
  /// <param name="info">What to start.</param>
  private static Result<bool> Start(ProcessStartInfo info)
  {
    try
    {
      using Process? process = Process.Start(info);
      return process is null
          ? Result.Failure<bool>(new DomainError("ShellLaunchFailed",
              "the shell started nothing."))
          : Result.Success(true);
    }
    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
        or FileNotFoundException)
    {
      return Result.Failure<bool>(new DomainError("ShellLaunchFailed", ex.Message));
    }
  }
}
