using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.AgentInfrastructure;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using eThangAgent.WorkspaceUiDomain;
using Microsoft.Extensions.DependencyInjection;
using Ag = eThangAgent.AgentDomain.Agent;

namespace eThangAgent.Desktop.Tests;

/// <summary>A background session the workspace UI launches is the shell's own, and its life is
///     bracketed by the same two host hooks a tab's session is: the host attaches a watchdog on
///     open and detaches it on close. A background session that never fires the close hook leaves
///     its watchdog, and the container behind it, attached for the window's whole life.</summary>
public sealed class BackgroundSessionLifecycleTests
{
  private sealed class ScriptedProvider : IModelProvider
  {
    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => Task.FromResult(Result.Success(new ModelResponse("scored", [])));
  }

  private sealed class RecordingStore(AgentId rootId) : IAgentStore
  {
    private readonly Dictionary<Guid, AgentRecord> _records = new()
    {
      [rootId.Value] = new AgentRecord(rootId, AgentStatus.Running, null, "test/model", null,
          "score this posting", DateTimeOffset.UtcNow, null, null, "openrouter", @"C:\ws\demo"),
    };

    public Task<Result<string>> SaveAsync(AgentRecord record, CancellationToken ct = default)
        => Task.FromResult(Result.Success("saved"));

    public Task<Result<string>> UpdateAsync(AgentRecord record, CancellationToken ct = default)
    {
      _records[record.Id.Value] = record;
      return Task.FromResult(Result.Success("updated"));
    }

    public Task<Result<AgentRecord>> GetAsync(AgentId id, CancellationToken ct = default)
        => Task.FromResult(_records.TryGetValue(id.Value, out AgentRecord? record)
            ? Result.Success(record)
            : Result.Failure<AgentRecord>(new DomainError("NotFound", "not found")));

    public Task<Result<string>> AppendMessageAsync(AgentId id, Message message,
        CancellationToken ct = default) => Task.FromResult(Result.Success("appended"));

    public Task<Result<string>> ReplaceTranscriptAsync(AgentId id,
        IReadOnlyList<Message> messages, CancellationToken ct = default)
        => Task.FromResult(Result.Success(id.ToString()));

    public Task<Result<IReadOnlyList<Message>>> GetTranscriptAsync(AgentId id,
        CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<Message>>([]));

    public Task<Result<IReadOnlyList<AgentRecord>>> ListAllAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<AgentRecord>>([.. _records.Values]));
  }

  private static AgentSession Session(AgentId rootId, IAgentStore store, IAgentEvents events,
      SessionModelPreferences? preferences = null)
  {
    ServiceProvider services = new ServiceCollection()
        .AddSingleton(store)
        .AddSingleton(events)
        .BuildServiceProvider();
    Conversation conversation = new();
    ModelConfig model = ModelConfig.Create("test/model", 128, 0.1f, 8192).Value!;
    Ag agent = new(new ScriptedProvider(), conversation, model, new ToolRegistry([]));
    return new AgentSession(
        services,
        rootId,
        conversation,
        new SendMessageCommandHandler(agent, conversation),
        new RootSessionLifecycle(store),
        model,
        WorkspaceRoot: @"C:\ws\demo",
        ProviderName: "openrouter",
        Inbox: new BoundedAgentMailbox(),
        ChildRuntime: new TestFixtures.StubAgentRuntime(),
        Preferences: preferences);
  }

  [Fact]
  public async Task RetiringABackgroundSession_InvokesSessionClosed_WithItsRootId()
  {
    AgentId rootId = AgentId.NewId();
    RecordingStore store = new(rootId);
    AgentSession session = Session(rootId, store, new InProcessAgentEvents());
    List<AgentId> opened = [];
    List<AgentId> closed = [];
    MainViewModel vm = new(
        (_, _) => Task.FromResult(Result.Success(session)),
        new MainViewModelOptions
        {
          WorkspaceRoot = @"C:\ws\demo",
          UiMarshal = action => action(),
          UiStreamSink = _ => Task.CompletedTask,
          SessionOpened = s => opened.Add(s.RootId),
          SessionClosed = id => closed.Add(id),
        });

    Result<WorkspaceUiAgentOutcome> settled = await vm.UiHost.AgentTurns
        .RunAsync(new WorkspaceUiAgentTurn("score this posting"),
            TestContext.Current.CancellationToken)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);

    Assert.True(settled.IsSuccess, settled.IsSuccess ? string.Empty : settled.Error.Message);
    Assert.Contains(rootId, opened);
    Assert.Contains(rootId, closed);
  }

  /// <summary>A turn that names only a model keeps the rest of the session's choice: the
  ///     workspace's routing variant, retention tier, effort, and sampling knobs survive a
  ///     launch that overrides the model alone.</summary>
  [Fact]
  public async Task AWorkspaceUiTurnNamingOnlyAModel_KeepsTheRestOfTheChoice()
  {
    AgentId rootId = AgentId.NewId();
    RecordingStore store = new(rootId);
    SessionModelPreferences preferences = new()
    {
      Entries = [new ModelSelectionEntry("stored/model")],
      ModelVariant = ModelVariant.Nitro,
      Retention = RetentionPolicy.SafetyRetention,
      ReasoningEffort = ReasoningEffort.High,
      Temperature = 0.4f,
    };
    AgentSession session = Session(rootId, store, new InProcessAgentEvents(), preferences);
    MainViewModel vm = new(
        (_, _) => Task.FromResult(Result.Success(session)),
        new MainViewModelOptions
        {
          WorkspaceRoot = @"C:\ws\demo",
          UiMarshal = action => action(),
          UiStreamSink = _ => Task.CompletedTask,
        });

    Result<WorkspaceUiAgentOutcome> settled = await vm.UiHost.AgentTurns
        .RunAsync(new WorkspaceUiAgentTurn("score this posting", Choice: ModelChoice.For("named/model")),
            TestContext.Current.CancellationToken)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken);

    Assert.True(settled.IsSuccess, settled.IsSuccess ? string.Empty : settled.Error.Message);
    Assert.Equal(["named/model"], preferences.ModelIds);
    Assert.Equal(ModelVariant.Nitro, preferences.ModelVariant);
    Assert.Equal(RetentionPolicy.SafetyRetention, preferences.Retention);
    Assert.Equal(ReasoningEffort.High, preferences.ReasoningEffort);
    Assert.Equal(0.4f, preferences.Temperature);
  }
}
