using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Opening one of the workspace's files in the Files tab: the one path every internal
///     link takes - a markdown link, the git view's heading, and a workspace UI's navigation
///     seam.</summary>
internal sealed partial class MainViewModel
{
  /// <summary>Opens a file in the Files tab, selecting it and revealing the line when one is
  ///     named.
  ///     <para>THE ACT IS MARSHALLED TO THE UI THREAD: selecting the view and showing the file
  ///     write properties the window binds to, and a workspace UI may ask from a background
  ///     turn.</para></summary>
  /// <param name="path">The file's path: absolute, or relative to the workspace root.</param>
  /// <param name="line">The 1-based line to reveal, or null to show the top.</param>
  /// <returns>True when the file was opened; a refusal naming why it was not.</returns>
  internal Task<Result<bool>> OpenFileAsync(string path, int? line = null)
  {
    if (string.IsNullOrWhiteSpace(path))
    {
      return Task.FromResult(Result.Failure<bool>(new DomainError("InvalidParameterValue",
          "a file link needs a path.")));
    }

    if (WorkspaceRoot is null)
    {
      return Task.FromResult(Result.Failure<bool>(new DomainError("NoWorkspace",
          "this window is not bound to a workspace.")));
    }

    if (Workbench is not { } workbench)
    {
      return Task.FromResult(Result.Failure<bool>(new DomainError("NoWorkbench",
          "this window has no workbench to show a file in.")));
    }

    TaskCompletionSource<Result<bool>> completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    _uiMarshal(() => _ = OpenFileOnUiAsync(workbench, path, line, completion));
    return completion.Task;
  }

  /// <summary>Selects the Files view and opens the file, on the UI thread.</summary>
  /// <param name="workbench">The workbench the window is showing.</param>
  /// <param name="path">The file's path.</param>
  /// <param name="line">The 1-based line to reveal, or null.</param>
  /// <param name="completion">What the awaiting caller reads.</param>
  private static async Task OpenFileOnUiAsync(WorkbenchViewModel workbench, string path,
      int? line, TaskCompletionSource<Result<bool>> completion)
  {
    try
    {
      // THE VIEW SWITCHES ONLY FOR A FILE THAT OPENED: a link naming a file the workspace
      // does not hold leaves the reader on the tab they were on.
      bool opened = await workbench.Files.OpenFileAsync(path, line).ConfigureAwait(true);
      if (opened)
      {
        workbench.Select(WorkspaceView.Files);
      }

      _ = completion.TrySetResult(opened
          ? Result.Success(true)
          : Result.Failure<bool>(new DomainError("FileNotFound",
              "'" + path + "' is not a file in this workspace.")));
    }
    // Named decision (CA1031): a fault in a marshalled act is reported to the awaiting caller
    // rather than left unobserved on the dispatcher.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
#pragma warning restore CA1031
    {
      _ = completion.TrySetException(ex);
    }
  }
}
