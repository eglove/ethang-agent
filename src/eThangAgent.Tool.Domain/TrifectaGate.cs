namespace eThangAgent.ToolDomain;

/// <summary>The lethal trifecta, tracked per session: untrusted content (a web page, an MCP
///     result, a community skill), private data (the app database, an arbitrary SQLite file,
///     the screen, a file outside the workspace), and an outbound channel (a fetch, an MCP
///     call, a shell). Once a session holds the first two, an outbound call is refused: the
///     combination is the vulnerability, and a prompt cannot be the control that prevents it.
///     <para>THE GATE IS ADVISORY IN ONE DIRECTION ONLY: it refuses the call and says why, so
///     the model can tell the user what would unblock it. The user grants the outbound channel
///     for the session by quoting the URL they want reached in a message.</para>
///     <para>MUTABLE AND PROCESS-LOCAL, like <see cref="SessionPathGrants"/>: the taint lives
///     as long as the session that accumulated it.</para></summary>
/// <param name="workspaceRoot">The workspace root, or null when the caller does not know it.
///     A rooted read inside a known root is the workspace's own work and not private data;
///     with no root the gate fails closed and treats every rooted read as private.</param>
public sealed class TrifectaGate(string? workspaceRoot = null)
{
  /// <summary>Verbatim prefix of the refusal the model reads.</summary>
  public const string RefusalPrefix = "Error [TrifectaGate]: ";

  private static readonly HashSet<string> IngressTools =
  [
with(StringComparer.Ordinal),     "web_fetch", "web_search", "http_request", "mcp", "skill_registry", "skill_search",
  ];


  private static readonly HashSet<string> OutboundTools =
  [
with(StringComparer.Ordinal),     "web_fetch", "web_search", "http_request", "mcp", "exec",
  ];

  private static readonly HashSet<string> PrivateTools =
  [
with(StringComparer.Ordinal),     "db_query", "db_schema", "sqlite_query", "computer",
  ];

  private readonly Lock _gate = new();
  private bool _untrusted;
  private bool _private;
  private bool _outboundGranted;

  /// <summary>True once the session has ingested untrusted content.</summary>
  public bool HasUntrustedContent
  {
    get
    {
      lock (_gate)
      {
        return _untrusted;
      }
    }
  }

  /// <summary>True once the session has read private data.</summary>
  public bool HasPrivateData
  {
    get
    {
      lock (_gate)
      {
        return _private;
      }
    }
  }

  /// <summary>True once the user has granted the outbound channel for this session.</summary>
  public bool OutboundGranted
  {
    get
    {
      lock (_gate)
      {
        return _outboundGranted;
      }
    }
  }

  /// <summary>True when a quoted message token names an outbound destination rather than a
  ///     file path: an http or https URL. The user quoting one grants the outbound channel.
  ///     </summary>
  /// <param name="token">The quoted token, without its quotes.</param>
  public static bool IsOutboundGrant(string token)
  {
    ArgumentNullException.ThrowIfNull(token);
    return token.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || token.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>Grants the outbound channel for this session.</summary>
  public void GrantOutbound()
  {
    lock (_gate)
    {
      _outboundGranted = true;
    }
  }

  /// <summary>Observes one call about to run: returns the refusal text when the call would
  ///     complete the trifecta, and otherwise records what the call adds to the taint and
  ///     returns null. A refused call records nothing, because it never ran.</summary>
  /// <param name="toolName">The tool the call names.</param>
  /// <param name="arguments">The call's arguments, verbatim from the model.</param>
  public string? Observe(string toolName, string arguments)
  {
    ArgumentNullException.ThrowIfNull(toolName);
    bool outbound = OutboundTools.Contains(toolName);
    bool ingress = IngressTools.Contains(toolName);
    bool privateRead = PrivateTools.Contains(toolName) || IsPrivateRead(toolName, arguments);

    lock (_gate)
    {
      if (outbound && _untrusted && _private && !_outboundGranted)
      {
        return Refusal(toolName);
      }

      _untrusted |= ingress;
      _private |= privateRead;
    }

    return null;
  }

  private static string Refusal(string toolName) =>
      RefusalPrefix
      + $"'{toolName}' is refused: this session holds both untrusted content and private data, "
      + "and this call would carry data out. Ask the user to quote the URL they want reached "
      + "(\"@\"https://...) in a message to grant the outbound channel for this session.";

  private bool IsPrivateRead(string toolName, string arguments)
  {
    if (!string.Equals(toolName, "read", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(arguments))
    {
      return false;
    }

    string? path = PathArgument(arguments);
    return !string.IsNullOrWhiteSpace(path)
        && Path.IsPathRooted(path)
        && (workspaceRoot is null || !IsInsideWorkspace(path));
  }

  private bool IsInsideWorkspace(string path)
  {
    string root = workspaceRoot!.TrimEnd('\\', '/');
    return string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
  }

  private static string? PathArgument(string arguments)
  {
    try
    {
      using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(arguments);
      return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
          && document.RootElement.TryGetProperty("path", out System.Text.Json.JsonElement path)
          && path.ValueKind == System.Text.Json.JsonValueKind.String
          ? path.GetString()
          : null;
    }
    catch (System.Text.Json.JsonException)
    {
      return null;
    }
  }
}
