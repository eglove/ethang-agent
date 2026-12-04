using System.Text.Json;
using eThangAgent.ToolDomain.Mcp;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Composition;

/// <summary>The workflow tool seam, adapted onto the harness's MCP access.
///     <para>ONE IMPLEMENTATION, ONE APPROVAL GATE, ONE POOL. A workflow's tool node calls the
///     same <see cref="IMcpServerAccess"/> the model's own mcp tool calls, so a server the user
///     has not approved is refused here for the same reason and with the same code - a second
///     path to the same servers would be a second place a trust decision could be missed.
///     </para>
///     <para>A FAILURE IS A RESULT. The seam answers a typed refusal rather than throwing, so a
///     node whose tool call was refused reports the refusal instead of failing the run with a
///     stack trace.</para></summary>
/// <param name="access">The MCP surface the harness dispatches through.</param>
public sealed class WorkflowToolInvoker(IMcpServerAccess access) : IWorkflowToolInvoker
{
  private readonly IMcpServerAccess _access = access ?? throw new ArgumentNullException(nameof(access));

  /// <inheritdoc />
  public async Task<WorkflowToolResult> InvokeAsync(string server, string tool,
      string argumentsJson, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(server);
    ArgumentException.ThrowIfNullOrWhiteSpace(tool);
    ArgumentNullException.ThrowIfNull(argumentsJson);

    McpOutcome outcome = await _access.ExecuteAsync(
        new McpCommand.CallTool(server, tool, Parse(argumentsJson)), ct).ConfigureAwait(false);
    return outcome switch
    {
      McpOutcome.Called called => new WorkflowToolResult(called.Content, called.IsError),
      McpOutcome.Failure failure => WorkflowToolResult.Refused(failure.Code, failure.Message),
      _ => WorkflowToolResult.Refused("ToolCallUnexpected",
          $"the tool surface answered a {outcome.GetType().Name} for a call, which it cannot."),
    };
  }

  /// <summary>The node's arguments as the JSON object the MCP command carries.
  ///     <para>AN UNREADABLE ARGUMENTS OBJECT IS REFUSED BY NAME rather than defaulted to an
  ///     empty one: a call made with arguments the document meant and the harness could not read
  ///     would run the tool with the wrong input and report success.</para></summary>
  /// <param name="argumentsJson">The arguments the node declared.</param>
  private static JsonElement Parse(string argumentsJson)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(argumentsJson);
      return document.RootElement.Clone();
    }
    catch (JsonException ex)
    {
      throw new WorkflowInputException(
          "a tool node's arguments must be a JSON object; " + ex.Message);
    }
  }
}
