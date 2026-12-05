using eThangAgent.AgentDomain;
using eThangAgent.AgentInfrastructure;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>A workflow node's session is a ROOT session, and a root session's row stays Running
///     between turns by design - so no <see cref="AgentSettledEvent"/> is ever published for it.
///     The node's settlement therefore has to come from the TURN the node launched.
///     <para>THIS FILE EXISTS BECAUSE THE OLD WAIT COULD NEVER COMPLETE. The watcher waited for a
///     settle fact on the stream, which only a child run publishes, so every session node in every
///     run sat Running for ever while its session had finished minutes earlier. Nothing in the
///     suite asserted that a node's wait ENDS, so the defect was invisible: the run simply looked
///     busy. Each test here asserts the wait ends, and what it ends with.</para></summary>
public class SessionSettlementTests
{
  /// <summary>A store that serves one root record and accepts every write, so a session's row can
  ///     be observed rather than assumed.</summary>
  private sealed class RecordingStore : IAgentStore
  {
    private readonly Dictionary<Guid, AgentRecord> _records;

    public RecordingStore(AgentRecord record) => _records = new() { [record.Id.Value] = record };

    public List<AgentRecord> Writes { get; } = [];

    public Task<Result<string>> SaveAsync(AgentRecord record, CancellationToken ct = default)
        => Task.FromResult(Result.Success("saved"));

    public Task<Result<string>> UpdateAsync(AgentRecord record, CancellationToken ct = default)
    {
      Writes.Add(record);
      _records[record.Id.Value] = record;
      return Task.FromResult(Result.Success("updated"));
    }

    public Task<Result<AgentRecord>> GetAsync(AgentId id, CancellationToken ct = default) =>
        Task.FromResult(_records.TryGetValue(id.Value, out AgentRecord? record)
            ? Result.Success(record)
            : Result.Failure<AgentRecord>(new DomainError("NotFound", "not found")));

    public Task<Result<string>> AppendMessageAsync(AgentId id, Message message,
        CancellationToken ct = default) => Task.FromResult(Result.Success("appended"));

    public Task<Result<string>> ReplaceTranscriptAsync(AgentId id,
        IReadOnlyList<Message> messages, CancellationToken ct = default) =>
        Task.FromResult(Result.Success(id.ToString()));

    public Task<Result<IReadOnlyList<Message>>> GetTranscriptAsync(AgentId id,
        CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<Message>>([]));

    public Task<Result<IReadOnlyList<AgentRecord>>> ListAllAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<AgentRecord>>([.. _records.Values]));
  }

  /// <summary>The root record a launched session starts from: Running, as the spawner saves it.
  ///     </summary>
  private static AgentRecord RootRecord(AgentId id) => new(
      id, AgentStatus.Running, null, "test/model", null, "a node's brief",
      DateTimeOffset.UtcNow, null, null, "openrouter", "C:\\work\\demo");

  /// <summary>Builds a session view-model over a recording store, so the row it writes is read
  ///     back rather than inferred.</summary>
  private static AgentSessionViewModel Session(AgentId id, RecordingStore store, TurnRunner runner)
  {
    AgentSessionViewModel? vmRef = null;
    AgentSessionViewModel vm = new(
        runner,
        new RootSessionLifecycle(store),
        id,
        new Conversation(),
        provider: "OpenRouter",
        modelId: "test/model",
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = @"C:\work\demo",
          UiStreamSink = e => vmRef!.ApplyUiStreamEventAsync(e),
          UiMarshal = action => action(),
        });
    vmRef = vm;
    return vm;
  }

  /// <summary>THE DEFECT: a node's wait must end when the node's turn ends. Before this fix the
  ///     wait never completed, because it waited for a settle fact a root session never publishes.
  ///     </summary>
  [Fact]
  public async Task AwaitAsync_EndsWhenTheNodesTurnEnds()
  {
    AgentId id = AgentId.NewId();
    RecordingStore store = new(RootRecord(id));
    AgentSessionViewModel vm = Session(id, store,
        static (command, ct, callbacks, onNotice) => Task.FromResult(Result.Success("the node's report")));
    AgentTabViewModel tab = new(TestFixtures.FakeSessionFor(vm), vm);
    using AgentSettlementWatcher watcher = new(
        new InProcessAgentEvents(), store, tab.FindCellViewModel);

    Task<Result<WorkflowSessionOutcome>> waiting = watcher.AwaitAsync(id,
        TestContext.Current.CancellationToken);
    await vm.SubmitAsync("a node's brief").ConfigureAwait(true);

    Result<WorkflowSessionOutcome> outcome = await waiting.WaitAsync(TestCeiling.Value,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(outcome.IsSuccess, outcome.Error?.Message);
    Assert.Equal(WorkflowNodeStatus.Succeeded, outcome.Value.Status);
    Assert.Equal("the node's report", outcome.Value.Report);
  }

  /// <summary>A node whose turn FAILED settles as a failed node, and its report is the turn's own
  ///     failure line, so the run states what went wrong rather than that nothing was said.
  ///     </summary>
  [Fact]
  public async Task AwaitAsync_ReportsAFailedTurnAsAFailedNode_CarryingItsLine()
  {
    AgentId id = AgentId.NewId();
    RecordingStore store = new(RootRecord(id));
    AgentSessionViewModel vm = Session(id, store,
        static (command, ct, callbacks, onNotice) => Task.FromResult(Result.Failure<string>(
            new DomainError("ProviderError", "the provider refused the call."))));
    AgentTabViewModel tab = new(TestFixtures.FakeSessionFor(vm), vm);
    using AgentSettlementWatcher watcher = new(
        new InProcessAgentEvents(), store, tab.FindCellViewModel);

    Task<Result<WorkflowSessionOutcome>> waiting = watcher.AwaitAsync(id,
        TestContext.Current.CancellationToken);
    await vm.SubmitAsync("a node's brief").ConfigureAwait(true);

    Result<WorkflowSessionOutcome> outcome = await waiting.WaitAsync(TestCeiling.Value,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(outcome.IsSuccess, outcome.Error?.Message);
    Assert.Equal(WorkflowNodeStatus.Failed, outcome.Value.Status);
    Assert.Contains("ProviderError", outcome.Value.Report, StringComparison.Ordinal);
  }

  /// <summary>A turn that already ended before the wait registered still answers: the outcome
  ///     source is armed at construction, so the wait is not a race against the turn.
  ///     </summary>
  [Fact]
  public async Task AwaitAsync_AnswersATurnThatEndedBeforeTheWaitRegistered()
  {
    AgentId id = AgentId.NewId();
    RecordingStore store = new(RootRecord(id));
    AgentSessionViewModel vm = Session(id, store,
        static (command, ct, callbacks, onNotice) => Task.FromResult(Result.Success("early answer")));
    AgentTabViewModel tab = new(TestFixtures.FakeSessionFor(vm), vm);
    using AgentSettlementWatcher watcher = new(
        new InProcessAgentEvents(), store, tab.FindCellViewModel);

    await vm.SubmitAsync("a node's brief").ConfigureAwait(true);
    Result<WorkflowSessionOutcome> outcome = await watcher.AwaitAsync(id,
        TestContext.Current.CancellationToken).WaitAsync(TestCeiling.Value,
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(outcome.IsSuccess, outcome.Error?.Message);
    Assert.Equal(WorkflowNodeStatus.Succeeded, outcome.Value.Status);
  }

  /// <summary>A finished turn writes the session's terminal row, which is where its caller reads
  ///     the report from - and a row left Running is the stranded state this fix removes.
  ///     </summary>
  [Fact]
  public async Task AFinishedTurn_WritesTheSessionsTerminalRow()
  {
    AgentId id = AgentId.NewId();
    RecordingStore store = new(RootRecord(id));
    AgentSessionViewModel vm = Session(id, store,
        static (command, ct, callbacks, onNotice) => Task.FromResult(Result.Success("the report")));

    await vm.SubmitAsync("a node's brief").ConfigureAwait(true);

    AgentRecord last = store.Writes[^1];
    Assert.Equal(AgentStatus.Completed, last.Status);
    Assert.Equal("the report", last.FinalReport);
    _ = Assert.NotNull(last.CompletedAt);
  }

  /// <summary>A second turn puts the row back to Running, so a record never claims a session is at
  ///     rest while it works.</summary>
  [Fact]
  public async Task ASecondTurn_PutsTheRowBackToRunning()
  {
    AgentId id = AgentId.NewId();
    RecordingStore store = new(RootRecord(id));
    AgentSessionViewModel vm = Session(id, store,
        static (command, ct, callbacks, onNotice) => Task.FromResult(Result.Success("ack")));

    await vm.SubmitAsync("first").ConfigureAwait(true);
    Assert.Equal(AgentStatus.Completed, store.Writes[^1].Status);


    await vm.SubmitAsync("second").ConfigureAwait(true);

    Assert.Contains(store.Writes, write => write.Status == AgentStatus.Running);
    Assert.Equal(AgentStatus.Completed, store.Writes[^1].Status);
  }
}
