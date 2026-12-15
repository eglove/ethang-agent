using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL;

/// <summary>Text search over a directory root: recursive, case-insensitive, line-oriented, with
///     the standard exclusions (VCS internals, build output, dependency folders), a binary-file
///     skip, and hard caps on matches, file size, and excerpt length.</summary>
public sealed class DirectContentSearchAccess : IContentSearchAccess
{
  /// <summary>Directory names never searched inside (exact, case-insensitive). A build tree or a
  ///     dependency folder would otherwise drown every real match.</summary>
  private static readonly string[] ExcludedDirectoryNames =
  [
    ".git", ".svn", ".hg",
    "bin", "obj", "node_modules", "packages",
    ".worktrees", ".venv", "__pycache__", ".idea", ".vs", ".vscode",
  ];

  private static readonly EnumerationOptions Listing = new()
  {
    MatchType = MatchType.Simple,
    IgnoreInaccessible = true,
    RecurseSubdirectories = false,
  };

  public Task<Result<ContentSearchResult>> SearchAsync(
      string root,
      string query,
      ContentSearchLimits limits,
      CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(root);
    ArgumentException.ThrowIfNullOrWhiteSpace(query);
    ArgumentNullException.ThrowIfNull(limits);

    if (!Directory.Exists(root))
    {
      return Task.FromResult(Result.Failure<ContentSearchResult>(
          new DomainError("DirectoryNotFound", $"Directory not found: {root}")));
    }

    try
    {
      return Task.FromResult(Result.Success(Walk(root, query, limits, ct)));
    }
    catch (IOException ex)
    {
      return Task.FromResult(Result.Failure<ContentSearchResult>(
          new DomainError("SearchFailed", ex.Message)));
    }
    catch (UnauthorizedAccessException ex)
    {
      return Task.FromResult(Result.Failure<ContentSearchResult>(
          new DomainError("SearchFailed", ex.Message)));
    }
  }

  /// <summary>Walks the tree depth-first in sorted order, pruning excluded directories. The
  ///     truncation flag is set only when a match was found beyond the cap, so a search that
  ///     ends exactly at the cap still reads as complete.</summary>
  private static ContentSearchResult Walk(
      string root, string query, ContentSearchLimits limits, CancellationToken ct)
  {
    List<ContentMatch> matches = [];
    int scanned = 0;
    bool truncated = false;
    Stack<string> pending = new();
    pending.Push(root);

    while (pending.Count > 0 && !truncated)
    {
      ct.ThrowIfCancellationRequested();
      string directory = pending.Pop();

      string[] subdirectories = Directory.GetDirectories(directory, "*", Listing);
      Array.Sort(subdirectories, StringComparer.OrdinalIgnoreCase);
      for (int i = subdirectories.Length - 1; i >= 0; i--)
      {
        if (!IsExcluded(subdirectories[i]))
        {
          pending.Push(subdirectories[i]);
        }
      }

      string[] files = Directory.GetFiles(directory, "*", Listing);
      Array.Sort(files, StringComparer.OrdinalIgnoreCase);
      foreach (string file in files)
      {
        ct.ThrowIfCancellationRequested();
        if (!TryReadText(file, limits, out string text))
        {
          continue;
        }

        scanned++;
        truncated = ScanLines(file, text, query, limits, matches);
        if (truncated)
        {
          break;
        }
      }
    }

    return new ContentSearchResult(matches, scanned, truncated);
  }

  /// <summary>Adds one file's matching lines. Returns true when a match was found beyond the
  ///     cap, which is the only thing that stops the walk early.</summary>
  private static bool ScanLines(
      string file, string text, string query, ContentSearchLimits limits, List<ContentMatch> matches)
  {
    using StringReader reader = new(text);
    int lineNumber = 0;
    while (reader.ReadLine() is { } line)
    {
      lineNumber++;
      if (!line.Contains(query, StringComparison.OrdinalIgnoreCase))
      {
        continue;
      }

      if (matches.Count >= limits.MaxMatches)
      {
        return true;
      }

      matches.Add(new ContentMatch(file, lineNumber, Excerpt(line, query, limits.MaxLineLength)));
    }

    return false;
  }

  /// <summary>Reads one file as text, or reports that it is not text this harness reads. A file
  ///     larger than the cap, a binary file, and a file that cannot be read are all skipped
  ///     rather than failing the search.</summary>
  private static bool TryReadText(string path, ContentSearchLimits limits, out string text)
  {
    text = string.Empty;
    try
    {
      FileInfo info = new(path);
      if (!info.Exists || info.Length > limits.MaxFileBytes)
      {
        return false;
      }

      byte[] bytes = File.ReadAllBytes(path);
      if (TextBytes.Detect(bytes) is not { } encoding)
      {
        return false;
      }

      text = encoding.GetString(bytes);
      if (text.Length > 0 && text[0] == '\uFEFF')
      {
        text = text[1..];
      }

      return true;
    }
    catch (IOException)
    {
      return false;
    }
    catch (UnauthorizedAccessException)
    {
      return false;
    }
  }

  /// <summary>The line as the reader sees it: leading whitespace dropped, and when the line is
  ///     longer than the cap, a window around the match with an ellipsis marking each cut.</summary>
  private static string Excerpt(string line, string query, int maxLength)
  {
    string trimmed = line.TrimStart();
    if (trimmed.Length <= maxLength)
    {
      return trimmed;
    }

    int match = trimmed.IndexOf(query, StringComparison.OrdinalIgnoreCase);
    int start = Math.Max(0, match - (maxLength / 3));
    if (start + maxLength > trimmed.Length)
    {
      start = trimmed.Length - maxLength;
    }

    string window = trimmed.Substring(start, maxLength);
    return (start > 0 ? "\u2026" : string.Empty)
        + window
        + (start + maxLength < trimmed.Length ? "\u2026" : string.Empty);
  }

  /// <summary>True when the directory's own name is an excluded one. Matched as a whole
  ///     segment, so 'obj' never excludes a directory called 'objects'.</summary>
  private static bool IsExcluded(string directory)
  {
    string name = Path.GetFileName(directory);
    return ExcludedDirectoryNames.Contains(name, StringComparer.OrdinalIgnoreCase);
  }
}
