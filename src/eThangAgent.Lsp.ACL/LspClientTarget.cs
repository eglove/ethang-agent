using System.Globalization;
using System.Text.Json;
using StreamJsonRpc;

namespace eThangAgent.Lsp.ACL;

/// <summary>The client half of the language-server conversation: every request a server
///     makes of this client, and every notification it pushes. A method this type does not
///     declare is answered by <see cref="JsonRpc"/> with the JSON-RPC method-not-found
///     reply, so an unimplemented server request never stalls the session.</summary>
internal sealed class LspClientTarget
{
  private readonly HashSet<string> _registrations = [with(StringComparer.Ordinal)];
  private readonly Lock _gate = new();

  /// <summary>Receives every notification the server pushes, as the message the server
  ///     sent, so a consumer that already parses LSP notifications keeps parsing them.</summary>
  public Action<string>? NotificationHandler { get; set; }

  /// <summary>The methods the server registered through client/registerCapability.</summary>
  public IReadOnlyCollection<string> Registrations
  {
    get
    {
      lock (_gate)
      {
        return [.. _registrations];
      }
    }
  }

  /// <summary>Answers a configuration pull with one null per requested item: this client
  ///     holds no configuration for the server to read.</summary>
  [JsonRpcMethod("workspace/configuration", UseSingleObjectParameterDeserialization = true)]
  public static object?[] Configuration(JsonElement parameters)
  {
    int items = parameters.ValueKind == JsonValueKind.Object
        && parameters.TryGetProperty("items", out JsonElement array)
        && array.ValueKind == JsonValueKind.Array
            ? array.GetArrayLength()
            : 0;
    return new object?[items];
  }

  /// <summary>Records the methods a server registers after initialize and acknowledges
  ///     the registration. Roslyn registers textDocument/diagnostic this way and advertises
  ///     no static diagnosticProvider, so the record is the only evidence pull is available.
  ///     </summary>
  [JsonRpcMethod("client/registerCapability", UseSingleObjectParameterDeserialization = true)]
  public object? RegisterCapability(JsonElement parameters)
  {
    if (parameters.ValueKind == JsonValueKind.Object
        && parameters.TryGetProperty("registrations", out JsonElement registrations)
        && registrations.ValueKind == JsonValueKind.Array)
    {
      lock (_gate)
      {
        foreach (JsonElement registration in registrations.EnumerateArray())
        {
          if (registration.ValueKind == JsonValueKind.Object
              && registration.TryGetProperty("method", out JsonElement method)
              && method.GetString() is string name)
          {
            _ = _registrations.Add(name);
          }
        }
      }
    }

    return null;
  }

  [JsonRpcMethod("client/unregisterCapability", UseSingleObjectParameterDeserialization = true)]
  public static object? UnregisterCapability(JsonElement parameters) => null;

  [JsonRpcMethod("window/workDoneProgress/create", UseSingleObjectParameterDeserialization = true)]
  public static object? CreateWorkDoneProgress(JsonElement parameters) => null;

  [JsonRpcMethod("workspace/workspaceFolders", UseSingleObjectParameterDeserialization = true)]
  public static object? WorkspaceFolders(JsonElement parameters) => null;

  [JsonRpcMethod("textDocument/publishDiagnostics", UseSingleObjectParameterDeserialization = true)]
  public void PublishDiagnostics(JsonElement parameters)
    => Forward("textDocument/publishDiagnostics", parameters);

  /// <summary>Announces that the server finished loading the workspace. The notification
  ///     carries no parameters, so the method declares none: a parameter would have to be
  ///     bound from a member the message does not have, and the announcement would be dropped.
  ///     </summary>
  [JsonRpcMethod("workspace/projectInitializationComplete")]
  public void ProjectInitializationComplete()
    => Forward("workspace/projectInitializationComplete", default);

  /// <summary>Hands a notification to the registered handler as the message the server
  ///     sent, so the handler's own parsing is unchanged by the transport underneath it.
  ///     </summary>
  private void Forward(string method, JsonElement parameters)
  {
    Action<string>? handler = NotificationHandler;
    if (handler is null)
    {
      return;
    }

    string paramsJson = parameters.ValueKind == JsonValueKind.Undefined ? "null" : parameters.GetRawText();
    handler("{\"jsonrpc\":\"2.0\",\"method\":" + JsonSerializer.Serialize(method) + ",\"params\":" + paramsJson + "}");
  }
}
