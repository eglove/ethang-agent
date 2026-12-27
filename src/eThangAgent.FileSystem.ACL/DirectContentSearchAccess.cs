using System.IO.Enumeration;
using System.Text.RegularExpressions;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL;

/// <summary>Text search over a directory root: recursive, line-oriented, with the standard
///     exclusions (VCS internals, build output, dependency folders), a binary-file skip, and hard
///     caps on matches, file size, and excerpt length. A literal query is matched
///     case-insensitively; a regex query is matched with the compiled pattern the caller built,
///     optionally honouring the <c>.gitignore</c> at the search root.</summary>
public sealed class DirectContentSearchAccess : IContentSearchAccess
{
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

    SearchSpec spec = new(root, line => line.IndexOf(query, StringComparison.OrdinalIgnoreCase),
        IncludeFileName: null, Ignore: null, limits);
    return RunAsync(spec, ct);
  }

  public Task<Result<ContentSearchResult>> SearchRegexAsync(
      string root,
      ContentRegexQuery query,
      ContentSearchLimits limits,
      CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(root);
    ArgumentNullException.ThrowIfNull(query);
    ArgumentNullException.ThrowIfNull(limits);

    SearchSpec spec = new(root, line => IndexOf(query.Pattern, line), query.IncludeFileName,
        GitIgnoreFilter.Load(root, query.RespectGitignore), limits);
    return RunAsync(spec, ct);
  }

  /// <summary>One search's parameters, kept together so the walk passes one value rather than
  ///     six.</summary>
  private sealed record SearchSpec(
      string Root,
      Func<string, int> FindMatch,
      string? IncludeFileName,
      GitIgnoreFilter? Ignore,
      ContentSearchLimits Limits);

  /// <summary>The index of the pattern's first match in one line, or -1 when the line does not
  ///     match. A pattern that times out on a line propagates so the search fails with a
  ///     RegexTimeout rather than reporting a line as unmatched.</summary>
  private static int IndexOf(Regex pattern, string line)
  {
    Match match = pattern.Match(line);
    return match.Success ? match.Index : -1;
  }

  /// <summary>Runs one search over the tree, turning an unreadable tree into a SearchFailed
  ///     failure and a pattern that times out into a RegexTimeout failure.</summary>
  private static Task<Result<ContentSearchResult>> RunAsync(SearchSpec spec, CancellationToken ct)
  {
    if (!Directory.Exists(spec.Root))
    {
      return Task.FromResult(Result.Failure<ContentSearchResult>(
          new DomainError("DirectoryNotFound", $"Directory not found: {spec.Root}")));
    }

    try
    {
      return Task.FromResult(Result.Success(Walk(spec, ct)));
    }
    catch (RegexMatchTimeoutException)
    {
      return Task.FromResult(Result.Failure<ContentSearchResult>(
          new DomainError("RegexTimeout",
              "the pattern took too long to match a line; simplify it or make it more specific")));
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
  private static ContentSearchResult Walk(SearchSpec spec, CancellationToken ct)
  {
    List<ContentMatch> matches = [];
    int scanned = 0;
    bool truncated = false;
    Stack<string> pending = new();
    pending.Push(spec.Root);

    while (pending.Count > 0 && !truncated)
    {
      ct.ThrowIfCancellationRequested();
      string directory = pending.Pop();
      PushSubdirectories(directory, spec, pending);
      truncated = ScanDirectory(directory, spec, matches, ref scanned, ct);
    }

    return new ContentSearchResult(matches, scanned, truncated);
  }

  /// <summary>Queues one directory's subdirectories, skipping the excluded ones. Pushed in
  ///     reverse sorted order so the stack pops them in sorted order.</summary>
  private static void PushSubdirectories(string directory, SearchSpec spec, Stack<string> pending)
  {
    string[] subdirectories = Directory.GetDirectories(directory, "*", Listing);
    Array.Sort(subdirectories, StringComparer.OrdinalIgnoreCase);
    for (int i = subdirectories.Length - 1; i >= 0; i--)
    {
      if (!WorkspaceTreeExclusions.IsExcluded(subdirectories[i])
          && spec.Ignore?.IsIgnoredDirectory(subdirectories[i]) != true)
      {
        pending.Push(subdirectories[i]);
      }
    }
  }

  /// <summary>Reads one directory's files in sorted order and collects their matching lines.
  ///     Returns true when the match cap stopped the scan.</summary>
  private static bool ScanDirectory(
      string directory, SearchSpec spec, List<ContentMatch> matches, ref int scanned, CancellationToken ct)
  {
    string[] files = Directory.GetFiles(directory, "*", Listing);
    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
    foreach (string file in files)
    {
      ct.ThrowIfCancellationRequested();
      if (!IsIncluded(file, spec.IncludeFileName) || spec.Ignore?.IsIgnoredFile(file) == true
          || !TryReadText(file, spec.Limits, out string text))
      {
        continue;
      }

      scanned++;
      if (ScanLines(file, text, spec.FindMatch, spec.Limits, matches))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>True when the file's own name matches the include glob; a query with no glob
  ///     includes every file.</summary>
  private static bool IsIncluded(string file, string? includeFileName) =>
      includeFileName is null
      || FileSystemName.MatchesSimpleExpression(includeFileName, Path.GetFileName(file), ignoreCase: true);

  /// <summary>Adds one file's matching lines. Returns true when a match was found beyond the
  ///     cap, which is the only thing that stops the walk early.</summary>
  private static bool ScanLines(
      string file, string text, Func<string, int> findMatch, ContentSearchLimits limits,
      List<ContentMatch> matches)
  {
    using StringReader reader = new(text);
    int lineNumber = 0;
    while (reader.ReadLine() is { } line)
    {
      lineNumber++;
      int index = findMatch(line);
      if (index < 0)
      {
        continue;
      }

      if (matches.Count >= limits.MaxMatches)
      {
        return true;
      }

      matches.Add(new ContentMatch(file, lineNumber, Excerpt(line, index, limits.MaxLineLength)));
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
  private static string Excerpt(string line, int matchIndex, int maxLength)
  {
    string trimmed = line.TrimStart();
    int index = Math.Max(0, matchIndex - (line.Length - trimmed.Length));
    if (trimmed.Length <= maxLength)
    {
      return trimmed;
    }

    int start = Math.Max(0, index - (maxLength / 3));
    if (start + maxLength > trimmed.Length)
    {
      start = trimmed.Length - maxLength;
    }

    string window = trimmed.Substring(start, maxLength);
    return (start > 0 ? "\u2026" : string.Empty)
        + window
        + (start + maxLength < trimmed.Length ? "\u2026" : string.Empty);
  }

  /// <summary>The <c>.gitignore</c> at the search root when one exists and the caller asked for
  ///     it. Paths are tested relative to that root with forward slashes; a directory is tested
  ///     with a trailing slash so a directory-only pattern matches it. A <c>.gitignore</c> that
  ///     cannot be read leaves the search unfiltered rather than failing it.</summary>
  private sealed class GitIgnoreFilter
  {
    private readonly Ignore.Ignore _ignore;
    private readonly string _root;

    private GitIgnoreFilter(Ignore.Ignore ignore, string root)
    {
      _ignore = ignore;
      _root = root;
    }

    public static GitIgnoreFilter? Load(string root, bool respectGitignore)
    {
      if (!respectGitignore)
      {
        return null;
      }

      string file = Path.Combine(root, ".gitignore");
      if (!File.Exists(file))
      {
        return null;
      }

      try
      {
        Ignore.Ignore ignore = new();
        _ = ignore.Add(File.ReadAllLines(file));
        return new GitIgnoreFilter(ignore, root);
      }
      catch (IOException)
      {
        return null;
      }
      catch (UnauthorizedAccessException)
      {
        return null;
      }
    }

    public bool IsIgnoredFile(string path) => _ignore.IsIgnored(Relative(path));

    public bool IsIgnoredDirectory(string path) =>
        _ignore.IsIgnored(Relative(path) + Path.AltDirectorySeparatorChar);

    private string Relative(string path) =>
        Path.GetRelativePath(_root, path).Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
  }
}
