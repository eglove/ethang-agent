using System.Globalization;
using System.Text;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Read git history: a page of commits (log), one commit and its changed files
///     (show), or line-by-line blame for one file (blame). Read-only and in-process over the
///     repository seam; no git executable is spawned.</summary>
public sealed class GitHistoryTool(IPathResolver resolver, IGitRepositoryAccess git) : ITool, IWorkspaceScopedTool
{
  private readonly IPathResolver _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
  private readonly IGitRepositoryAccess _git = git ?? throw new ArgumentNullException(nameof(git));

  /// <inheritdoc />
  public ITool RootedAt(string workspaceRoot) =>
      new GitHistoryTool(new WorkspacePathResolver(workspaceRoot), _git);

  public ToolDefinition Definition { get; } = new(
      "git_history",
      "Read git history at the workspace root. timeoutSeconds and action are mandatory; action is one of log, show, " +
      "blame. log lists commits newest first (take 1..100, default 20; from is the last sha already seen, to page); " +
      "show renders one commit and its changed files (sha defaults to HEAD; path optionally adds that file's patch); " +
      "blame renders one line per file line with the commit and author that last touched it (path is required). Output " +
      "begins with an annotation line [git_history log N commit(s)] (plus 'more commits exist — pass from=<sha>' when " +
      "older commits remain), [git_history show <shortsha>], or [git_history blame <path>]. Errors begin with " +
      "Error [Code]:. Error codes: InvalidParameterType, InvalidParameterValue, MissingParameter, UnknownParameter, " +
      "NotAGitRepository, GitError.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
          new ToolParameter("action", ToolParameterType.Text, "Required. One of: log, show, blame."),
          new ToolParameter("sha", ToolParameterType.Text,
              "Optional. Commit to show (default HEAD); action show only."),
          new ToolParameter("path", ToolParameterType.Text,
              "Optional. File path for blame (required) or show (patch filter)."),
          new ToolParameter("take", ToolParameterType.WholeNumber,
              "Optional. Log page size, 1..100 (default 20).", Minimum: 1),
          new ToolParameter("from", ToolParameterType.Text,
              "Optional. Log page anchor: the last commit sha already seen."),
      ],
      [ToolTimeout.ParameterName, "action"],
      Keywords: ["git log", "commits", "blame", "history", "show commit", "git history"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<GitHistoryToolInput> parsed = GitHistoryToolInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<string> root = _resolver.Resolve(".");
    if (!root.IsSuccess)
    {
      return Task.FromResult(Err(root.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout,
          token => RunAsync(parsed.Value, root.Value, token), ct);
  }

  private async Task<ToolResult> RunAsync(GitHistoryToolInput args, string repoRoot, CancellationToken ct) =>
      args.Action switch
      {
        GitHistoryToolInput.ActionLog => await LogAsync(args, repoRoot, ct).ConfigureAwait(false),
        GitHistoryToolInput.ActionShow => await ShowAsync(args, repoRoot, ct).ConfigureAwait(false),
        _ => await BlameAsync(args, repoRoot, ct).ConfigureAwait(false),
      };

  private async Task<ToolResult> LogAsync(GitHistoryToolInput args, string repoRoot, CancellationToken ct)
  {
    Result<GitHistoryPage> page = await _git.GetHistoryAsync(repoRoot, args.From, args.Take, ct).ConfigureAwait(false);
    if (!page.IsSuccess)
    {
      return Err(page.Error);
    }

    GitHistoryPage history = page.Value;
    string annotation = string.Create(CultureInfo.InvariantCulture,
        $"[git_history log {history.Entries.Count} commit(s)]");
    if (history.HasMore && history.Entries.Count > 0)
    {
      annotation += $" more commits exist — pass from={history.Entries[^1].Sha}";
    }

    List<string> lines = [annotation];
    foreach (GitHistoryEntry entry in history.Entries)
    {
      string date = entry.When.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
      string merge = entry.IsMerge ? " (merge)" : string.Empty;
      lines.Add($"{entry.ShortSha} {date} {entry.Author} {entry.Subject}{merge}");
    }

    return new ToolResult(string.Join("\n", lines), false);
  }

  private async Task<ToolResult> ShowAsync(GitHistoryToolInput args, string repoRoot, CancellationToken ct)
  {
    Result<GitCommitDetail> detail = await _git
        .GetCommitAsync(repoRoot, args.Sha ?? "HEAD", ct).ConfigureAwait(false);
    if (!detail.IsSuccess)
    {
      return Err(detail.Error);
    }

    GitCommitDetail commit = detail.Value;
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture, $"[git_history show {commit.ShortSha}]");
    _ = sb.Append("\ncommit ").Append(commit.Sha);
    _ = sb.Append("\nauthor ").Append(commit.Author);
    _ = sb.Append(CultureInfo.InvariantCulture, $"\ndate {commit.When.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}");
    _ = sb.Append("\nmessage:\n").Append(commit.Message.TrimEnd());
    _ = sb.Append("\nfiles:");
    foreach (GitWorkingFile file in commit.Files)
    {
      _ = sb.Append(CultureInfo.InvariantCulture, $"\n{file.State} {file.Path} +{file.Additions} -{file.Deletions}");
    }

    if (args.Path is { } path)
    {
      Result<string> repoPath = RepoRelative(repoRoot, path);
      if (!repoPath.IsSuccess)
      {
        return Err(repoPath.Error);
      }

      Result<GitFilePatch> patch = await _git
          .GetCommitFilePatchAsync(repoRoot, commit.Sha, repoPath.Value, ct).ConfigureAwait(false);
      if (!patch.IsSuccess)
      {
        return Err(patch.Error);
      }

      AppendPatch(sb, patch.Value);
    }

    return new ToolResult(sb.ToString(), false);
  }

  private async Task<ToolResult> BlameAsync(GitHistoryToolInput args, string repoRoot, CancellationToken ct)
  {
    Result<string> repoPath = RepoRelative(repoRoot, args.Path!);
    if (!repoPath.IsSuccess)
    {
      return Err(repoPath.Error);
    }

    Result<GitBlame> blame = await _git.GetBlameAsync(repoRoot, repoPath.Value, ct).ConfigureAwait(false);
    if (!blame.IsSuccess)
    {
      return Err(blame.Error);
    }

    List<string> lines = [$"[git_history blame {repoPath.Value}]"];
    foreach (GitBlameLine line in blame.Value.Lines)
    {
      lines.Add(string.Create(CultureInfo.InvariantCulture,
          $"{line.ShortSha} {line.Author} {line.LineNumber}: {line.Text}"));
    }

    return new ToolResult(string.Join("\n", lines), false);
  }

  private Result<string> RepoRelative(string repoRoot, string path)
  {
    Result<string> resolved = _resolver.Resolve(path);
    if (!resolved.IsSuccess)
    {
      return resolved;
    }

    string relative = Path.GetRelativePath(repoRoot, resolved.Value).Replace('\\', '/');
    return relative.StartsWith("..", StringComparison.Ordinal)
        ? Result.Failure<string>(new DomainError(ToolErrorCodes.InvalidParameterValue,
            $"'{path}' is outside the repository."))
        : Result.Success(relative);
  }

  private static void AppendPatch(StringBuilder sb, GitFilePatch patch)
  {
    _ = sb.Append("\npatch:");
    if (patch.IsBinary)
    {
      _ = sb.Append("\n(binary file)");
      return;
    }

    foreach (GitPatchLine line in patch.Lines)
    {
      string prefix = line.Kind switch
      {
        GitPatchLineKind.Added => "+",
        GitPatchLineKind.Removed => "-",
        GitPatchLineKind.Hunk => string.Empty,
        GitPatchLineKind.Context => " ",
        _ => " ",
      };
      _ = sb.Append('\n').Append(prefix).Append(line.Text);
    }

    if (patch.IsTruncated)
    {
      _ = sb.Append("\n... patch truncated");
    }
  }

  private static ToolResult Err(DomainError error) => new(
      $"Error [{error.Code}]: {error.Message}", true);
}
