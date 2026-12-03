using System.Text.Json;
using eThangAgent.ToolDomain.Mcp;
using Microsoft.Extensions.AI;

namespace eThangAgent.Mcp.ACL;

/// <summary>One configured server's tool as the runtime invokes it, so a model calls an MCP
///     tool directly instead of reaching it through the dispatch tool.
///     <para>THE ADVERTISEMENT IS THE SERVER'S OWN: the name, the description and the JSON
///     schema are the server's declaration carried verbatim. The harness never rewrites a
///     schema it did not author, so a parameter the server added is a parameter the model sees.
///     </para>
///     <para>THE GRANT CHECK RUNS BEFORE ANYTHING LEAVES THE PROCESS. The resolved id
///     (mcp.server.tool) is the same id the dispatch tool re-checks, so a call outside the
///     agent's grant set is refused in the grant contract's words and the server is never
///     contacted.</para>
///     <para>FAILURES ARE RESULTS. A server's error result becomes the server's own text marked
///     as an error, a call that faults becomes an error string, and a cancelled turn is the only
///     thing that propagates - an exception escaping here would fail the whole turn instead of
///     telling the model what went wrong.</para></summary>
public sealed class McpToolFunction : AIFunction
{
  private static readonly JsonElement EmptySchema = JsonSerializer.SerializeToElement(
      new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "object" });

  private readonly IMcpClientSession _session;
  private readonly McpToolInfo _info;
  private readonly IMcpGrantScope? _grants;
  private readonly string _resolvedId;

  /// <summary>Presents one tool of one configured server. <paramref name="server"/> is the
  ///     server's config name, which is what the grant id is derived from;
  ///     <paramref name="grants"/> narrows the surface when the agent's contract carries grants
  ///     and leaves it untouched when it carries none.</summary>
  /// <param name="server">The configured server's name.</param>
  /// <param name="session">The connected session the call is dispatched through.</param>
  /// <param name="info">The server's declaration of the tool.</param>
  /// <param name="grants">The ambient grant scope, or null for full reach.</param>
  public McpToolFunction(string server, IMcpClientSession session, McpToolInfo info,
      IMcpGrantScope? grants = null)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(server);
    ArgumentNullException.ThrowIfNull(session);
    ArgumentNullException.ThrowIfNull(info);
    ServerName = server;
    _session = session;
    _info = info;
    _grants = grants;
    _resolvedId = McpResolvedId.For(server, info.Name);
  }

  /// <summary>The configured server this tool belongs to.</summary>
  public string ServerName { get; }

  /// <inheritdoc />
  public override string Name => _info.Name;

  /// <inheritdoc />
  public override string Description => _info.Description ?? string.Empty;

  /// <inheritdoc />
  public override JsonElement JsonSchema => _info.InputSchema ?? EmptySchema;

  /// <summary>Runs the tool over the arguments the runtime handed in: the grant check first,
  ///     then the call, then the server's answer as the value the model reads.</summary>
  /// <param name="arguments">The arguments the model supplied.</param>
  /// <param name="cancellationToken">Cancels the call.</param>
  protected override async ValueTask<object?> InvokeCoreAsync(
      AIFunctionArguments arguments, CancellationToken cancellationToken)
  {
    ArgumentNullException.ThrowIfNull(arguments);
    if (_grants?.RefusalFor(_resolvedId) is { } refusal)
    {
      return refusal;
    }

    McpToolCallResult result;
    try
    {
      result = await _session.CallToolAsync(_info.Name, Serialize(arguments), cancellationToken)
          .ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
      throw;
    }
#pragma warning disable CA1031 // A call that faults becomes the text the model reads; an exception here would fail the whole turn.
    catch (Exception ex)
#pragma warning restore CA1031
    {
      return "Error [McpCallFailed]: " + _resolvedId + " could not complete: " + ex.Message;
    }

    return result.IsError ? ErrorContent(result) : result.Content;
  }

  /// <summary>The argument dictionary as the JSON object string the server reads. Values keep
  ///     the CLR type they arrived with, so an integer stays a JSON number and is never coerced
  ///     into text on the way back in.</summary>
  private static string Serialize(AIFunctionArguments arguments)
  {
    Dictionary<string, object?> values = [with(StringComparer.Ordinal)];
    foreach (KeyValuePair<string, object?> pair in arguments)
    {
      values[pair.Key] = pair.Value;
    }

    return JsonSerializer.Serialize(values);
  }

  /// <summary>A failed call's value: the server's text, then the same text as an error part so
  ///     the failure is marked rather than merely worded. The text rides first because a
  ///     consumer that reads only text still reads the server's own message.</summary>
  private static List<AIContent> ErrorContent(McpToolCallResult result) =>
      [new TextContent(result.Content), new ErrorContent(result.Content)];
}
