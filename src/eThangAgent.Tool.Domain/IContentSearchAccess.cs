using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Bounds on one content search: how many matching lines it returns, how large a file
///     it is willing to read, and how much of a matching line it carries back.</summary>
public sealed record ContentSearchLimits
{
  /// <summary>Programmer-error guard: every bound is positive.</summary>
  /// <param name="maxMatches">The most matching lines one search returns.</param>
  /// <param name="maxFileBytes">Files larger than this are skipped, not read.</param>
  /// <param name="maxLineLength">The longest excerpt a match carries.</param>
  public ContentSearchLimits(int maxMatches, long maxFileBytes, int maxLineLength)
  {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMatches);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLineLength);
    MaxMatches = maxMatches;
    MaxFileBytes = maxFileBytes;
    MaxLineLength = maxLineLength;
  }

  /// <summary>The bounds a reader's search uses when it names none: 200 matching lines, files up
  ///     to 1 MB, and 400 characters of a matching line.</summary>
  public static ContentSearchLimits Default { get; } = new(200, 1024 * 1024, 400);

  /// <summary>The most matching lines one search returns.</summary>
  public int MaxMatches { get; }

  /// <summary>Files larger than this are skipped, not read.</summary>
  public long MaxFileBytes { get; }

  /// <summary>The longest excerpt a match carries.</summary>
  public int MaxLineLength { get; }
}

/// <summary>One matching line: the file it is in, its 1-based line number, and the line's
///     excerpt. The path is absolute, as the search seam was given a root.</summary>
public sealed record ContentMatch
{
  /// <summary>Programmer-error guard: the path is non-empty, the line is 1-based, and the text
  ///     is non-null.</summary>
  /// <param name="path">The absolute path of the file the line is in.</param>
  /// <param name="line">The 1-based line number.</param>
  /// <param name="text">The line's excerpt, trimmed of leading whitespace and bounded.</param>
  public ContentMatch(string path, int line, string text)
  {
    ArgumentException.ThrowIfNullOrEmpty(path);
    ArgumentOutOfRangeException.ThrowIfLessThan(line, 1);
    ArgumentNullException.ThrowIfNull(text);
    Path = path;
    Line = line;
    Text = text;
  }

  /// <summary>The absolute path of the file the line is in.</summary>
  public string Path { get; }

  /// <summary>The 1-based line number.</summary>
  public int Line { get; }

  /// <summary>The line's excerpt.</summary>
  public string Text { get; }
}

/// <summary>What one content search found: the matching lines, how many files were read, and
///     whether the match cap stopped the walk early. The truncation flag is reported rather
///     than inferred from the count, so a result that hit the cap never reads as a complete
///     one.</summary>
/// <param name="Matches">The matching lines, in walk order.</param>
/// <param name="FilesScanned">How many text files were read.</param>
/// <param name="IsTruncated">True when the walk stopped at the match cap.</param>
public sealed record ContentSearchResult(
    IReadOnlyList<ContentMatch> Matches,
    int FilesScanned,
    bool IsTruncated);

/// <summary>Text search over a directory root: the seam behind the Files view's search box. The
///     implementation owns the exclusion rules (build output, VCS internals), the binary-file
///     skip, and the caps; the caller owns validation of what the reader typed.</summary>
public interface IContentSearchAccess
{
  /// <summary>Searches every text file under <paramref name="root"/> for lines containing
  ///     <paramref name="query"/>, case-insensitively. A query that is empty or whitespace is a
  ///     programmer error; a root that does not exist is a DirectoryNotFound failure.</summary>
  /// <param name="root">The absolute directory to search.</param>
  /// <param name="query">The non-empty text to look for.</param>
  /// <param name="limits">The bounds the search honours.</param>
  /// <param name="ct">Cancels the walk.</param>
  Task<Result<ContentSearchResult>> SearchAsync(
      string root,
      string query,
      ContentSearchLimits limits,
      CancellationToken ct = default);
}
