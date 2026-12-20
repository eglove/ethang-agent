using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>Fake runner: records RunAsync calls, returns a canned result.</summary>
internal sealed class FakeUserCommandRunner : IUserCommandRunner
{
  public string? LastCommand { get; private set; }
  public Result<CommandRun> NextResult { get; set; } =
      Result.Success(new CommandRun(1, "echo hi", 0, false, "hi", DateTimeOffset.UtcNow));

  public Task<Result<CommandRun>> RunAsync(string command, Action<string>? onOutputLine = null,
      CancellationToken ct = default)
  {
    _ = onOutputLine;
    _ = ct;
    LastCommand = command;
    return Task.FromResult(NextResult);
  }
}

/// <summary>A runner that reports one line, then waits to be released: the shape a test needs
///     to observe the chat while the command is still running.</summary>
internal sealed class StreamingCommandRunner(TaskCompletionSource release, TaskCompletionSource lineSeen)
    : IUserCommandRunner
{
  public async Task<Result<CommandRun>> RunAsync(string command, Action<string>? onOutputLine = null,
      CancellationToken ct = default)
  {
    _ = ct;
    onOutputLine?.Invoke("first line");
    _ = lineSeen.TrySetResult();
    await release.Task.ConfigureAwait(false);
    return Result.Success(new CommandRun(3, command, 0, false, "first line\nsecond line",
        DateTimeOffset.UtcNow));
  }
}

public class CommandSubmissionTests
{
  private static (AgentSessionViewModel Vm, FakeUserCommandRunner Runner) Build(
      TurnRunner? runner = null)
  {
    StubStore store = new();
    RecordingLifecycle lifecycle = new(store);
    FakeUserCommandRunner commandRunner = new();
    AgentSessionViewModel vm = new(
        runner ?? ((_, _, _, _) => Task.FromResult(Result.Success("ok"))),
        lifecycle, AgentId.NewId(), new Conversation(),
        "test/model",
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = @"C:\work\demo",
          CommandRunner = commandRunner,
        });
    return (vm, commandRunner);
  }

  // ---- ! interception ----

  [Fact]
  public async Task ExclamationSubmission_RunsCommandInsteadOfTurn()
  {
    (AgentSessionViewModel vm, FakeUserCommandRunner runner) = Build();

    await vm.SubmitAsync("! git status");

    Assert.Equal("git status", runner.LastCommand);
    Assert.False(vm.IsBusy);
  }

  [Fact]
  public async Task ExclamationSubmission_AddsCommandEntryAndResultEntry()
  {
    (AgentSessionViewModel vm, FakeUserCommandRunner _) = Build();

    await vm.SubmitAsync("! echo hi");

    CommandRunEntry run = Assert.IsType<CommandRunEntry>(vm.Transcript.Entries[1]);
    Assert.Equal("echo hi", run.Command);
    _ = Assert.IsType<CommandResultEntry>(vm.Transcript.Entries[2]);
  }

  [Fact]
  public async Task ExclamationSubmission_DoesNotAppendUserOrAssistantMessages()
  {
    (AgentSessionViewModel vm, FakeUserCommandRunner _) = Build();

    await vm.SubmitAsync("! echo hi");

    Assert.Empty(vm.Transcript.Entries.OfType<UserMessageEntry>());
    Assert.Empty(vm.Transcript.Entries.OfType<AssistantTextEntry>());
  }

  [Fact]
  public async Task ExclamationSubmission_Shows_The_Model_Facing_System_Line_Live()
  {
    (AgentSessionViewModel vm, FakeUserCommandRunner _) = Build();

    await vm.SubmitAsync("! echo hi");

    // The conversation gained the system line at the runner; the live transcript
    // must show the SAME verbatim text the model receives, not only the card.
    SystemMessageEntry systemEntry = Assert.IsType<SystemMessageEntry>(vm.Transcript.Entries[3]);
    Assert.Contains("User ran", systemEntry.Text, StringComparison.Ordinal);
    Assert.Contains("echo hi", systemEntry.Text, StringComparison.Ordinal);
    Assert.Contains("id: 1", systemEntry.Text, StringComparison.Ordinal);
  }

  [Fact]
  public async Task BareExclamation_ShowsNotice_RunsNothing()
  {
    (AgentSessionViewModel vm, FakeUserCommandRunner runner) = Build();

    await vm.SubmitAsync("!");

    Assert.Null(runner.LastCommand);
    _ = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
  }

  [Fact]
  public async Task CommandFailure_ShowsErrorNotice()
  {
    (AgentSessionViewModel vm, FakeUserCommandRunner runner) = Build();
    runner.NextResult = Result.Failure<CommandRun>(new DomainError("ShellStartFailed", "no shell"));

    await vm.SubmitAsync("! boom");

    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("Error [ShellStartFailed]", notice.Text, StringComparison.Ordinal);
  }

  [Fact]
  public async Task CommandSubmission_WorksWithNoRunnerWired_ShowsNotice()
  {
    StubStore store = new();
    RecordingLifecycle lifecycle = new(store);
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("ok")),
        lifecycle, AgentId.NewId(), new Conversation(),
        "test/model",
        new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo" });

    await vm.SubmitAsync("! echo hi");

    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("unavailable", notice.Text, StringComparison.Ordinal);
  }

  /// <summary>The chat shows the command's REAL output as it arrives, not a summary that
  ///     lands when the process exits: the line is in the card while the run is still going.</summary>
  [Fact]
  public async Task ExclamationSubmission_StreamsOutputIntoTheCard_WhileTheCommandRuns()
  {
    TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource lineSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);
    RecordingLifecycle lifecycle = new(new StubStore());
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("ok")),
        lifecycle, AgentId.NewId(), new Conversation(),
        "test/model",
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = @"C:\work\demo",
          CommandRunner = new StreamingCommandRunner(release, lineSeen),
          UiMarshal = action => action(),
        });

    Task run = vm.SubmitAsync("! dotnet build");
    await lineSeen.Task.WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken).ConfigureAwait(true);

    CommandResultEntry live = Assert.IsType<CommandResultEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("first line", live.OutputDisplay, StringComparison.Ordinal);
    Assert.False(run.IsCompleted);

    release.SetResult();
    await run.ConfigureAwait(true);

    CommandResultEntry done = Assert.Single(vm.Transcript.Entries.OfType<CommandResultEntry>());
    Assert.False(done.Running);
    Assert.Equal(0, done.ExitCode);
    Assert.Contains("first line", done.OutputDisplay, StringComparison.Ordinal);
  }

  // ---- Mid-turn: runs the command, never steers ----

  [Fact]
  public async Task CommandSubmission_WhileTurnRunning_RunsCommandNotSteer()
  {
    TaskCompletionSource release = new();
    (AgentSessionViewModel vm, FakeUserCommandRunner runner) = Build((_, _, _, _) =>
        release.Task.ContinueWith(_ => Result.Success("done"),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));

    Task turn = vm.SubmitAsync("hello");
    await vm.SubmitAsync("! echo hi");
    release.SetResult();
    await turn.ConfigureAwait(true);
    await vm.WaitForTurnAsync().ConfigureAwait(true);

    Assert.Equal("echo hi", runner.LastCommand);
  }
}
