using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>One script file a workflow directory holds: where it is and what it says.
///     <para>THE TEXT TRAVELS WITH THE PATH because the catalog has to announce the script's own
///     header and compile it, and a reader that returned only paths would make every caller
///     re-read every file.</para></summary>
/// <param name="Path">The absolute file path.</param>
/// <param name="Text">The script's exact text.</param>
public sealed record WorkflowScriptFile(string Path, string Text);

/// <summary>What one directory scan produced: the scripts it found and the faults it hit.
///     <para>A FAULT IS A DIAGNOSTIC, NOT A FAILURE. One unreadable file must not blank the
///     catalog, for the same reason one unreadable skill must not blank the skill listing.
///     </para></summary>
/// <param name="Files">The scripts the directory holds, in name order.</param>
/// <param name="Diagnostics">What could not be read, in scan order.</param>
public sealed record WorkflowScriptDirectoryLoad(
    IReadOnlyList<WorkflowScriptFile> Files,
    IReadOnlyList<string> Diagnostics);

/// <summary>Reads the workflow scripts one configured directory holds.
///     <para>THE SEAM TAKES A DIRECTORY AND RETURNS TEXT. Which file-system calls that needs,
///     and what counts as a script, stay behind the ACL, so the catalog that resolves shadowing
///     and compiles never learns how a file is found.</para></summary>
public interface IWorkflowScriptSource
{
  /// <summary>Lists every script under <paramref name="directoryPath"/>.</summary>
  /// <param name="directoryPath">The configured directory.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowScriptDirectoryLoad>> ListAsync(string directoryPath,
      CancellationToken ct = default);
}
