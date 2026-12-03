using eThangAgent.WorkflowDomain;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Declarative;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>An agent node in a document becomes a harness session: it launches through the runner,
///     waits for the session to settle, and the report it settles with is what a later node reads.
///     <para>EVERY CASE RUNS THE REAL RUNTIME on a real document. The runner and the completion
///     gate are fakes, because this step's subject is the bridge rather than the launcher; the
///     graph, the checkpoints and the event stream are the runtime's own.</para></summary>
public sealed class SessionNodeTests
{
  private const string OneNodeThenAReader = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: InvokeAzureAgent
            id: ask
            agent:
              name: worker
            input:
              messages: ="score the pull request"
            output:
              messages: Topic.Report
          - kind: SetVariable
            id: read_it
            variable: Topic.Seen
            value: =Topic.Report
      """;

  private const string TwoNodes = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: InvokeAzureAgent
            id: first
            agent:
              name: worker
            input:
              messages: ="do the first thing"
            output:
              messages: Topic.First
          - kind: InvokeAzureAgent
            id: second
            agent:
              name: worker
            input:
              messages: =Topic.First
            output:
              messages: Topic.Second
      """;

  [Fact]
  public async Task AnAgentNode_LaunchesOneSession_WithTheNodesOwnPrompt()
  {
    FakeWorkflowSessionRunner runner = new() { Report = "the review is fine" };

    _ = await RunAsync(OneNodeThenAReader, runner, new FakeWorkflowCompletionGate(), 1);

    WorkflowSessionRequest request = Assert.Single(runner.Requests);
    Assert.Equal("score the pull request", request.Prompt);
    Assert.Equal("ask", request.Label);
    Assert.Equal(WorkflowDefinition.DefaultMaxConcurrency, request.MaxConcurrency);
  }

  [Fact]
  public async Task TheSettledSessionsReport_IsWhatTheNextNodeReads()
  {
    FakeWorkflowSessionRunner runner = new() { Report = "the report the session produced" };

    _ = await RunAsync(TwoNodes, runner, new FakeWorkflowCompletionGate(), 1);

    Assert.Equal(2, runner.Requests.Count);
    Assert.Equal("do the first thing", runner.Requests[0].Prompt);
    Assert.Equal("the report the session produced", runner.Requests[1].Prompt);
    Assert.Equal("second", runner.Requests[1].Label);
  }

  [Fact]
  public async Task AFailedSession_FailsTheRun_NamingTheActionAndTheSession()
  {
    FakeWorkflowSessionRunner runner = new()
    {
      Status = WorkflowNodeStatus.Failed,
      Report = "the build would not compile",
    };

    List<WorkflowEvent> events = await RunAsync(OneNodeThenAReader, runner, new FakeWorkflowCompletionGate(), 1);

    string message = Describe(Assert.Single(events.OfType<WorkflowErrorEvent>()).Data);
    Assert.Contains("ask", message, StringComparison.Ordinal);
    Assert.Contains("session-1", message, StringComparison.Ordinal);
    Assert.Contains("the build would not compile", message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ASessionThatSettlesWithoutAFreshCommand_IsRefusedWithTheGatesCode()
  {
    FakeWorkflowSessionRunner runner = new() { Report = "all done" };
    FakeWorkflowCompletionGate gate = new() { Allowed = false };

    List<WorkflowEvent> events = await RunAsync(OneNodeThenAReader, runner, gate, 1);

    string message = Describe(Assert.Single(events.OfType<WorkflowErrorEvent>()).Data);
    Assert.Contains(WorkflowCompletionGateCodes.NotFresh, message, StringComparison.Ordinal);
    Assert.Contains("ask", message, StringComparison.Ordinal);
    Assert.Equal("session-1", Assert.Single(gate.Asked));
  }

  [Fact]
  public async Task AGateThatCannotAnswer_FailsTheNodeWithItsOwnCode()
  {
    FakeWorkflowSessionRunner runner = new();
    FakeWorkflowCompletionGate gate = new()
    {
      Error = new SharedKernel.DomainError("GateUnavailable", "the workspace could not be read"),
    };

    List<WorkflowEvent> events = await RunAsync(OneNodeThenAReader, runner, gate, 1);

    string message = Describe(Assert.Single(events.OfType<WorkflowErrorEvent>()).Data);
    Assert.Contains("GateUnavailable", message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AFailureToLaunch_FailsTheNodeWithTheRunnersCode()
  {
    FakeWorkflowSessionRunner runner = new()
    {
      LaunchError = new SharedKernel.DomainError("SessionLaunchFailed",
          "no model is configured for this workspace"),
    };

    List<WorkflowEvent> events = await RunAsync(OneNodeThenAReader, runner, new FakeWorkflowCompletionGate(), 1);

    string message = Describe(Assert.Single(events.OfType<WorkflowErrorEvent>()).Data);
    Assert.Contains("SessionLaunchFailed", message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AnAgentNodeWithNoInput_IsRefusedBeforeAnySessionIsLaunched()
  {
    const string NoInput = """
        kind: Workflow
        name: probe
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: InvokeAzureAgent
              id: silent
              agent:
                name: worker
        """;
    FakeWorkflowSessionRunner runner = new();

    List<WorkflowEvent> events = await RunAsync(NoInput, runner, new FakeWorkflowCompletionGate(), 1);

    Assert.Empty(runner.Requests);
    Assert.Contains("SessionNodeHasNoInput",
        Describe(Assert.Single(events.OfType<WorkflowErrorEvent>()).Data), StringComparison.Ordinal);
  }

  [Fact]
  public async Task TheSecondNode_NamesTheSessionThatRanTheFirst()
  {
    FakeWorkflowSessionRunner runner = new();

    _ = await RunAsync(TwoNodes, runner, new FakeWorkflowCompletionGate(), 1);

    Assert.Null(runner.Requests[0].PredecessorSessionId);
    Assert.Equal("session-1", runner.Requests[1].PredecessorSessionId);
  }

  [Fact]
  public async Task AnAgentNodeInsideAForeach_LaunchesASessionPerItem()
  {
    const string FanOut = """
        kind: Workflow
        name: probe
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: SetVariable
              id: seed
              variable: Topic.Items
              value: =["a","b","c","d"]
            - kind: Foreach
              id: each
              items: =Topic.Items
              value: Local.Item
              actions:
                - kind: InvokeAzureAgent
                  id: work
                  agent:
                    name: worker
                  input:
                    messages: =Local.Item
                  output:
                    messages: Local.Answer
        """;
    FakeWorkflowSessionRunner runner = new();

    _ = await RunAsync(FanOut, runner, new FakeWorkflowCompletionGate(), 2);

    Assert.Equal(4, runner.Requests.Count);
    Assert.Equal(["a", "b", "c", "d"], runner.Requests.Select(r => r.Prompt));
    Assert.All(runner.Requests, r => Assert.Equal("work", r.Label));
  }

  /// <summary>Runs a document against the real runtime and returns its events.</summary>
  private static async Task<List<WorkflowEvent>> RunAsync(string yaml,
      FakeWorkflowSessionRunner runner, IWorkflowCompletionGate gate, int maxConcurrency)
  {
    using WorkflowConcurrencyGate slots = new(maxConcurrency);
    SessionResponseAgentProvider provider = new(runner, slots, maxConcurrency,
        WorkflowDocument.Read(yaml).Document!.Actions, gate);
    Microsoft.Agents.AI.Workflows.Workflow graph = DeclarativeWorkflowBuilder.Build<string>(
        new StringReader(yaml), new DeclarativeWorkflowOptions(provider));
    List<WorkflowEvent> events = [];
    CancellationToken ct = TestContext.Current.CancellationToken;
#pragma warning disable CA2007
    await using StreamingRun run = await InProcessExecution.RunStreamingAsync(
        graph, "go", CheckpointManager.CreateInMemory(), Guid.NewGuid().ToString("N"), ct)
        .ConfigureAwait(true);
    await foreach (WorkflowEvent source in run.WatchStreamAsync(ct).ConfigureAwait(true))
    {
      events.Add(source);
    }
#pragma warning restore CA2007

    return events;
  }

  /// <summary>A fault's message, unwrapped from the invocation wrapper the runtime adds when a
  ///     handler throws.</summary>
  private static string Describe(object? fault) => fault switch
  {
    null => string.Empty,
    Exception { InnerException: { } inner } => inner.Message,
    Exception outer => outer.Message,
    _ => fault.ToString() ?? string.Empty,
  };
}
