using eThangAgent.WorkflowDomain;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Declarative;
using Microsoft.Extensions.AI;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>The gate is the limit, and it is applied where the sessions are launched.
///     <para>THE OBSERVED-CONCURRENCY CASE IS THE POINT OF THIS FILE. It invokes the provider the
///     runtime calls four times at once and records the most sessions the runner ever had in
///     flight. A gate that exists but is never acquired fails it, because the four launches would
///     then overlap four deep - which is exactly what the unwired-gate defect looks like.</para>
///     <para>THE INVOCATIONS ARE CONCURRENT HERE ON PURPOSE. The framework's own fan-out is a
///     sequential loop (measured: a four-item Foreach peaks at one session in flight), so a
///     document-driven case cannot observe the limit at all; the provider's contract is what the
///     limit constrains, and it is driven directly.</para></summary>
public sealed class ConcurrencyGateTests
{
  private const string OneAgentNode = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: InvokeAzureAgent
            id: work
            agent:
              name: worker
            input:
              messages: ="do it"
            output:
              messages: Topic.Answer
      """;

  [Fact]
  public async Task FourConcurrentLaunches_WithALimitOfTwo_NeverHaveThreeInFlight()
  {
    FakeWorkflowSessionRunner runner = new() { Dwell = TimeSpan.FromMilliseconds(60) };
    using WorkflowConcurrencyGate gate = new(2);
    SessionResponseAgentProvider provider = Provider(runner, gate, 2);

    await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => InvokeAsync(provider))).ConfigureAwait(true);

    Assert.Equal(4, runner.Requests.Count);
    Assert.True(runner.PeakInFlight <= 2,
        $"the workflow declared a limit of 2 and {runner.PeakInFlight} sessions were in flight at once");
  }

  [Fact]
  public async Task FourConcurrentLaunches_WithALimitOfOne_RunOneSessionAtATime()
  {
    FakeWorkflowSessionRunner runner = new() { Dwell = TimeSpan.FromMilliseconds(30) };
    using WorkflowConcurrencyGate gate = new(1);
    SessionResponseAgentProvider provider = Provider(runner, gate, 1);

    await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => InvokeAsync(provider))).ConfigureAwait(true);

    Assert.Equal(4, runner.Requests.Count);
    Assert.Equal(1, runner.PeakInFlight);
  }

  [Fact]
  public async Task EveryRequest_CarriesTheWorkflowsDeclaredLimit()
  {
    FakeWorkflowSessionRunner runner = new();
    using WorkflowConcurrencyGate gate = new(3);
    SessionResponseAgentProvider provider = Provider(runner, gate, 3);

    await InvokeAsync(provider).ConfigureAwait(true);

    Assert.Equal(3, Assert.Single(runner.Requests).MaxConcurrency);
  }

  [Fact]
  public async Task TheGate_ReportsItsPeak_SoTheLimitIsObservable()
  {
    using WorkflowConcurrencyGate gate = new(2);
    CancellationToken ct = TestContext.Current.CancellationToken;

    IDisposable first = await gate.AcquireAsync(ct).ConfigureAwait(true);
    IDisposable second = await gate.AcquireAsync(ct).ConfigureAwait(true);

    Assert.Equal(2, gate.InFlight);
    Assert.Equal(2, gate.Peak);
    Assert.Equal(2, gate.MaxConcurrency);
    first.Dispose();
    second.Dispose();
    Assert.Equal(0, gate.InFlight);
  }

  [Fact]
  public void ALimitBelowOne_IsRefused_NamingTheValue()
  {
    WorkflowInputException refused = Assert.Throws<WorkflowInputException>(() => new WorkflowConcurrencyGate(0));

    Assert.Contains("0", refused.Message, StringComparison.Ordinal);
  }

  /// <summary>A document-driven fan-out, recorded as the framework's own behaviour: its loop runs
  ///     one iteration at a time, so the limit is never reached by a document alone.</summary>
  [Fact]
  public async Task ADocumentFanOut_RunsItsIterationsOneAtATime()
  {
    const string FourItems = """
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
    FakeWorkflowSessionRunner runner = new() { Dwell = TimeSpan.FromMilliseconds(10) };
    using WorkflowConcurrencyGate gate = new(4);
    SessionResponseAgentProvider provider = Provider(runner, gate, 4);

    _ = await RunDocumentAsync(FourItems, provider).ConfigureAwait(true);

    Assert.Equal(4, runner.Requests.Count);
    Assert.Equal(1, runner.PeakInFlight);
  }

  private static SessionResponseAgentProvider Provider(FakeWorkflowSessionRunner runner,
      WorkflowConcurrencyGate gate, int maxConcurrency) =>
      new(runner, gate, maxConcurrency, WorkflowDocument.Read(OneAgentNode).Document!.Actions);

  /// <summary>One agent invocation, drained the way the runtime drains it.</summary>
  private static async Task InvokeAsync(SessionResponseAgentProvider provider)
  {
    List<AgentResponseUpdate> updates = [];
    await foreach (AgentResponseUpdate update in provider.InvokeAgentAsync(
        "worker", null, null, [new ChatMessage(ChatRole.User, "do it")], null,
        TestContext.Current.CancellationToken).ConfigureAwait(true))
    {
      updates.Add(update);
    }

    _ = Assert.Single(updates);
  }

  private static async Task<List<WorkflowEvent>> RunDocumentAsync(string yaml,
      SessionResponseAgentProvider provider)
  {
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
}
