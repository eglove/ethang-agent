using System.Buffers;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL;

/// <summary>Text search over a directory root: recursive, line-oriented, with the standard
///     exclusions (VCS internals, build output, dependency folders), a binary-file skip, and hard
///     caps on matches, file size, and excerpt length. A literal query is matched
///     case-insensitively; a regex query is matched with the compiled pattern the caller built,
///     optionally honouring the <c>.gitignore</c> at the search root.
///     <para>FILES ARE SCANNED IN PARALLEL WITHIN A DIRECTORY and merged in walk order, so the
///     result is the one a sequential walk would produce. Lines are matched as spans and a file
///     is read through one pooled buffer, so a large tree costs no per-line or per-file
///     allocation beyond the matches themselves.</para></summary>
public sealed class DirectContentSearchAccess : IContentSearchAccess
{
  /// <summary>A directory with fewer files than this is scanned on the calling thread: the
  ///     parallel loop's own cost would outweigh the work.</summary>
  private const int ParallelThreshold = 8;

  /// <summary>What a file that was read and matched nothing returns: never mutated.</summary>
  private static readonly List<ContentMatch> NoMatches = [];

  private static readonly EnumerationOptions Listing = new()
  {
    MatchType = MatchType.Simple,
    IgnoreInaccessible = true,
    RecurseSubdirectories = false,
  };

  /// <summary>Finds the first match of one line and returns its index, or -1 when the line
  ///     does not match. A pattern that times out on a line propagates so the search fails with
  ///     a RegexTimeout rather than reporting a line as unmatched.</summary>
  private delegate int LineMatcher(ReadOnlySpan<char> line);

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
      LineMatcher FindMatch,
      string? IncludeFileName,
      GitIgnoreFilter? Ignore,
      ContentSearchLimits Limits);

  /// <summary>The index of the pattern's first match in one line, or -1 when the line does not
  ///     match.</summary>
  private static int IndexOf(Regex pattern, ReadOnlySpan<char> line)
  {
    Regex.ValueMatchEnumerator matches = pattern.EnumerateMatches(line);
    return matches.MoveNext() ? matches.Current.Index : -1;
  }

  /// <summary>Runs one search over the tree, turning an unreadable tree into a SearchFailed
  ///     failure and a pattern that times out into a RegexTimeout failure.</summary>
  private static Task<Result<ContentSearchResult>> RunAsync(SearchSpec spec, CancellationToken ct)
  {
    if (!Directory.Exists(spec.Root))
    {
      return Task.FromResult(Result.Failure<ContentSearchResult>(File.Exists(spec.Root)
          ? new DomainError("PathIsNotDirectory", $"'{spec.Root}' is a file; grep searches a directory - pass the directory that contains it ('{Path.GetDirectoryName(spec.Root)}') instead.")
          : new DomainError("DirectoryNotFound", $"Directory not found: {spec.Root}")));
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
  ///     Returns true when the match cap stopped the scan. Files are scanned in parallel and
  ///     merged in sorted order, so the result is the one a sequential scan would produce; each
  ///     file collects at most one match beyond the remaining budget, which is what makes a
  ///     match past the cap observable.</summary>
  private static bool ScanDirectory(
      string directory, SearchSpec spec, List<ContentMatch> matches, ref int scanned, CancellationToken ct)
  {
    string[] files = Directory.GetFiles(directory, "*", Listing);
    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
    if (files.Length == 0)
    {
      return false;
    }

    int cap = spec.Limits.MaxMatches - matches.Count;
    List<ContentMatch>?[] perFile = new List<ContentMatch>?[files.Length];
    if (files.Length >= ParallelThreshold)
    {
      _ = Parallel.For(0, files.Length, new ParallelOptions { CancellationToken = ct },
          index => perFile[index] = ScanFile(files[index], spec, cap));
    }
    else
    {
      for (int i = 0; i < files.Length; i++)
      {
        perFile[i] = ScanFile(files[i], spec, cap);
      }
    }

    scanned += perFile.Count(found => found is not null);
    return Merge(perFile, spec, matches);
  }

  /// <summary>Scans one file: null when it is excluded or unreadable, otherwise its matches —
  ///     an empty list when the file was read and matched nothing.</summary>
  private static List<ContentMatch>? ScanFile(string file, SearchSpec spec, int cap) =>
      IsIncluded(file, spec.IncludeFileName) && spec.Ignore?.IsIgnoredFile(file) != true
      && TryReadText(file, spec.Limits, out string text)
          ? ScanLines(file, text, spec.FindMatch, spec.Limits, cap)
          : null;

  /// <summary>Adds the per-file matches in walk order and returns true when a match was left
  ///     over past the cap, which is what stops the walk.</summary>
  private static bool Merge(List<ContentMatch>?[] perFile, SearchSpec spec, List<ContentMatch> matches)
  {
    foreach (List<ContentMatch>? found in perFile)
    {
      if (found is null)
      {
        continue;
      }

      foreach (ContentMatch match in found)
      {
        if (matches.Count >= spec.Limits.MaxMatches)
        {
          return true;
        }

        matches.Add(match);
      }
    }

    return false;
  }

  /// <summary>True when the file's own name matches the include glob; a query with no glob
  ///     includes every file.</summary>
  private static bool IsIncluded(string file, string? includeFileName) =>
      includeFileName is null
      || FileSystemName.MatchesSimpleExpression(includeFileName, Path.GetFileName(file), ignoreCase: true);

  /// <summary>Collects one file's matching lines, at most <paramref name="cap"/> plus one so a
  ///     match past the cap is observable. Lines are matched as spans: only a matching line
  ///     allocates its excerpt.</summary>
  private static List<ContentMatch> ScanLines(
      string file, string text, LineMatcher findMatch, ContentSearchLimits limits, int cap)
  {
    List<ContentMatch>? matches = null;
    int lineNumber = 0;
    foreach (ReadOnlySpan<char> line in text.AsSpan().EnumerateLines())
    {
      lineNumber++;
      int index = findMatch(line);
      if (index < 0)
      {
        continue;
      }

      matches ??= [];
      matches.Add(new ContentMatch(file, lineNumber, Excerpt(line, index, limits.MaxLineLength)));
      if (matches.Count > cap)
      {
        break;
      }
    }

    return matches ?? NoMatches;
  }

  /// <summary>Reads one file as text through one pooled buffer, or reports that it is not text
  ///     this harness reads. A file larger than the cap, a binary file, and a file that cannot
  ///     be read are all skipped rather than failing the search.</summary>
  private static bool TryReadText(string path, ContentSearchLimits limits, out string text)
  {
    text = string.Empty;
    try
    {
      using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read,
          bufferSize: 1, FileOptions.SequentialScan);
      long length = stream.Length;
      if (length > limits.MaxFileBytes)
      {
        return false;
      }

      if (length == 0)
      {
        return true;
      }

      byte[] buffer = ArrayPool<byte>.Shared.Rent((int)length);
      try
      {
        int read = 0;
        while (read < length)
        {
          int chunk = stream.Read(buffer, read, (int)length - read);
          if (chunk == 0)
          {
            break;
          }

          read += chunk;
        }

        ReadOnlySpan<byte> bytes = buffer.AsSpan(0, read);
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
      finally
      {
        ArrayPool<byte>.Shared.Return(buffer);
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
  }

  /// <summary>The line as the reader sees it: leading whitespace dropped, and when the line is
  ///     longer than the cap, a window around the match with an ellipsis marking each cut.</summary>
  private static string Excerpt(ReadOnlySpan<char> line, int matchIndex, int maxLength)
  {
    ReadOnlySpan<char> trimmed = line.TrimStart();
    int index = Math.Max(0, matchIndex - (line.Length - trimmed.Length));
    if (trimmed.Length <= maxLength)
    {
      return trimmed.ToString();
    }

    int start = Math.Max(0, index - (maxLength / 3));
    if (start + maxLength > trimmed.Length)
    {
      start = trimmed.Length - maxLength;
    }

    ReadOnlySpan<char> window = trimmed.Slice(start, maxLength);
    ReadOnlySpan<char> prefix = start > 0 ? "\u2026".AsSpan() : [];
    ReadOnlySpan<char> suffix = start + maxLength < trimmed.Length ? "\u2026".AsSpan() : [];
    return string.Concat(prefix, window, suffix);
  }

  /// <summary>The <c>.gitignore</c> at the search root when one exists and the caller asked for
  ///     it. Paths are tested relative to that root with forward slashes; a directory is tested
  ///     with a trailing slash so a directory-only pattern matches it. A <c>.gitignore</c> that
  ///     cannot be read leaves the search unfiltered rather than failing it.</summary>
  private sealed class GitIgnoreFilter
  {
    /// <summary>Compiling a rule costs a regex compilation each, so a filter is kept per
    ///     .gitignore file and reused while the file's timestamp and size are unchanged. The
    ///     cache is bounded: a search in a new workspace clears it rather than growing it.</summary>
    private const int CacheCapacity = 32;

    private static readonly Lock CacheGate = new();
    private static readonly Dictionary<string, (DateTime Written, long Length, GitIgnoreFilter Filter)> Cache = [];

    /// <summary>Characters that can make a rule match text it does not literally contain: the
    ///     glob wildcards, the character-class brackets, the regex metacharacters the library
    ///     leaves unescaped, and the path separator — a separator next to <c>**</c> is optional,
    ///     so a run that spans one is not a literal every match must contain. A run of
    ///     characters outside this set is such a literal.</summary>
    private const string Metacharacters = "*?[](){}|^$\\/";

    private readonly Ignore.Ignore _ignore;
    private readonly string _root;
    private readonly string _rootPrefix;
    private readonly string[] _fileLiterals;

    private GitIgnoreFilter(Ignore.Ignore ignore, string root, string[] fileLiterals)
    {
      _ignore = ignore;
      _root = root;
      _rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
      _fileLiterals = fileLiterals;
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
        FileInfo info = new(file);
        lock (CacheGate)
        {
          if (Cache.TryGetValue(file, out (DateTime Written, long Length, GitIgnoreFilter Filter) cached)
              && cached.Written == info.LastWriteTimeUtc && cached.Length == info.Length)
          {
            return cached.Filter;
          }
        }

        string[] rules = File.ReadAllLines(file);
        Ignore.Ignore ignore = new();
        _ = ignore.Add(rules);
        GitIgnoreFilter built = new(ignore, root, FileLiterals(rules));
        lock (CacheGate)
        {
          if (Cache.Count >= CacheCapacity)
          {
            Cache.Clear();
          }

          Cache[file] = (info.LastWriteTimeUtc, info.Length, built);
        }

        return built;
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

    /// <summary>True when the file is ignored. Every rule is evaluated by the library, except
    ///     that a file whose path contains none of the literals the rules require cannot match
    ///     any of them and is answered without asking it. An empty literal set means a rule can
    ///     match anything, so the prefilter is off and every file is asked of the library.</summary>
    public bool IsIgnoredFile(string path)
    {
      string relative = Relative(path);
      return (_fileLiterals.Length == 0 || CouldMatchFile(relative)) && _ignore.IsIgnored(relative);
    }

    public bool IsIgnoredDirectory(string path) =>
        _ignore.IsIgnored(Relative(path) + Path.AltDirectorySeparatorChar);

    /// <summary>The path relative to the search root with forward slashes. Enumeration yields
    ///     paths under the root, so the prefix slice is the common case and the general
    ///     relative-path calculation is the fallback.</summary>
    private string Relative(string path)
    {
      string relative = path.StartsWith(_rootPrefix, StringComparison.OrdinalIgnoreCase)
          ? path[_rootPrefix.Length..]
          : Path.GetRelativePath(_root, path);
      return relative.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>True when some file rule could match the path: its path contains a literal the
    ///     rule requires. An empty literal set means a rule can match anything, so every file
    ///     is asked of the library.</summary>
    private bool CouldMatchFile(string relative)
    {
      for (int i = 0; i < _fileLiterals.Length; i++)
      {
        if (relative.Contains(_fileLiterals[i], StringComparison.OrdinalIgnoreCase))
        {
          return true;
        }
      }

      return false;
    }

    /// <summary>The literal runs the file rules require, one per rule. A rule that can match
    ///     without any literal — a bare wildcard — yields an empty set, which disables the
    ///     prefilter. Directory-only rules are skipped: the walk prunes their directories
    ///     before any file inside is tested.</summary>
    private static string[] FileLiterals(string[] rules)
    {
      HashSet<string> literals = [];
      foreach (string raw in rules)
      {
        string rule = RuleText(raw);
        if (rule.Length == 0 || rule[^1] == Path.AltDirectorySeparatorChar)
        {
          continue;
        }

        string literal = LongestLiteral(rule);
        if (literal.Length == 0)
        {
          return [];
        }

        _ = literals.Add(literal);
      }

      return [.. literals];
    }

    /// <summary>A rule line with its comment, negation, escapes, and trailing spaces removed,
    ///     or empty when the line is not a rule.</summary>
    private static string RuleText(string raw)
    {
      string rule = raw.Trim();
      if (rule.Length == 0 || rule[0] == '#')
      {
        return string.Empty;
      }

      if (rule[0] == '!' || rule.StartsWith("\\!", StringComparison.Ordinal)
          || rule.StartsWith("\\#", StringComparison.Ordinal))
      {
        rule = rule[1..];
      }

      // A trailing space is not part of the pattern unless it is escaped.
      return rule.EndsWith("\\ ", StringComparison.Ordinal) ? rule : rule.TrimEnd();
    }

    /// <summary>The index just past the character class starting at <paramref name="start"/>,
    ///     or the rule's length when the class is unterminated. The class's members are
    ///     alternatives, never a sequence a match must contain.</summary>
    private static int SkipClass(string rule, int start)
    {
      int i = start + 1;
      if (i < rule.Length && (rule[i] == '!' || rule[i] == '^'))
      {
        i++;
      }

      if (i < rule.Length && rule[i] == ']')
      {
        i++;
      }

      while (i < rule.Length && rule[i] != ']')
      {
        i += rule[i] == '\\' ? 2 : 1;
      }

      return Math.Min(i + 1, rule.Length);
    }

    /// <summary>The longest run of characters in a rule that are matched literally, or empty
    ///     when the rule has no such run.</summary>
    private static string LongestLiteral(string rule)
    {
      string best = string.Empty;
      StringBuilder run = new();
      int i = 0;
      while (i < rule.Length)
      {
        char c = rule[i];
        if (c == '\\' && i + 1 < rule.Length)
        {
          _ = run.Append(rule[i + 1]);
          i += 2;
          continue;
        }

        if (c == '[')
        {
          best = KeepLonger(best, run);
          i = SkipClass(rule, i);
          continue;
        }

        if (Metacharacters.Contains(c, StringComparison.Ordinal))
        {
          best = KeepLonger(best, run);
        }
        else
        {
          _ = run.Append(c);
        }

        i++;
      }

      return KeepLonger(best, run);
    }

    /// <summary>The longer of the best run so far and the current one, with the current run
    ///     cleared.</summary>
    private static string KeepLonger(string best, StringBuilder run)
    {
      string longer = run.Length > best.Length ? run.ToString() : best;
      _ = run.Clear();
      return longer;
    }
  }
}
