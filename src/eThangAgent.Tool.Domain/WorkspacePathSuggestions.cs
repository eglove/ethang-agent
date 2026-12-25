namespace eThangAgent.ToolDomain;

/// <summary>Nearest existing workspace paths for a path that does not exist: the answer a
///     missing-file error carries so the next call is the right one instead of a guess at the
///     directory. Matching is by file name; candidates are ranked by how many directory
///     segments they share with the missing path. The walk is bounded and skips build output,
///     so an error costs milliseconds.</summary>
public static class WorkspacePathSuggestions
{
  private const int MaxSuggestions = 5;
  private const int MaxFilesScanned = 20000;

  private static readonly string[] SkippedDirectories =
      ["bin", "obj", ".git", "node_modules", ".vs", "artifacts", "dist", "target"];

  /// <summary>Up to <paramref name="max"/> workspace-relative paths whose file name matches
  ///     the missing path's, best match first; empty when the workspace holds none or the root
  ///     is unusable.</summary>
  public static IReadOnlyList<string> Nearest(string workspaceRoot, string missingPath, int max = MaxSuggestions)
  {
    bool usable = !string.IsNullOrWhiteSpace(workspaceRoot)
        && !string.IsNullOrWhiteSpace(missingPath)
        && max >= 1;
    return !usable || !TrySplit(workspaceRoot, missingPath, out string fileName, out string missingDirectory)
        ? []
        : [.. Candidates(workspaceRoot, fileName, missingDirectory)
            .OrderByDescending(candidate => candidate.Shared)
            .ThenBy(candidate => candidate.Relative, StringComparer.Ordinal)
            .Take(max)
            .Select(candidate => candidate.Relative)];
  }

  /// <summary>The missing path's file name and directory, or false when the path is not a
  ///     usable path at all.</summary>
  private static bool TrySplit(string workspaceRoot, string missingPath, out string fileName, out string missingDirectory)
  {
    try
    {
      string full = Path.IsPathRooted(missingPath)
          ? Path.GetFullPath(missingPath)
          : Path.GetFullPath(Path.Combine(workspaceRoot, missingPath));
      fileName = Path.GetFileName(full);
      missingDirectory = Path.GetDirectoryName(full) ?? string.Empty;
    }
    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
    {
      fileName = string.Empty;
      missingDirectory = string.Empty;
      return false;
    }

    return fileName.Length > 0;
  }

  /// <summary>Every workspace file carrying the missing name, with how many trailing
  ///     directory segments it shares with the directory the caller named.</summary>
  private static IEnumerable<(string Relative, int Shared)> Candidates(
      string workspaceRoot, string fileName, string missingDirectory)
  {
    foreach (string file in EnumerateWorkspaceFiles(workspaceRoot))
    {
      if (!string.Equals(Path.GetFileName(file), fileName, StringComparison.OrdinalIgnoreCase))
      {
        continue;
      }

      yield return (Relative(workspaceRoot, file),
          SharedSegments(missingDirectory, Path.GetDirectoryName(file) ?? string.Empty));
    }
  }

  /// <summary>Every file under the root, skipping build output and bounded so a huge tree
  ///     cannot turn an error message into a stall.</summary>
  private static IEnumerable<string> EnumerateWorkspaceFiles(string workspaceRoot)
  {
    Stack<string> pending = new();
    pending.Push(workspaceRoot);
    int scanned = 0;
    while (pending.Count > 0 && scanned < MaxFilesScanned)
    {
      string directory = pending.Pop();
      string[] files;
      string[] children;
      try
      {
        files = Directory.GetFiles(directory);
        children = Directory.GetDirectories(directory);
      }
      catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
      {
        continue;
      }

      foreach (string file in files)
      {
        scanned++;
        yield return file;
      }

      foreach (string child in children.Where(child => !IsSkipped(child)))
      {
        pending.Push(child);
      }
    }
  }

  private static bool IsSkipped(string directory) =>
      SkippedDirectories.Contains(Path.GetFileName(directory), StringComparer.OrdinalIgnoreCase);

  private static string Relative(string workspaceRoot, string file)
  {
    string relative = Path.GetRelativePath(workspaceRoot, file);
    return relative.Replace('\\', '/');
  }

  /// <summary>How many leading directory segments the two paths share, so a candidate under
  ///     the directory the caller named outranks one elsewhere in the tree.</summary>
  private static int SharedSegments(string left, string right)
  {
    string[] a = left.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
    string[] b = right.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
    int shared = 0;
    while (shared < a.Length && shared < b.Length
        && string.Equals(a[shared], b[shared], StringComparison.OrdinalIgnoreCase))
    {
      shared++;
    }

    return shared;
  }
}
