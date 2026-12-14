using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>The workspace's files, read by a UI.
///     <para>EVERY PATH IS RESOLVED AGAINST THE ROOT AND REFUSED IF IT ESCAPES IT. A page is
///     code the harness did not write, so 'read the file it asked for' has to mean 'read a
///     file inside this workspace' and nothing wider.</para>
///     <para>READ-ONLY BY CONSTRUCTION. There is no write here at all: a UI that needs the
///     workspace changed asks a session, and the harness's tools and gates apply to that
///     change exactly as they do to one a person asked for in chat.</para></summary>
public sealed class WorkspaceUiFiles : IWorkspaceUiFiles
{
  /// <summary>The largest file the reader will return. A UI showing a file is showing it to a
  ///     person, and a megabyte of text is already more than a person reads.</summary>
  private const long MaxTextBytes = 1024 * 1024;

  /// <summary>How much of a file is examined to decide whether it is text at all.</summary>
  private const int SniffBytes = 8192;

  /// <summary>Directories a file browser never offers: they are tool state, not the
  ///     workspace's content, and a tree that lists them buries what the reader wants.
  ///     </summary>
  private static readonly string[] ExcludedDirectories =
  [
      ".git", "node_modules", "bin", "obj", ".worktrees", "__pycache__", ".venv",
  ];

  /// <inheritdoc />
  public Result<IReadOnlyList<WorkspaceUiFileEntry>> List(string workspaceRoot,
      string relativePath)
  {
    Result<string> resolved = Resolve(workspaceRoot, relativePath);
    if (!resolved.IsSuccess)
    {
      return Result.Failure<IReadOnlyList<WorkspaceUiFileEntry>>(resolved.Error);
    }

    if (!Directory.Exists(resolved.Value))
    {
      return Result.Failure<IReadOnlyList<WorkspaceUiFileEntry>>(new DomainError(
          "UiDirectoryNotFound", $"'{relativePath}' is not a directory in this workspace."));
    }

    try
    {
      List<WorkspaceUiFileEntry> entries = [];
      foreach (string path in Directory.EnumerateFileSystemEntries(resolved.Value))
      {
        bool isDirectory = Directory.Exists(path);
        string name = Path.GetFileName(path);
        if (isDirectory && ExcludedDirectories.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
          continue;
        }

        entries.Add(new WorkspaceUiFileEntry(Relative(workspaceRoot, path), name, isDirectory));
      }

      // DIRECTORIES FIRST, THEN BY NAME: the order a reader expects from a tree, decided once
      // here rather than by every page that draws one.
      entries.Sort(CompareEntries);
      return Result.Success<IReadOnlyList<WorkspaceUiFileEntry>>(entries);
    }
    catch (IOException ex)
    {
      return Result.Failure<IReadOnlyList<WorkspaceUiFileEntry>>(new DomainError(
          "UiDirectoryUnreadable", ex.Message));
    }
    catch (UnauthorizedAccessException ex)
    {
      return Result.Failure<IReadOnlyList<WorkspaceUiFileEntry>>(new DomainError(
          "UiDirectoryUnreadable", ex.Message));
    }
  }

  /// <inheritdoc />
  public Result<string> ReadText(string workspaceRoot, string relativePath)
  {
    Result<string> resolved = Resolve(workspaceRoot, relativePath);
    if (!resolved.IsSuccess)
    {
      return resolved;
    }

    FileInfo file = new(resolved.Value);
    if (!file.Exists)
    {
      return Result.Failure<string>(new DomainError("UiFileNotFound",
          $"'{relativePath}' is not a file in this workspace."));
    }

    if (file.Length > MaxTextBytes)
    {
      return Result.Failure<string>(new DomainError("UiFileTooLarge",
          $"'{relativePath}' is larger than the " + (MaxTextBytes / 1024).ToString(
              System.Globalization.CultureInfo.InvariantCulture) + " KB a UI reads."));
    }

    try
    {
      byte[] head = new byte[SniffBytes];
      int read;
      using (FileStream stream = file.OpenRead())
      {
        read = stream.Read(head, 0, head.Length);
      }

      // ONLY THE BYTES THE FILE ACTUALLY HAS: the rest of the buffer is zeroes, and a scan of
      // the whole buffer would call every file shorter than the sniff window binary.
      return head.AsSpan(0, read).Contains((byte)0)
          ? Result.Failure<string>(new DomainError("UiFileNotText",
              $"'{relativePath}' is not a text file."))
          : Result.Success(File.ReadAllText(resolved.Value));
    }
    catch (IOException ex)
    {
      return Result.Failure<string>(new DomainError("UiFileUnreadable", ex.Message));
    }
    catch (UnauthorizedAccessException ex)
    {
      return Result.Failure<string>(new DomainError("UiFileUnreadable", ex.Message));
    }
  }

  /// <summary>The tree's order: directories first, then by name, case-insensitively.
  ///     </summary>
  /// <param name="left">One entry.</param>
  /// <param name="right">The other.</param>
  /// <returns>The comparison result.</returns>
  private static int CompareEntries(WorkspaceUiFileEntry left, WorkspaceUiFileEntry right)
  {
    // A directory sorts before a file, so the comparison is the reverse of the flag.
    int byKind = right.IsDirectory.CompareTo(left.IsDirectory);
    return byKind != 0
        ? byKind
        : string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>Resolves a workspace-relative path, refusing one that leaves the workspace.
  ///     </summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="relativePath">The path to resolve, or null for the root itself.</param>
  /// <returns>The absolute path, or the refusal.</returns>
  private static Result<string> Resolve(string workspaceRoot, string? relativePath)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

    if (!Path.IsPathFullyQualified(workspaceRoot))
    {
      return Result.Failure<string>(new DomainError("WorkspaceNotAbsolute",
          $"'{workspaceRoot}' is not an absolute path."));
    }

    string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
    string combined = string.IsNullOrWhiteSpace(relativePath)
        ? root
        : Path.GetFullPath(Path.Combine(root, relativePath));

    // A PREFIX CHECK IS NOT A CONTAINMENT CHECK: 'C:\work\x' starts with 'C:\work' and is
    // not inside it. The separator is what makes the boundary real.
    bool inside = string.Equals(combined, root, StringComparison.OrdinalIgnoreCase)
        || combined.StartsWith(root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    return inside
        ? Result.Success(combined)
        : Result.Failure<string>(new DomainError("UiPathOutsideWorkspace",
            $"'{relativePath}' is outside this workspace."));
  }

  /// <summary>The path a browser addresses: relative to the root, forward slashes.
  ///     </summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="absolutePath">The absolute path to express.</param>
  /// <returns>The relative path.</returns>
  private static string Relative(string workspaceRoot, string absolutePath) =>
      Path.GetRelativePath(workspaceRoot, absolutePath).Replace('\\', '/');
}
