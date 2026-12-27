using System.Diagnostics;
using System.Globalization;

namespace eThangAgent.Evals;

/// <summary>Runs one PowerShell script file against a workspace directory in its own process,
///     with a deadline: the bench's task seeder and its verifiers are both scripts a person can
///     run by hand, and the suite runs them the same way.</summary>
internal static class PowerShellScript
{
  /// <summary>The absolute path of the PowerShell 7 that runs a script.</summary>
  private static string PwshPath { get; } = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");

  /// <summary>Runs <paramref name="scriptPath"/> with <paramref name="workspacePath"/> as its
  ///     single argument and returns whether it exited zero together with its output.</summary>
  /// <param name="scriptPath">The script to run.</param>
  /// <param name="workspacePath">The workspace directory passed as the script's argument.</param>
  /// <param name="timeoutSeconds">The script's deadline.</param>
  public static async Task<(bool Ok, string Output)> RunAsync(
      string scriptPath, string workspacePath, int timeoutSeconds)
  {
    ProcessStartInfo start = new(PwshPath)
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    start.ArgumentList.Add("-NoProfile");
    start.ArgumentList.Add("-File");
    start.ArgumentList.Add(scriptPath);
    start.ArgumentList.Add(workspacePath);
    using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(timeoutSeconds));
    try
    {
      using Process? process = Process.Start(start);
      if (process is null)
      {
        return (false, "the script process did not start");
      }

      Task<string> output = process.StandardOutput.ReadToEndAsync(deadline.Token);
      Task<string> error = process.StandardError.ReadToEndAsync(deadline.Token);
      try
      {
        await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        process.Kill(entireProcessTree: true);
        return (false, string.Create(CultureInfo.InvariantCulture, $"the script did not finish within {timeoutSeconds}s"));
      }

      string text = (await output.ConfigureAwait(false)) + (await error.ConfigureAwait(false));
      return (process.ExitCode == 0, FirstLine(text));
    }
    // Named decision (CA1031): a script that cannot start is a failed check, never a run abort.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      return (false, "the script could not run: " + ex.Message);
    }
#pragma warning restore CA1031 // Do not catch general exception types
  }

  /// <summary>The first non-empty line of a script's output, which is its reason.</summary>
  private static string FirstLine(string text) =>
      text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
}
