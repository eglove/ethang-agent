namespace eThangAgent.ToolDomain.Mcp;

/// <summary>The grant id one MCP tool call resolves to: <c>mcp.server.tool</c>, the id the
///     grant scope is consulted with. Both doors to a server's tool - the dispatch tool's
///     <c>call</c> action and a directly advertised tool - derive the id here, so a grant that
///     admits one door admits the other.</summary>
public static class McpResolvedId
{
  /// <summary>The resolved id for one call.</summary>
  /// <param name="server">The configured server's name.</param>
  /// <param name="tool">The server-local tool name.</param>
  public static string For(string server, string tool)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(server);
    ArgumentException.ThrowIfNullOrWhiteSpace(tool);
    return $"mcp.{server}.{tool}";
  }
}
