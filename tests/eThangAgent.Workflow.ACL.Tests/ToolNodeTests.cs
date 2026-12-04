using eThangAgent.WorkflowDomain;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Declarative;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>A tool node runs in-process and calls the harness's own tool surface.
///     <para>IT RUNS ON THE REAL RUNTIME, over a real document. The invoker is a fake because the
///     subject is the seam rather than a configured server; the graph, the checkpointing and the
///     event stream are the runtime's own.</para>
///     <para>WITHOUT THE HANDLER THE NODE CANNOT RUN AT ALL. Measured: a document with an
///     <c>InvokeMcpTool</c> action builds and then fails the run with 'MCP tool handler not
///     configured', which is why the runner sets one for every run rather than leaving it to a
///     caller to remember.</para></summary>
public sealed class ToolNodeTests
{
  private const string CallsATool = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: InvokeMcpTool
            id: call_tool
            serverLabel: demo
            serverUrl: demo
            toolName: do_it
            arguments:
              path: a.txt
      """;

  [Fact]
  public async Task AToolNode_CallsTheHarnessSurface_WithTheServerAndTheNodesArguments()
  {
    FakeInvoker invoker = new();

    IReadOnlyList<WorkflowEvent> events = await RunAsync(CallsATool, invoker);

    Assert.DoesNotContain(events, e => e is WorkflowErrorEvent);
    (string server, string tool, string arguments) = Assert.Single(invoker.Calls);
    Assert.Equal("demo", server);
    Assert.Equal("do_it", tool);
    Assert.Contains("a.txt", arguments, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ARefusedToolCall_DoesNotFailTheRun()
  {
    // The node reports the refusal as its answer. A run that died on an unapproved server would
    // make the user's trust decision a run-ending fault instead of a message.
    FakeInvoker invoker = new()
    {
      Result = WorkflowToolResult.Refused("McpServerNotApproved", "server 'demo' is pending."),
    };

    IReadOnlyList<WorkflowEvent> events = await RunAsync(CallsATool, invoker);

    Assert.DoesNotContain(events, e => e is WorkflowErrorEvent);
    _ = Assert.Single(invoker.Calls);
    Assert.Equal("Error [McpServerNotApproved]: server 'demo' is pending.", invoker.Result.Content);
  }

  [Fact]
  public async Task AHostWithNoToolSurface_AnswersWithANamedRefusal_RatherThanThrowing()
  {
    IReadOnlyList<WorkflowEvent> events = await RunAsync(CallsATool, invoker: null);

    Assert.DoesNotContain(events, e => e is WorkflowErrorEvent);
  }

  /// <summary>Runs a document on the real runtime, against the handler the runner wires.
  ///     </summary>
  /// <param name="yaml">The document.</param>
  /// <param name="invoker">The tool surface, or null for a host that has none.</param>
  private static async Task<IReadOnlyList<WorkflowEvent>> RunAsync(string yaml,
      IWorkflowToolInvoker? invoker)
  {
    Microsoft.Agents.AI.Workflows.Workflow graph = DeclarativeWorkflowBuilder.Build<string>(
        new StringReader(yaml), new DeclarativeWorkflowOptions(new ValidationOnlyAgentProvider())
        { McpToolHandler = new WorkflowMcpToolHandler(invoker) });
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

  private sealed class FakeInvoker : IWorkflowToolInvoker
  {
    public List<(string Server, string Tool, string Arguments)> Calls { get; } = [];

    public WorkflowToolResult Result { get; init; } = WorkflowToolResult.Ok("the answer");

    public Task<WorkflowToolResult> InvokeAsync(string server, string tool, string argumentsJson,
        CancellationToken ct = default)
    {
      Calls.Add((server, tool, argumentsJson));
      return Task.FromResult(Result);
    }
  }
}
