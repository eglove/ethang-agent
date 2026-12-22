using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests.Verification;

/// <summary>The commit gate's experiment warning: a commit made while this session has an open
///     prediction appends a warning line and still proceeds.</summary>
public class ExperimentCommitGateTests
{
  private const string Key = "sci.alpha/ledger";

  private static GitCommitTool MakeTool(SessionExperimentSlugs slugs, FakeLedgerStore store)
  {
    ExperimentGate gate = new(store, slugs);
    return new GitCommitTool(new WorkspacePathResolver("C:\\repo"), new FakeCommits(), new FixedStyle(),
        gate: null, experimentGate: gate);
  }

  private static Task<ToolResult> RunCommit(GitCommitTool tool) =>
      tool.ExecuteAsync(
          new RawToolInput("git_commit",
              /*lang=json,strict*/ "{\"timeoutSeconds\":120,\"description\":\"x\"}"),
          ct: TestContext.Current.CancellationToken);

  [Fact]
  public async Task OpenPrediction_CommitsWithExperimentWarning()
  {
    SessionExperimentSlugs slugs = new();
    slugs.Touch("alpha");
    FakeLedgerStore store = new(Key,
        "hypothesis 1: H\nprediction 1 (hypothesis 1): P \u2014 falsified by: cmd");
    GitCommitTool tool = MakeTool(slugs, store);

    ToolResult result = await RunCommit(tool);

    Assert.False(result.IsError);
    Assert.StartsWith("[git-commit abc1234]", result.Content, StringComparison.Ordinal);
    Assert.Contains("[warning] experiment gate:", result.Content, StringComparison.Ordinal);
    Assert.Contains("1 open prediction(s) in sci.alpha/ledger", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task NoOpenPrediction_NoExperimentWarning()
  {
    SessionExperimentSlugs slugs = new();
    slugs.Touch("alpha");
    FakeLedgerStore store = new(Key,
        "hypothesis 1: H\nprediction 1 (hypothesis 1): P \u2014 falsified by: cmd\n" +
        "verdict 1 (prediction 1): confirmed \u2014 ev");
    GitCommitTool tool = MakeTool(slugs, store);

    ToolResult result = await RunCommit(tool);

    Assert.False(result.IsError);
    Assert.DoesNotContain("experiment gate", result.Content, StringComparison.Ordinal);
  }

  private sealed class FakeLedgerStore(string ledgerKey, string value) : IExperimentLedgerStore
  {
    public Task<Result<string>> ReadAsync(string key, CancellationToken ct = default)
    {
      return Task.FromResult(string.Equals(key, ledgerKey, StringComparison.Ordinal)
          ? Result.Success(value)
          : Result.Failure<string>(new DomainError("KeyNotFound", $"'{key}' does not exist.")));
    }

    public Task<Result<int>> AppendAsync(string key, string text, int? expectedVersion,
        CancellationToken ct = default) => Task.FromResult(Result.Success(1));
  }

  private sealed class FakeCommits : IGitCommitAccess
  {
    public Task<Result<bool>> StageAsync(string repoPath, IReadOnlyList<string> paths, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(true));

    public Task<Result<GitCommitOutcome>> CommitAsync(string repoPath, string message, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(new GitCommitOutcome("abc1234", "main", "x")));

    public Task<Result<IReadOnlyList<(string Path, DateTimeOffset ModifiedUtc)>>> StatusAsync(
        string repoPath, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<(string Path, DateTimeOffset ModifiedUtc)>>([]));
  }

  private sealed class FixedStyle : ICommitStyleProvider
  {
    public Task<Result<CommitStyle>> GetAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success(CommitStyle.None));
  }
}
