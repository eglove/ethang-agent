namespace eThangAgent.WorkflowDomain;

/// <summary>The seam a workflow's in-process tool node calls through: one configured tool, by
///     the server the harness knows it under.
///     <para>THE WORKFLOW DOMAIN OWNS THIS INTERFACE AND NOTHING BEHIND IT. A document names a
///     server and a tool; what a server is, how it is reached, and whether the user approved it
///     are the Tool Domain's business, so the composition root adapts this seam onto the MCP
///     access the rest of the harness already uses - one implementation, one approval gate, one
///     pool.</para>
///     <para>A FAILURE IS A RESULT, NOT AN EXCEPTION. A refused or failed call is what the node
///     reports, and the runtime turns a thrown handler into a failed run with a stack trace
///     instead of the sentence a reader can act on.</para></summary>
public interface IWorkflowToolInvoker
{
  /// <summary>Calls one tool on one configured server.</summary>
  /// <param name="server">The configured server's name.</param>
  /// <param name="tool">The server-local tool name.</param>
  /// <param name="argumentsJson">The arguments object as JSON; empty object when the node
  ///     declares none.</param>
  /// <param name="ct">Cancellation.</param>
  Task<WorkflowToolResult> InvokeAsync(string server, string tool, string argumentsJson,
      CancellationToken ct = default);
}

/// <summary>What one tool call answered: the rendered text, or the refusal that stopped it.
///     <para>THE ERROR FLAG IS THE SERVER'S OWN. A tool that answers with an error is a
///     successful call carrying a failure, and a node's session needs to see that difference -
///     so the flag travels rather than being folded into the text.</para></summary>
/// <param name="Content">The rendered text content.</param>
/// <param name="IsError">True when the server reported the call itself failed.</param>
public sealed record WorkflowToolResult(string Content, bool IsError)
{
  /// <summary>A call that answered.</summary>
  /// <param name="content">The rendered text.</param>
  public static WorkflowToolResult Ok(string content) => new(content, false);

  /// <summary>A refusal the harness produced, rendered as the node's answer.</summary>
  /// <param name="code">The typed error code.</param>
  /// <param name="message">What went wrong, in the words a reader can act on.</param>
  public static WorkflowToolResult Refused(string code, string message) =>
      new($"Error [{code}]: {message}", true);
}
