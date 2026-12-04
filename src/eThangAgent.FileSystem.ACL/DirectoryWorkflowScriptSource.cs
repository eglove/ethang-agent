using System.Security;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

// Named decision (CA1849): workflow script files are small and local; sync APIs inside the
// async tool wrapper keep the code simple without meaningful blocking.
#pragma warning disable CA1849 // Call async methods when in an async method

namespace eThangAgent.FileSystem.ACL;

/// <summary>File-system adapter for <see cref="IWorkflowScriptSource"/>: reads the C# scripts one
///     configured workflow directory holds.
///     <para>ONE FILE IS ONE SCRIPT. A workflow directory is flat - every <c>*.cs</c> file
///     directly inside it is a script - because a nested tree would make a script's name depend
///     on where it sits, and a name is what shadows another.
///     </para>
///     <para>EXPECTED I/O FAILURES DEGRADE. One unreadable file becomes a diagnostic, so the
///     other scripts in the directory are still listed; a directory that cannot be scanned at
///     all is a named failure, because nothing in it can be read either way.</para>
///     <para>HIDDEN FILES ARE SKIPPED SILENTLY, matching the skill source: a leading dot is
///     working data, not a script.</para></summary>
public sealed class DirectoryWorkflowScriptSource : IWorkflowScriptSource
{
  /// <summary>The extension a workflow script carries.</summary>
  private const string Extension = ".cs";

  /// <summary>Lists every script directly inside <paramref name="directoryPath"/>, in name
  ///     order.</summary>
  /// <param name="directoryPath">The configured directory.</param>
  /// <param name="ct">Cancellation.</param>
  public Task<Result<WorkflowScriptDirectoryLoad>> ListAsync(string directoryPath,
      CancellationToken ct = default)
  {
    if (!Directory.Exists(directoryPath))
    {
      return Task.FromResult(Result.Failure<WorkflowScriptDirectoryLoad>(
          new DomainError("DirectoryNotFound",
              $"workflow directory does not exist: {directoryPath}")));
    }

    try
    {
      return Task.FromResult(Scan(directoryPath));
    }
    catch (IOException ex)
    {
      return Task.FromResult(Failed(directoryPath, ex));
    }
    catch (UnauthorizedAccessException ex)
    {
      return Task.FromResult(Failed(directoryPath, ex));
    }
    catch (SecurityException ex)
    {
      return Task.FromResult(Failed(directoryPath, ex));
    }
  }

  /// <summary>Reads every visible script in one directory, collecting unreadable files as
  ///     diagnostics.</summary>
  /// <param name="directoryPath">The directory to scan.</param>
  private static Result<WorkflowScriptDirectoryLoad> Scan(string directoryPath)
  {
    List<WorkflowScriptFile> files = [];
    List<string> diagnostics = [];
    foreach (string path in Directory.EnumerateFiles(directoryPath)
        .Where(path => string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
        .Where(path => !Path.GetFileName(path).StartsWith('.', StringComparison.Ordinal))
        .OrderBy(path => path, StringComparer.Ordinal))
    {
      string? text = Read(path, diagnostics);
      if (text is not null)
      {
        files.Add(new WorkflowScriptFile(path, text));
      }
    }

    return Result.Success(new WorkflowScriptDirectoryLoad(files, diagnostics));
  }

  /// <summary>The file's text, or null when it could not be read - in which case the reason is
  ///     added to <paramref name="diagnostics"/>.
  ///     <para>A BLANK FILE IS A SCRIPT THAT DOES NOT COMPILE, not an unreadable one: it is
  ///     listed so its author sees it, and the compiler says what is wrong with it.</para>
  ///     </summary>
  /// <param name="path">The file to read.</param>
  /// <param name="diagnostics">Where a read failure is recorded.</param>
  private static string? Read(string path, List<string> diagnostics)
  {
    try
    {
      return File.ReadAllText(path);
    }
    catch (IOException ex)
    {
      diagnostics.Add($"invalid workflow script {path}: {ex.Message}");
      return null;
    }
    catch (UnauthorizedAccessException ex)
    {
      diagnostics.Add($"invalid workflow script {path}: {ex.Message}");
      return null;
    }
  }

  /// <summary>The named failure a directory that cannot be scanned at all earns.</summary>
  /// <param name="directoryPath">The directory.</param>
  /// <param name="ex">What went wrong.</param>
  private static Result<WorkflowScriptDirectoryLoad> Failed(string directoryPath, Exception ex) =>
      Result.Failure<WorkflowScriptDirectoryLoad>(new DomainError("DirectoryLoadFailed",
          $"workflow directory could not be scanned: {directoryPath}: {ex.Message}"));
}
#pragma warning restore CA1849 // Call async methods when in an async method
