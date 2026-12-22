using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

public class GitHistoryToolTests
{
  private const string Root = @"C:\ws";

  private static (GitHistoryTool Tool, FakeGitRepositoryAccess Fake) Make()
  {
    FakeGitRepositoryAccess fake = new();
    return (new GitHistoryTool(new WorkspacePathResolver(Root), fake), fake);
  }

  private static Task<ToolResult> Call(GitHistoryTool tool, string args) =>
      tool.ExecuteAsync(new RawToolInput("git_history", args), ct: TestContext.Current.CancellationToken);

  [Fact]
  public async Task MissingAction_ReturnsError()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60}");
    Assert.True(result.IsError);
    Assert.Contains("action", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownAction_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"diff\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidParameterValue]", result.Content, StringComparison.Ordinal);
    Assert.Contains("diff", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task BlameWithoutPath_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"blame\"}");
    Assert.True(result.IsError);
    Assert.Contains("path", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task LogWithSha_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"log\",\"sha\":\"abc\"}");
    Assert.True(result.IsError);
    Assert.Contains("sha", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ShowWithFrom_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"show\",\"from\":\"abc\"}");
    Assert.True(result.IsError);
    Assert.Contains("from", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownParameter_Rejected()
  {
    ToolResult result = await Call(Make().Tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"log\",\"limit\":5}");
    Assert.True(result.IsError);
    Assert.Contains("Unknown parameter", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Log_RendersEntriesAndMergeMarker()
  {
    (GitHistoryTool tool, FakeGitRepositoryAccess fake) = Make();
    fake.HistoryOutcome = Result.Success(new GitHistoryPage(
        [
            new GitHistoryEntry("abcdef1234567890", "abcdef1", "feat: add thing", "Alice", DateTimeOffset.Parse("2024-01-02T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture), false),
            new GitHistoryEntry("1234567890abcdef", "1234567", "Merge branch", "Bob", DateTimeOffset.Parse("2024-01-01T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture), true),
        ],
        HasMore: false));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"log\"}");
    Assert.False(result.IsError);
    Assert.Equal(
        "[git_history log 2 commit(s)]\n" +
        "abcdef1 2024-01-02 Alice feat: add thing\n" +
        "1234567 2024-01-01 Bob Merge branch (merge)",
        result.Content);
  }

  [Fact]
  public async Task Log_HasMoreNamesTheAnchor()
  {
    (GitHistoryTool tool, FakeGitRepositoryAccess fake) = Make();
    fake.HistoryOutcome = Result.Success(new GitHistoryPage(
        [new GitHistoryEntry("abcdef1234567890", "abcdef1", "feat: add thing", "Alice", DateTimeOffset.Parse("2024-01-02T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture), false)],
        HasMore: true));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"log\"}");
    Assert.False(result.IsError);
    Assert.Contains("from=abcdef1234567890", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Show_RendersCommitAndFiles()
  {
    (GitHistoryTool tool, FakeGitRepositoryAccess fake) = Make();
    fake.CommitOutcome = Result.Success(new GitCommitDetail(
        "abcdef1234567890", "abcdef1", "feat: add thing", "feat: add thing\n\nbody",
        "Alice", DateTimeOffset.Parse("2024-01-02T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
        [new GitWorkingFile("src/a.cs", GitFileState.Modified, 3, 1)]));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"show\",\"sha\":\"abcdef1\"}");
    Assert.False(result.IsError);
    Assert.Contains("[git_history show abcdef1]", result.Content, StringComparison.Ordinal);
    Assert.Contains("commit abcdef1234567890", result.Content, StringComparison.Ordinal);
    Assert.Contains("author Alice", result.Content, StringComparison.Ordinal);
    Assert.Contains("Modified src/a.cs +3 -1", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Blame_RendersLines()
  {
    (GitHistoryTool tool, FakeGitRepositoryAccess fake) = Make();
    fake.BlameOutcome = Result.Success(new GitBlame(
        [new GitBlameLine("abcdef1234567890", "abcdef1", "Alice", 1, "hello")]));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"blame\",\"path\":\"src/a.cs\"}");
    Assert.False(result.IsError);
    Assert.Equal("[git_history blame src/a.cs]\nabcdef1 Alice 1: hello", result.Content);
  }

  [Fact]
  public async Task BackendError_Surfaces()
  {
    (GitHistoryTool tool, FakeGitRepositoryAccess fake) = Make();
    fake.HistoryOutcome = Result.Failure<GitHistoryPage>(new DomainError("NotAGitRepository", "Not a git repository: C:\\ws"));
    ToolResult result = await Call(tool, /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"action\":\"log\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [NotAGitRepository]: Not a git repository", result.Content, StringComparison.Ordinal);
  }

  private sealed class FakeGitRepositoryAccess : IGitRepositoryAccess
  {
    public Result<GitHistoryPage> HistoryOutcome { get; set; } =
        Result.Success(new GitHistoryPage([], false));

    public Result<GitCommitDetail> CommitOutcome { get; set; } =
        Result.Failure<GitCommitDetail>(new DomainError("GitError", "no commit configured"));

    public Result<GitBlame> BlameOutcome { get; set; } =
        Result.Success(new GitBlame([]));

    public Task<Result<GitRepositorySnapshot>> GetSnapshotAsync(string repoPath, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<string>> GetBranchAsync(string repoPath, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<GitHistoryPage>> GetHistoryAsync(string repoPath, string? fromSha, int take, CancellationToken ct = default) =>
        Task.FromResult(HistoryOutcome);

    public Task<Result<GitCommitDetail>> GetCommitAsync(string repoPath, string sha, CancellationToken ct = default) =>
        Task.FromResult(CommitOutcome);

    public Task<Result<GitFilePatch>> GetWorkingFilePatchAsync(string repoPath, GitPatchScope scope, string path, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<Result<GitFilePatch>> GetCommitFilePatchAsync(string repoPath, string sha, string path, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new GitFilePatch(path, GitFileState.Modified, false, false, 0, 0, [])));

    public Task<Result<GitBlame>> GetBlameAsync(string repoPath, string path, CancellationToken ct = default) =>
        Task.FromResult(BlameOutcome);
  }
}
