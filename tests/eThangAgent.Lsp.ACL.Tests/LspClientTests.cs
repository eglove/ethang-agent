using System.Text;
using System.Text.Json;
using eThangAgent.Lsp.ACL;

// JSON002 fires only in the format/IDE host; the pragma pair is the repo's named pattern.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.Lsp.ACL.Tests;

public class LspClientTests
{
  [Fact]
  public async Task ServerRequest_UnknownMethod_ReturnsMethodNotFoundAndContinues()
  {
    using MemoryStream input = new();
    using MemoryStream output = new();
    LspJsonRpcTransport transport = new(input, output, TimeSpan.FromSeconds(2));
    transport.EnqueueIncomingForTest("{\"jsonrpc\":\"2.0\",\"id\":99,\"method\":\"custom/unknown\",\"params\":{}}");
    transport.EnqueueIncomingForTest("{\"jsonrpc\":\"2.0\",\"method\":\"window/logMessage\",\"params\":{}}");
    transport.EnqueueIncomingForTest("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"ok\":true}}");
    LspRequestResult result = await transport.SendRequestAsync("initialize", "{}", TestContext.Current.CancellationToken);
    Assert.True(result.IsSuccess);
    Assert.Contains("\"ok\":true", result.ResultJson, StringComparison.Ordinal);
    await LspTestWait.UntilAsync(
        () => Encoding.UTF8.GetString(output.ToArray()).Contains("-32601", StringComparison.Ordinal),
        "the method-not-found reply to the unknown server request");
    string written = Encoding.UTF8.GetString(output.ToArray());
    Assert.Contains("99", written, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ServerRequest_WorkspaceConfiguration_AnsweredWithOneNullPerItem()
  {
    using MemoryStream input = new();
    using MemoryStream output = new();
    LspJsonRpcTransport transport = new(input, output, TimeSpan.FromSeconds(2));
    transport.EnqueueIncomingForTest(
        "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"workspace/configuration\",\"params\":{\"items\":[{},{}]}}");
    transport.EnqueueIncomingForTest("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}");
    _ = await transport.SendRequestAsync("initialize", "{}", TestContext.Current.CancellationToken);
    await LspTestWait.UntilAsync(
        () => Encoding.UTF8.GetString(output.ToArray()).Contains("\"id\":7", StringComparison.Ordinal),
        "the reply to the configuration pull");
    string written = Encoding.UTF8.GetString(output.ToArray());
    Assert.Contains("\"result\":[null,null]", written, StringComparison.Ordinal);
    Assert.DoesNotContain("-32601", written, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ServerRequest_RegisterCapability_AnsweredWithNullResultAndCapabilityRaised()
  {
    using MemoryStream input = new();
    using MemoryStream output = new();
    LspJsonRpcTransport transport = new(input, output, TimeSpan.FromSeconds(2));
    transport.EnqueueIncomingForTest(
        "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"client/registerCapability\",\"params\":{\"registrations\":[{\"id\":\"a\",\"method\":\"textDocument/diagnostic\",\"registerOptions\":{}}]}}");
    transport.EnqueueIncomingForTest("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}");
    _ = await transport.SendRequestAsync("initialize", "{}", TestContext.Current.CancellationToken);
    await LspTestWait.UntilAsync(
        () => Encoding.UTF8.GetString(output.ToArray()).Contains("\"id\":3", StringComparison.Ordinal),
        "the reply to the capability registration");
    string written = Encoding.UTF8.GetString(output.ToArray());
    Assert.Contains("\"result\":null", written, StringComparison.Ordinal);
    Assert.DoesNotContain("-32601", written, StringComparison.Ordinal);
    Assert.Contains("textDocument/diagnostic", transport.DynamicRegistrations);
  }

  [Fact]
  public async Task Client_DynamicallyRegisteredDiagnostic_BecomesSupported()
  {
    using MemoryStream input = new();
    using MemoryStream output = new();
    LspJsonRpcTransport transport = new(input, output, TimeSpan.FromSeconds(2));
    transport.EnqueueIncomingForTest(
        "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"client/registerCapability\",\"params\":{\"registrations\":[{\"id\":\"a\",\"method\":\"textDocument/diagnostic\",\"registerOptions\":{}}]}}");
    transport.EnqueueIncomingForTest("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"capabilities\":{}}}");
    LspClient client = new(transport, new LspServerConfig("csharp", "srv", [], [".cs"]));
    _ = await client.InitializeAsync("file:///ws", TestContext.Current.CancellationToken);
    await LspTestWait.UntilAsync(
        () => transport.DynamicRegistrations.Contains("textDocument/diagnostic"),
        "the server's dynamic registration");
    Assert.False(client.Capabilities.DiagnosticPullProvider);
    LspRequestResult pull = await client.SendRequestAsync(
        "textDocument/diagnostic",
        "{\"textDocument\":{\"uri\":\"file:///ws/a.cs\"}}",
        TestContext.Current.CancellationToken);
    Assert.NotEqual("Unsupported", pull.ErrorCode);
  }

  [Fact]
  public async Task NeverResponds_TimesOutWithLabeledResult()
  {
    using MemoryStream input = new();
    using MemoryStream output = new();
    LspJsonRpcTransport transport = new(input, output, TimeSpan.FromMilliseconds(50));
    transport.UseSilentPeerForTest();
    LspRequestResult result = await transport.SendRequestAsync("initialize", "{}", TestContext.Current.CancellationToken);
    Assert.False(result.IsSuccess);
    Assert.Equal("Timeout", result.ErrorCode);
  }

  [Fact]
  public void Utf16Position_ConvertsLineCharacterAndBack()
  {
    string line = "a\uD83D\uDE00b";
    int utf16 = LspPositionConverter.ToUtf16Offset(line, 1);
    Assert.Equal(1, utf16);
    int utf16AfterEmoji = LspPositionConverter.ToUtf16Offset(line, 3);
    Assert.Equal(3, utf16AfterEmoji);
    int charOffset = LspPositionConverter.FromUtf16Offset(line, 3);
    Assert.Equal(3, charOffset);
    (int lineNo, int col) = LspPositionConverter.ToPosition(line, 3);
    Assert.Equal(0, lineNo);
    Assert.Equal(3, col);
  }

  [Fact]
  public void UriMapping_RoundTripsWindowsPath()
  {
    string path = "C:\\Users\\test\\file.cs";
    string uri = LspUriMapper.ToUri(path);
    Assert.StartsWith("file://", uri);
    Assert.Contains("file.cs", uri);
    string back = LspUriMapper.FromUri(uri);
    Assert.Equal(path, back);
  }

  [Fact]
  public void UriMapping_ReadsTheServersPercentEncodedWindowsForm()
  {
    // Roslyn reports a Windows file as 'file:///c%3A/...', whose LocalPath carries a
    // leading separator the platform's paths do not have.
    string back = LspUriMapper.FromUri("file:///c%3A/Users/test/file.cs");
    Assert.Equal(Path.GetFullPath("C:\\Users\\test\\file.cs"), back);
  }

  [Fact]
  public void ServerConfig_ClaimsExtensions()
  {
    LspServerConfig config = new("csharp", "omnisharp", [], [".cs"]);
    Assert.True(config.ClaimsExtension(".cs"));
    Assert.False(config.ClaimsExtension(".py"));
  }

  [Fact]
  public async Task Initialize_Handshake_RecordsCapabilitiesAndConsultsBeforeRequest()
  {
    using MemoryStream input = new();
    using MemoryStream output = new();
    LspJsonRpcTransport transport = new(input, output, TimeSpan.FromSeconds(2));
    transport.EnqueueIncomingForTest("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"capabilities\":{\"hoverProvider\":true}}}");
    LspClient client = new(transport, new LspServerConfig("csharp", "omnisharp", [], [".cs"]));
    LspRequestResult init = await client.InitializeAsync("file:///C:/ws", TestContext.Current.CancellationToken);
    Assert.True(init.IsSuccess);
    Assert.True(client.Capabilities.HoverProvider);
    Assert.False(client.Capabilities.DefinitionProvider);
    LspRequestResult hover = await client.SendRequestAsync("textDocument/definition", "{}", TestContext.Current.CancellationToken);
    Assert.False(hover.IsSuccess);
    Assert.Equal("Unsupported", hover.ErrorCode);
  }
}

#pragma warning restore JSON002
