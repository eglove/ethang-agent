using eThangAgent.ToolDomain.Mcp;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition.Tests;

/// <summary>The workflow tool seam, adapted onto the harness's MCP access: a workflow's tool node
///     calls the same surface the model's own mcp tool calls, so a server the user has not
///     approved is refused for the same reason and with the same code.
///     <para>A FAILURE IS A RESULT, NOT A THROW. The runtime turns a thrown handler into a failed
///     run carrying a stack trace; a refusal answered as the call's content is what a reader can
///     act on.</para></summary>
public class WorkflowToolInvokerTests
{
  // JSON002 fires only in the format/IDE host; the fixture below is deliberately JSON -
  // it is the arguments object a node declares, which is the seam's input.
#pragma warning disable JSON002 // Probable JSON string detected
  /// <summary>The arguments object a node declares, as the seam receives it.</summary>
  private const string Arguments = "{\"path\":\"a.txt\"}";
#pragma warning restore JSON002 // Probable JSON string detected

  [Fact]
  public async Task ACall_IsDispatched_WithTheServersNameAndTheNodesArguments()
  {
    FakeAccess access = new(new McpOutcome.Called("the answer", false));
    WorkflowToolInvoker invoker = new(access);

    WorkflowToolResult result = await invoker.InvokeAsync("demo", "do_it", Arguments,
        TestContext.Current.CancellationToken);

    Assert.Equal("the answer", result.Content);
    Assert.False(result.IsError);
    McpCommand.CallTool call = Assert.IsType<McpCommand.CallTool>(access.Last);
    Assert.Equal("demo", call.Server);
    Assert.Equal("do_it", call.Tool);
    Assert.Equal("a.txt", call.Arguments.GetProperty("path").GetString());
  }

  [Fact]
  public async Task AServersOwnErrorFlag_TravelsThrough()
  {
    WorkflowToolInvoker invoker = new(new FakeAccess(new McpOutcome.Called("it failed", true)));

    WorkflowToolResult result = await invoker.InvokeAsync("demo", "do_it", "{}",
        TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Equal("it failed", result.Content);
  }

  [Fact]
  public async Task ARefusedCall_IsAnsweredWithItsCode_NotThrown()
  {
    // An unapproved server is the case that matters: the trust decision is the user's, and the
    // node reports the refusal rather than the run dying on it.
    WorkflowToolInvoker invoker = new(new FakeAccess(new McpOutcome.Failure("McpServerNotApproved",
        "server 'demo' is pending; a server connects only after the user approves it.")));

    WorkflowToolResult result = await invoker.InvokeAsync("demo", "do_it", "{}",
        TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [McpServerNotApproved]:", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AnUnreadableArgumentsObject_IsRefusedByName()
  {
    WorkflowToolInvoker invoker = new(new FakeAccess(new McpOutcome.Called("never", false)));

    WorkflowInputException refusal = await Assert.ThrowsAsync<WorkflowInputException>(
        () => invoker.InvokeAsync("demo", "do_it", "not json",
            TestContext.Current.CancellationToken));

    Assert.Contains("JSON object", refusal.Message, StringComparison.Ordinal);
  }

  private sealed class FakeAccess(McpOutcome outcome) : IMcpServerAccess
  {
    public McpCommand? Last { get; private set; }

    public Task<McpOutcome> ExecuteAsync(McpCommand command, CancellationToken ct = default)
    {
      Last = command;
      return Task.FromResult(outcome);
    }
  }
}
