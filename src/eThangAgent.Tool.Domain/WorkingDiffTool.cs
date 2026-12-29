using System.Globalization;
using System.Text;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

public sealed class WorkingDiffTool(IPathResolver resolver, IGitQueryAccess git) : ITool, IWorkspaceScopedTool
{

  private readonly IPathResolver _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
  private readonly IGitQueryAccess _git = git ?? throw new ArgumentNullException(nameof(git));

  /// <inheritdoc />
  public ITool RootedAt(string workspaceRoot)
      => new WorkingDiffTool(new WorkspacePathResolver(workspaceRoot), _git);

  public ToolDefinition Definition { get; } = new(
      "working_diff",
      "Show the working-tree diff of the repository at the workspace root, in full. " +
      "timeoutSeconds and scope are mandatory; scope is exactly one of 'Staged' (index vs HEAD), 'Unstaged' " +
      "(worktree vs index), or 'All'; path optionally narrows to a single path inside " +
      "the workspace. Output " +
      "begins with an annotation line `[working-diff scope=<scope> path=<path|none>: " +
      "N file(s), +A/-D lines]` followed by the patch verbatim; no changes reports " +
      "`[working-diff ...: no differences]`. Errors begin with `Error [Code]:`.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
            new ToolParameter("scope", ToolParameterType.Text,
                "Exactly 'Staged', 'Unstaged', or 'All' (case-sensitive)."),
            new ToolParameter("path", ToolParameterType.Text,
                "Optional single-path filter, workspace-relative or absolute-inside-workspace."),
      ],
      ["timeoutSeconds", "scope"],
      Keywords: ["git diff", "staged", "unstaged", "diff", "patch", "changes"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<WorkingDiffInput> parsed = WorkingDiffInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    WorkingDiffInput v = parsed.Value;

    Result<string> root = _resolver.Resolve(".");
    if (!root.IsSuccess)
    {
      return Task.FromResult(Err(root.Error));
    }

    string? resolvedPath = null;
    if (v.Path is not null)
    {
      Result<string> resolved = _resolver.Resolve(v.Path);
      if (!resolved.IsSuccess)
      {
        return Task.FromResult(Err(resolved.Error));
      }

      resolvedPath = resolved.Value;
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout, token =>
        DiffAsync(root.Value, v.Scope, resolvedPath, v, token), ct);
  }

  private async Task<ToolResult> DiffAsync(
      string repoRoot, string scope, string? resolvedPath, WorkingDiffInput v, CancellationToken ct)
  {
    Result<GitDiff> diff = await _git.GetDiffAsync(repoRoot, scope, resolvedPath, ct).ConfigureAwait(false);
    if (!diff.IsSuccess)
    {
      return Err(diff.Error);
    }

    GitDiff o = diff.Value;

    string target = resolvedPath ?? "none";
    if (o.Stats.Files == 0)
    {
      return new ToolResult(
          $"[working-diff scope={v.Scope} path={target}: no differences]", false);
    }

    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture, $"[working-diff scope={v.Scope} path={target}: {o.Stats.Files} file(s), " +
              $"+{o.Stats.Additions}/-{o.Stats.Deletions} lines]\n");
    _ = sb.Append(o.Patch);
    return new ToolResult(sb.ToString(), false);
  }

  private static ToolResult Err(DomainError error) => new($"Error [{error.Code}]: {error.Message}", true);
}
