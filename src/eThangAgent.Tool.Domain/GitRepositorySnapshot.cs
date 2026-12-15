namespace eThangAgent.ToolDomain;

/// <summary>What happened to one file, spelled the way a person reads it.</summary>
public enum GitFileState
{
  Modified,
  Added,
  Deleted,
  Renamed,
  Copied,
  Untracked,
  Conflicted,
  TypeChanged,
}

/// <summary>One changed file with its line counts. <paramref name="OldPath"/> is set only for a
///     rename or a copy, where the path the file had before is the other half of the fact.</summary>
public sealed record GitWorkingFile(
    string Path,
    GitFileState State,
    int Additions,
    int Deletions,
    string? OldPath = null);

/// <summary>One commit as a history row: identity, who wrote it, when, and its subject line.</summary>
public sealed record GitHistoryEntry(
    string Sha,
    string ShortSha,
    string Subject,
    string Author,
    DateTimeOffset When,
    bool IsMerge);

/// <summary>One page of history. <paramref name="HasMore"/> is true when the repository holds
///     commits older than the last entry of the page.</summary>
public sealed record GitHistoryPage(IReadOnlyList<GitHistoryEntry> Entries, bool HasMore);

/// <summary>One commit in full: its message and the files it changed.</summary>
public sealed record GitCommitDetail(
    string Sha,
    string ShortSha,
    string Subject,
    string Message,
    string Author,
    DateTimeOffset When,
    IReadOnlyList<GitWorkingFile> Files);

/// <summary>The kind of one line of a patch.</summary>
public enum GitPatchLineKind
{
  Context,
  Added,
  Removed,
  Hunk,
}

/// <summary>One line of a patch: what it is, the line number it has on each side, and its text.
///     <para>A hunk header carries 0 for both line numbers; a removed line carries only an old
///     number and an added line only a new one, because the line does not exist on the other
///     side.</para></summary>
public sealed record GitPatchLine(GitPatchLineKind Kind, int OldLine, int NewLine, string Text);

/// <summary>One file's patch, structured for rendering. <paramref name="IsBinary"/> and
///     <paramref name="IsTruncated"/> are separate facts: a binary file has no lines to show,
///     and a truncated one has more lines than the patch carries.</summary>
public sealed record GitFilePatch(
    string Path,
    GitFileState State,
    bool IsBinary,
    bool IsTruncated,
    int Additions,
    int Deletions,
    IReadOnlyList<GitPatchLine> Lines);

/// <summary>Which side of the index a working-tree patch is read against.</summary>
public enum GitPatchScope
{
  Staged,
  Unstaged,
}

/// <summary>The working tree as the git view renders it: the branch, how it stands against its
///     upstream, HEAD, and the changed files split by where the change sits.
///     <para><see cref="HeadCommit"/> is null for a repository with no commits yet, and
///     <see cref="Upstream"/> is null for a branch that tracks nothing — both are ordinary
///     facts, not failures.</para></summary>
public sealed record GitRepositorySnapshot(
    string Branch,
    bool IsDetached,
    string? Upstream,
    int AheadBy,
    int BehindBy,
    GitHeadCommit? HeadCommit,
    IReadOnlyList<GitWorkingFile> Staged,
    IReadOnlyList<GitWorkingFile> Unstaged,
    IReadOnlyList<GitWorkingFile> Untracked,
    IReadOnlyList<GitWorkingFile> Conflicted);
