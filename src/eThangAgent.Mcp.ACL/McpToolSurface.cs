using eThangAgent.ToolDomain.Mcp;

namespace eThangAgent.Mcp.ACL;

/// <summary>One configured server and the session the pool holds for it, in configured
///     order.</summary>
/// <param name="Name">The server's config name.</param>
/// <param name="Session">The connected session, or null when the server could not be connected.</param>
public sealed record McpServerSession(string Name, IMcpClientSession? Session);

/// <summary>The MCP tools one turn advertises, resolved once per turn from the configured
///     servers in configured order.
///     <para>A NAME BELONGS TO THE FIRST SERVER THAT DECLARES IT. Two servers exposing the same
///     tool name would otherwise advertise the same name twice, which a model cannot call
///     unambiguously; the first configured server wins and the collision is reported once.
///     </para>
///     <para>A SERVER THAT CANNOT BE LISTED CONTRIBUTES NOTHING AND IS REPORTED. A server that
///     is unreachable, or whose tool list faults, must not take the turn down with it: the
///     remaining servers' tools are still advertised, and the failure is one notice naming the
///     server and the reason.</para></summary>
public sealed class McpToolSurface
{
  private McpToolSurface(IReadOnlyList<McpToolFunction> tools, IReadOnlyList<string> notices)
  {
    Tools = tools;
    Notices = notices;
  }

  /// <summary>The advertised tools, in configured-server order and each server's own order.
  ///     </summary>
  public IReadOnlyList<McpToolFunction> Tools { get; }

  /// <summary>One line per fact the model or the user must know about discovery: a server that
  ///     could not be listed, and a tool name a later server lost. Empty when every server
  ///     answered and no name collided.</summary>
  public IReadOnlyList<string> Notices { get; }

  /// <summary>Resolves the advertised tools over the configured servers, in the order given.
  ///     <paramref name="grants"/> narrows every advertised tool when the agent's contract
  ///     carries grants, and leaves them untouched when it carries none.</summary>
  /// <param name="servers">The configured servers with their sessions, in configured order.</param>
  /// <param name="grants">The ambient grant scope, or null for full reach.</param>
  /// <param name="ct">Cancels the listing.</param>
  public static async Task<McpToolSurface> DiscoverAsync(IReadOnlyList<McpServerSession> servers,
      IMcpGrantScope? grants, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(servers);
    List<McpToolFunction> tools = [];
    List<string> notices = [];
    HashSet<string> claimed = [with(StringComparer.Ordinal)];
    foreach (McpServerSession server in servers)
    {
      ArgumentNullException.ThrowIfNull(server);
      IReadOnlyList<McpToolInfo> listed = await ListAsync(server, notices, ct).ConfigureAwait(false);
      foreach (McpToolInfo info in listed)
      {
        if (!claimed.Add(info.Name))
        {
          notices.Add(CollisionNotice(info.Name, server.Name));
          continue;
        }

        tools.Add(new McpToolFunction(server.Name, server.Session!, info, grants));
      }
    }

    return new McpToolSurface(tools, notices);
  }

  /// <summary>One server's tool list, or an empty list plus a notice when the server has no
  ///     session or its listing faults.</summary>
  private static async Task<IReadOnlyList<McpToolInfo>> ListAsync(McpServerSession server,
      List<string> notices, CancellationToken ct)
  {
    if (server.Session is not { } session)
    {
      notices.Add(UnreachableNotice(server.Name));
      return [];
    }

    try
    {
      return await session.ListToolsAsync(ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
      throw;
    }
#pragma warning disable CA1031 // A server that cannot be listed contributes no tool; the turn continues with the rest.
    catch (Exception ex)
#pragma warning restore CA1031
    {
      notices.Add(ListingFailedNotice(server.Name, ex.Message));
      return [];
    }
  }

  private static string UnreachableNotice(string server) =>
      "[mcp] " + server + " is not connected, so it contributes no tool to this turn.";

  private static string ListingFailedNotice(string server, string reason) =>
      "[mcp] " + server + " could not list its tools, so it contributes none to this turn: " + reason;

  private static string CollisionNotice(string tool, string server) =>
      "[mcp] tool '" + tool + "' on " + server + " is not advertised: an earlier configured server "
      + "already declares that name, and the first one wins.";
}
