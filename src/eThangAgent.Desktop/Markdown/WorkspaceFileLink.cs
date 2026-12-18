using System.Globalization;

namespace eThangAgent.Desktop.Markdown;

/// <summary>A link target that names a file inside the workspace: the file's absolute path and
///     the 1-based line the link points at, or null when it names the file alone.
///     <para>THE GATE IS THE WORKSPACE ROOT. A target resolves only when it names an existing
///     file under the root: a path that climbs out of the workspace, a missing file, and any
///     scheme other than <c>file</c> are refused before anything is opened.</para></summary>
/// <param name="FullPath">The absolute path of the file the link names.</param>
/// <param name="Line">The 1-based line the link points at, or null for the file alone.</param>
internal sealed record WorkspaceFileLink(string FullPath, int? Line)
{
  /// <summary>Resolves a link target against a workspace root.
  ///     <para>A workspace-relative path (<c>src/App.cs</c>), an absolute path inside the
  ///     workspace, and a <c>file:</c> URI pointing inside it all resolve. A <c>#L12</c> or
  ///     <c>#12</c> fragment names a line; any other fragment is ignored. Percent-encoding is
  ///     decoded, so a path with a space resolves in either written form.</para></summary>
  /// <param name="url">The link target as the markdown carried it.</param>
  /// <param name="workspaceRoot">The absolute workspace root the link resolves against.</param>
  /// <param name="link">The resolved file and line when the target names one.</param>
  /// <returns>True when the target names an existing file inside the workspace.</returns>
  internal static bool TryParse(string? url, string? workspaceRoot, out WorkspaceFileLink link)
  {
    link = null!;
    if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(workspaceRoot))
    {
      return false;
    }

    string target = url.Trim();
    int hash = target.IndexOf('#', StringComparison.Ordinal);
    string pathPart = hash >= 0 ? target[..hash] : target;
    string fragment = hash >= 0 ? target[(hash + 1)..] : string.Empty;
    if (pathPart.Length == 0)
    {
      return false;
    }

    if (!TryResolvePath(pathPart, workspaceRoot, out string fullPath))
    {
      return false;
    }

    try
    {
      if (!File.Exists(fullPath))
      {
        return false;
      }
    }
    catch (IOException)
    {
      return false;
    }
    catch (UnauthorizedAccessException)
    {
      return false;
    }

    link = new WorkspaceFileLink(fullPath, ParseLine(fragment));
    return true;
  }

  /// <summary>The absolute path a target names, or false when it leaves the workspace, names
  ///     another scheme, or is not a path at all.</summary>
  /// <param name="pathPart">The target with any fragment removed.</param>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="fullPath">The resolved absolute path.</param>
  private static bool TryResolvePath(string pathPart, string workspaceRoot, out string fullPath)
  {
    fullPath = string.Empty;
    string decoded = Uri.UnescapeDataString(pathPart);
    string candidate;
    if (IsDrivePath(decoded))
    {
      candidate = decoded;
    }
    else if (Uri.TryCreate(decoded, UriKind.Absolute, out Uri? absolute))
    {
      if (absolute.Scheme != Uri.UriSchemeFile)
      {
        return false;
      }

      candidate = absolute.LocalPath;
    }
    else
    {
      candidate = decoded;
    }

    try
    {
      string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
      string resolved = Path.GetFullPath(Path.IsPathRooted(candidate)
          ? candidate
          : Path.Combine(root, candidate));
      string prefix = root + Path.DirectorySeparatorChar;
      if (!resolved.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
      {
        return false;
      }

      fullPath = resolved;
      return true;
    }
    catch (ArgumentException)
    {
      return false;
    }
    catch (NotSupportedException)
    {
      return false;
    }
    catch (PathTooLongException)
    {
      return false;
    }
  }

  /// <summary>True when the target starts with a drive letter, which is a path rather than a
  ///     one-letter URI scheme.</summary>
  /// <param name="target">The decoded target.</param>
  private static bool IsDrivePath(string target) =>
      target.Length >= 2 && char.IsLetter(target[0]) && target[1] == ':';

  /// <summary>The line a fragment names, or null when it names none.</summary>
  /// <param name="fragment">The text after the link's '#'.</param>
  private static int? ParseLine(string fragment)
  {
    if (fragment.Length == 0)
    {
      return null;
    }

    string digits = fragment[0] is 'L' or 'l' ? fragment[1..] : fragment;
    return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int line)
        && line > 0
        ? line
        : null;
  }
}
