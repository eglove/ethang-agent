using System.Text.Json;
using StreamJsonRpc;

namespace eThangAgent.Lsp.ACL;

/// <summary>The one wire shape both ends of the daemon pipe speak: JSON-RPC over the pipe
/// with Content-Length framing, serialized by System.Text.Json with camelCase members so
/// the ACL keeps a single JSON stack.</summary>
internal static class LspPipeWire
{
  /// <summary>The error a daemon answers hello with when the caller names a workspace it
  ///     does not serve. The client turns it into <see cref="LspWorkspaceMismatchException"/>.
  ///     </summary>
  public const int WorkspaceMismatchErrorCode = 1;

  public static JsonRpc Create(Stream stream, object? target = null)
  {
    // The JsonRpc owns the handler and the formatter, so disposing it disposes both.
#pragma warning disable CA2000 // Ownership transfers to the JsonRpc below.
    SystemTextJsonFormatter formatter = new()
    {
      JsonSerializerOptions = new JsonSerializerOptions
      {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
      },
    };
    HeaderDelimitedMessageHandler handler = new(stream, formatter);
    JsonRpc rpc = new(handler, target)
    {
      // Handlers run on the thread pool: a request must never be marshalled onto whatever
      // context happened to open the connection.
      SynchronizationContext = null,
    };
#pragma warning restore CA2000
    rpc.StartListening();
    return rpc;
  }
}
