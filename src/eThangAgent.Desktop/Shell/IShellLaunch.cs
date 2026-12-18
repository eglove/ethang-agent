using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Shell;

/// <summary>The OS shell's two acts on a file: showing it in Explorer and opening it with the
///     program Windows associates with its type.
///     <para>THE SEAM EXISTS SO A TEST NEVER LAUNCHES ANYTHING: the desktop's implementation is
///     the only one that starts a process, and a test supplies its own.</para></summary>
internal interface IShellLaunch
{
  /// <summary>Opens Explorer with the file selected.</summary>
  /// <param name="fullPath">The absolute path of the file.</param>
  /// <returns>Success when the shell was asked; a refusal naming why it was not.</returns>
  Result<bool> OpenInExplorer(string fullPath);

  /// <summary>Opens the file with the program Windows associates with its type.</summary>
  /// <param name="fullPath">The absolute path of the file.</param>
  /// <returns>Success when the shell was asked; a refusal naming why it was not.</returns>
  Result<bool> OpenWithDefaultProgram(string fullPath);
}
