using System.Text.Json;
using eThangAgent.WorkflowDomain;
using Microsoft.Agents.AI.Workflows.Declarative;
using Microsoft.Extensions.AI;

namespace eThangAgent.Workflow.ACL;

/// <summary>The runtime's MCP seam, answered by the harness's own tool surface.
///     <para>THE RUNTIME REFUSES AN MCP NODE WITHOUT A HANDLER: measured - a document with an
///     <c>InvokeMcpTool</c> action builds and then fails the run with 'MCP tool handler not
///     configured'. A document that taught an MCP node without this would be teaching a node
///     that cannot run.</para>
///     <para>THE SERVER IS NAMED, NOT ADDRESSED. The runtime's handler receives a URL and a
///     label; a workflow document names the server the harness has configured, so the label is
///     what the invoker is asked for and the URL is only a fallback for a document that gives
///     no label. What a server is, and whether the user approved it, stays behind the seam.
///     </para>
///     <para>A FAILURE IS ANSWERED, NOT THROWN. The runtime turns a thrown handler into a failed
///     run carrying a stack trace; a refusal rendered as the call's content is what a reader can
///     act on, and it is what the node's own output variable then carries.</para></summary>
/// <param name="invoker">The harness's tool surface, or null on a host that has none.</param>
public sealed class WorkflowMcpToolHandler(IWorkflowToolInvoker? invoker = null) : IMcpToolHandler
{
  /// <summary>The arguments a document declared nothing for.</summary>
  private const string NoArguments = "{}";

  private readonly IWorkflowToolInvoker? _invoker = invoker;

  /// <inheritdoc />
  public async Task<McpServerToolResultContent> InvokeToolAsync(string serverUrl,
      string? serverLabel, string toolName, IDictionary<string, object?>? arguments,
      IDictionary<string, string>? headers, string? connectionName,
      CancellationToken cancellationToken = default)
  {
    _ = headers;
    _ = connectionName;
    string server = string.IsNullOrWhiteSpace(serverLabel) ? serverUrl : serverLabel;
    if (_invoker is null)
    {
      return new McpServerToolResultContent(WorkflowToolResult.Refused("ToolSurfaceUnavailable",
          "this host has no tool surface, so the node's tool call could not be made.").Content);
    }

    WorkflowToolResult result = await _invoker
        .InvokeAsync(server, toolName, Arguments(arguments), cancellationToken)
        .ConfigureAwait(false);
    return new McpServerToolResultContent(result.Content);
  }

  /// <summary>The node's arguments as the JSON object the tool surface takes.</summary>
  /// <param name="arguments">The arguments the runtime resolved from the document.</param>
  private static string Arguments(IDictionary<string, object?>? arguments) =>
      arguments is null or { Count: 0 }
          ? NoArguments
          : JsonSerializer.Serialize(arguments);
}
