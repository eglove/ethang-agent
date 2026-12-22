using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Read-only repository access for the git view: the working tree, history, one commit,
///     and one file's patch. Never mutates repository state.
///     <para>A path that is not inside a git repository fails with the code
///     <c>NotAGitRepository</c>; any other failure carries <c>GitError</c>.</para></summary>
public interface IGitRepositoryAccess
{
  /// <summary>The branch, its standing against its upstream, HEAD, and the working tree's
  ///     changed files.</summary>
  Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath, CancellationToken ct = default);

  /// <summary>The checked-out branch name, or <c>(detached)</c> on a detached HEAD.</summary>
  Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default);

  /// <summary>Up to <paramref name="take"/> commits, newest first, starting after
  ///     <paramref name="fromSha"/> — or from HEAD when it is null.</summary>
  Task<Result<GitHistoryPage>> GetHistoryAsync(string repoPath, string? fromSha, int take, CancellationToken ct = default);

  /// <summary>One commit in full, with the files it changed against its first parent.</summary>
  Task<Result<GitCommitDetail>> GetCommitAsync(string repoPath, string sha, CancellationToken ct = default);

  /// <summary>One working-tree file's patch, read against the index (<paramref name="scope"/>
  ///     Staged) or against the working tree (Unstaged). An untracked path is a patch of the
  ///     whole file as additions.</summary>
  Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(
      string repoPath, GitPatchScope scope, string path, CancellationToken ct = default);

  /// <summary>One file's patch as the commit changed it, against the commit's first parent.</summary>
  Task<Result<GitFilePatch>> GetCommitFilePatchAsync(
      string repoPath, string sha, string path, CancellationToken ct = default);

  /// <summary>Line-by-line blame for one file, relative to the repository root.</summary>
  Task<Result<GitBlame>> GetBlameAsync(string repoPath, string path, CancellationToken ct = default);
}
