using System.Globalization;
using eThangAgent.CapabilityDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Hook.ACL.Tests;

public class HookScriptLocatorTests
{
  [Fact]
  public async Task ReturnsEmptyWhenNoHooksDirectory()
  {
    HookScriptLocator locator = new(null);
    Result<HookScriptListing> result = await locator.ListAsync(TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);
    Assert.Empty(result.Value.Scripts);
    Assert.Empty(result.Value.UnknownNames);
  }

  [Fact]
  public async Task ListsHookScriptsByPoint_AndReportsUnknownNames()
  {
    string temp = TestTempRoot.CreateDirectory("hooks-locator").FullName;
    string hooksDir = Path.Combine(temp, HookConvention.RelativeDirectory);
    _ = Directory.CreateDirectory(hooksDir);
    CancellationToken ct = TestContext.Current.CancellationToken;
    await File.WriteAllTextAsync(Path.Combine(hooksDir, "end-turn.cs"), "", ct);
    await File.WriteAllTextAsync(Path.Combine(hooksDir, "start-turn.cs"), "", ct);
    await File.WriteAllTextAsync(Path.Combine(hooksDir, "unknown-hook.cs"), "", ct);
    await File.WriteAllTextAsync(Path.Combine(hooksDir, "another-hook.cs"), "", ct);
    await File.WriteAllTextAsync(Path.Combine(hooksDir, "notes.txt"), "", ct);
    HookScriptLocator locator = new(temp);

    Result<HookScriptListing> result = await locator.ListAsync(ct);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, result.Value.Scripts.Count);
    Assert.Equal(HookPoint.EndTurn.Name, result.Value.Scripts[0].Point.Name);
    Assert.Equal(HookPoint.StartTurn.Name, result.Value.Scripts[1].Point.Name);
    Assert.Equal(["another-hook", "unknown-hook"], result.Value.UnknownNames);
  }
}

public class HookScriptRunnerTests
{
  private static (HookScriptRunner Runner, Conversation Conversation, string Temp) CreateRunner()
  {
    string temp = TestTempRoot.CreateDirectory("hooks-runner").FullName;
    _ = Directory.CreateDirectory(Path.Combine(temp, HookConvention.RelativeDirectory));
    ICapabilityRegistry registry = CapabilityRegistry.Create([]);
    CSharpScriptExecEngine engine = new(() => registry, () => temp, null);
    Conversation conversation = new();
    HookScriptRunner runner = new(engine, new HookScriptLocator(temp), conversation);
    return (runner, conversation, temp);
  }

  private static async Task WriteHookAsync(string temp, string name, string body)
  {
    string path = Path.Combine(temp, HookConvention.RelativeDirectory, name + ".cs");
    await File.WriteAllTextAsync(path, body, TestContext.Current.CancellationToken).ConfigureAwait(false);
  }

  [Fact]
  public async Task EndTurnHook_PostsUserMessage_WithIdentity_AndNoNotices()
  {
    (HookScriptRunner runner, Conversation conversation, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "Hook.User(\"hello from hook\");");

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 3, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Notices);
    HookMessage message = Assert.Single(outcome.Value.Posted);
    Assert.Equal("user", message.Role);
    Assert.Equal("hello from hook", message.Text);
    Assert.True(message.MessageId is not null);

    Message stored = Assert.Single(conversation.Messages);
    Assert.Equal(Role.User, stored.Role);
    Assert.Equal(message.MessageId?.ToString("D", CultureInfo.InvariantCulture), stored.UserMessageId);
  }

  [Fact]
  public async Task HookTurn_FactsAreVisibleToTheScript()
  {
    (HookScriptRunner runner, Conversation _, string temp) = CreateRunner();
    await WriteHookAsync(temp, "start-turn",
        "if (Hook.Turn.Outcome == \"starting\" && Hook.Turn.Iteration == 4) Hook.System(\"seen\");");

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.StartTurn,
        new HookTurn("starting", 4, 2), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    HookMessage message = Assert.Single(outcome.Value.Posted);
    Assert.Equal("system", message.Role);
    Assert.Equal("seen", message.Text);
  }

  [Fact]
  public async Task CompileError_IsReportedAsNotice_NotFailure()
  {
    (HookScriptRunner runner, Conversation _, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "this is not valid c#");

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Posted);
    string notice = Assert.Single(outcome.Value.Notices);
    Assert.Contains("did not compile: line 1:", notice, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ThrownException_IsReportedAsNotice_NotFailure()
  {
    (HookScriptRunner runner, Conversation _, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "throw new InvalidOperationException(\"boom\");");

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Posted);
    string notice = Assert.Single(outcome.Value.Notices);
    Assert.Equal("hook 'end-turn' failed: boom", notice);
  }

  [Fact]
  public async Task UnknownHookFile_IsReportedAsNotice_WhileKnownHooksStillRun()
  {
    (HookScriptRunner runner, Conversation _, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "Hook.User(\"run\");");
    await WriteHookAsync(temp, "no-such-hook", "Hook.User(\"ignored\");");

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Equal("run", Assert.Single(outcome.Value.Posted).Text);
    string notice = Assert.Single(outcome.Value.Notices);
    Assert.Equal(
        $"unknown hook point 'no-such-hook' under {HookConvention.RelativeDirectory}; known hook points are end-turn, start-turn, turn-failed.",
        notice);
  }

  [Fact]
  public async Task OtherHookPointsScripts_AreNotRun()
  {
    (HookScriptRunner runner, Conversation _, string temp) = CreateRunner();
    await WriteHookAsync(temp, "start-turn", "Hook.User(\"from start\");");

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Posted);
    Assert.Empty(outcome.Value.Notices);
  }

  [Fact]
  public async Task RunAsync_NullArguments_AreRefused()
  {
    (HookScriptRunner runner, Conversation _, string _) = CreateRunner();
    CancellationToken ct = TestContext.Current.CancellationToken;

    _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
        runner.RunAsync(null!, new HookTurn("success", 0, 0), ct));
    _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
        runner.RunAsync(HookPoint.EndTurn, null!, ct));
  }

  [Fact]
  public async Task UnreadableScript_IsReportedAsNotice()
  {
    (HookScriptRunner runner, Conversation _, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "Hook.User(\"unreachable\");");
    string path = Path.Combine(temp, HookConvention.RelativeDirectory, "end-turn.cs");
    using FileStream held = new(path, FileMode.Open, FileAccess.Read, FileShare.None);

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Posted);
    string notice = Assert.Single(outcome.Value.Notices);
    Assert.StartsWith("hook 'end-turn' could not be read: ", notice, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ValidationFailure_IsReportedAsNotice()
  {
    (HookScriptRunner _, Conversation conversation, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "Hook.User(\"x\");");
    StubEngine engine = new(
        Result.Failure<IReadOnlyList<ExecParseError>>(new DomainError("Boom", "validation blew up")),
        null);
    HookScriptRunner runner = new(engine, new HookScriptLocator(temp), conversation);

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Posted);
    Assert.Equal("hook 'end-turn' could not be validated: validation blew up",
        Assert.Single(outcome.Value.Notices));
  }

  [Fact]
  public async Task NonCompletedRun_IsReportedAsNotice()
  {
    (HookScriptRunner _, Conversation conversation, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "Hook.User(\"x\");");
    StubEngine engine = new(
        Result.Success<IReadOnlyList<ExecParseError>>([]),
        new ExecRunResult(ExecRunStatus.Timeout, string.Empty, [], ErrorMessage: "timed out"));
    HookScriptRunner runner = new(engine, new HookScriptLocator(temp), conversation);

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Posted);
    Assert.Equal("hook 'end-turn' stopped (Timeout): timed out",
        Assert.Single(outcome.Value.Notices));
  }

  [Fact]
  public async Task NonCompletedRunWithoutMessage_JoinsItsErrorLines()
  {
    (HookScriptRunner _, Conversation conversation, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "Hook.User(\"x\");");
    StubEngine engine = new(
        Result.Success<IReadOnlyList<ExecParseError>>([]),
        new ExecRunResult(ExecRunStatus.EngineFailure, string.Empty, ["one", "two"]));
    HookScriptRunner runner = new(engine, new HookScriptLocator(temp), conversation);

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Equal("hook 'end-turn' stopped (EngineFailure): one; two",
        Assert.Single(outcome.Value.Notices));
  }

  [Fact]
  public async Task CompletedRunWithErrorLines_IsReportedAsFailedNotice()
  {
    (HookScriptRunner _, Conversation conversation, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "Hook.User(\"x\");");
    StubEngine engine = new(
        Result.Success<IReadOnlyList<ExecParseError>>([]),
        new ExecRunResult(ExecRunStatus.Completed, string.Empty, ["one", "two"]));
    HookScriptRunner runner = new(engine, new HookScriptLocator(temp), conversation);

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Posted);
    Assert.Equal("hook 'end-turn' failed: one; two",
        Assert.Single(outcome.Value.Notices));
  }

  [Fact]
  public async Task MultipleCompileErrors_AreReportedJoinedBySemicolons()
  {
    (HookScriptRunner _, Conversation conversation, string temp) = CreateRunner();
    await WriteHookAsync(temp, "end-turn", "Hook.User(\"x\");");
    StubEngine engine = new(
        Result.Success<IReadOnlyList<ExecParseError>>([
            new ExecParseError(1, 4, "first"),
            new ExecParseError(2, 7, "second"),
        ]),
        null);
    HookScriptRunner runner = new(engine, new HookScriptLocator(temp), conversation);

    Result<HookRunOutcome> outcome = await runner.RunAsync(HookPoint.EndTurn,
        new HookTurn("success", 1, 1), TestContext.Current.CancellationToken);

    Assert.True(outcome.IsSuccess);
    Assert.Empty(outcome.Value.Posted);
    Assert.Equal("hook 'end-turn' did not compile: line 1: first; line 2: second",
        Assert.Single(outcome.Value.Notices));
  }

  private sealed class StubEngine(Result<IReadOnlyList<ExecParseError>> validation,
      ExecRunResult? run) : IExecEngine
  {
    public Task<Result<IReadOnlyList<ExecParseError>>> ValidateAsync(ExecProgram program,
        CancellationToken ct = default) => Task.FromResult(validation);

    public Task<ExecRunResult> ExecuteAsync(ExecProgram program, CancellationToken ct = default) =>
        Task.FromResult(run ?? ExecRunResult.Completed(string.Empty));
  }
}
