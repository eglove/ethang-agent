using System.ComponentModel;
using System.Text.Json;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain.Mcp;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace eThangAgent.Mcp.ACL.Tests;

/// <summary>One configured server's tools as the runtime invokes them: the schema a server
///     declares is the schema the model is shown, the arguments reach the server verbatim, a
///     grant refusal never reaches the server, and a server's own error text is what the model
///     reads. Every example runs over a fake <see cref="IMcpClientSession"/>; the last test
///     proves the SDK's own tool objects carry the server's schema over a real in-memory pair.
///     </summary>
// The fake session holds no resource: its dispose is a no-op, so no test owns it.
#pragma warning disable CA2000 // Use a using statement or using declaration
public class McpToolFunctionTests
{
  private const string SearchSchema =
      /*lang=json,strict*/ "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\"}},\"required\":[\"query\"]}";

  private static McpToolInfo SearchTool(string name = "search") => new(
      name, "Search the corpus.", InputSchema: JsonSerializer.Deserialize<JsonElement>(SearchSchema));

  private static AIFunctionArguments Query(string value)
  {
    AIFunctionArguments arguments = [];
    arguments["query"] = value;
    return arguments;
  }

  /// <summary>A server exposing one tool: the agent advertises that tool with the server's own
  ///     schema and forwards the arguments verbatim.</summary>
  [Fact]
  public async Task AdvertisedTool_CarriesTheServersSchema_AndForwardsArgumentsVerbatim()
  {
    FakeSession session = new() { Tools = [SearchTool()] };
    McpToolFunction function = new("demo", session, SearchTool());

    Assert.Equal("search", function.Name);
    Assert.Equal("Search the corpus.", function.Description);
    Assert.Equal(SearchSchema, function.JsonSchema.GetRawText());

    object? result = await function.InvokeAsync(Query("needle"),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("ok", result);
    (string Tool, string Json) call = Assert.Single(session.Calls);
    Assert.Equal("search", call.Tool);
    Assert.Equal(/*lang=json,strict*/ "{\"query\":\"needle\"}", call.Json);
  }

  /// <summary>A granted set that excludes the tool: the refusal is the grant contract and the
  ///     server is never contacted.</summary>
  [Fact]
  public async Task UngrantedTool_IsRefused_AndTheServerIsNeverContacted()
  {
    FakeSession session = new() { Tools = [SearchTool()] };
    McpToolFunction function = new("demo", session, SearchTool(),
        new McpGrantScope(new HashSet<string>(StringComparer.Ordinal) { "mcp.other.*" }));

    object? result = await function.InvokeAsync(Query("needle"),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.StartsWith("Error [GrantViolation]:", Assert.IsType<string>(result), StringComparison.Ordinal);
    Assert.Empty(session.Calls);
  }

  /// <summary>The same tool inside the granted set reaches the server.</summary>
  [Fact]
  public async Task GrantedTool_ReachesTheServer()
  {
    FakeSession session = new() { Tools = [SearchTool()] };
    McpToolFunction function = new("demo", session, SearchTool(),
        new McpGrantScope(new HashSet<string>(StringComparer.Ordinal) { "mcp.demo.*" }));

    object? result = await function.InvokeAsync(Query("needle"),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("ok", result);
    _ = Assert.Single(session.Calls);
  }

  /// <summary>Both doors to a server's tool resolve the same grant id, so a grant that admits
  ///     the dispatch tool's call action admits the directly advertised tool and the reverse.
  ///     </summary>
  [Fact]
  public async Task DirectToolAndDispatchTool_ResolveTheSameGrantId()
  {
    FakeSession session = new() { Tools = [SearchTool()] };
    McpGrantScope grants = new(new HashSet<string>(StringComparer.Ordinal) { "mcp.demo.search" });
    McpToolFunction function = new("demo", session, SearchTool(), grants);

    object? direct = await function.InvokeAsync(Query("needle"),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal("ok", direct);
    Assert.Null(grants.RefusalFor(McpResolvedId.For("demo", "search")));
    Assert.NotNull(grants.RefusalFor(McpResolvedId.For("demo", "other")));
  }

  /// <summary>A server error result: the model reads the server's own message and the result
  ///     carries the error marking, so the turn continues instead of failing.</summary>
  [Fact]
  public async Task ServerErrorResult_CarriesTheServersMessage_AndIsMarkedAnError()
  {
    FakeSession session = new() { Reply = "index unavailable", ReplyIsError = true };
    McpToolFunction function = new("demo", session, SearchTool());

    object? result = await function.InvokeAsync(Query("needle"),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    List<AIContent> contents = Assert.IsType<List<AIContent>>(result);
    Assert.Equal("index unavailable", Assert.IsType<TextContent>(contents[0]).Text);
    Assert.Equal("index unavailable", Assert.IsType<ErrorContent>(contents[1]).Message);
    Assert.Equal("index unavailable", new ChatMessage(ChatRole.Tool, contents).Text);
  }

  /// <summary>A server whose listing fails contributes no tool and one notice; the remaining
  ///     servers still advertise theirs.</summary>
  [Fact]
  public async Task ServerWhoseListingFails_YieldsNoTools_AndTheTurnProceedsWithTheRest()
  {
    FakeSession broken = new() { ListFails = new InvalidOperationException("transport closed") };
    FakeSession healthy = new() { Tools = [SearchTool()] };

    McpToolSurface surface = await McpToolSurface.DiscoverAsync(
        [new McpServerSession("broken", broken), new McpServerSession("demo", healthy)],
        grants: null, TestContext.Current.CancellationToken).ConfigureAwait(true);

    McpToolFunction advertised = Assert.Single(surface.Tools);
    Assert.Equal("search", advertised.Name);
    Assert.Equal("demo", advertised.ServerName);
    string notice = Assert.Single(surface.Notices);
    Assert.Contains("broken", notice, StringComparison.Ordinal);
    Assert.Contains("transport closed", notice, StringComparison.Ordinal);
  }

  /// <summary>Two servers exposing a tool of the same name: the first configured server wins
  ///     and the collision is reported once.</summary>
  [Fact]
  public async Task TwoServersWithTheSameToolName_FirstWins_AndTheCollisionIsReportedOnce()
  {
    FakeSession first = new() { Tools = [SearchTool()] };
    FakeSession second = new() { Tools = [SearchTool()] };

    McpToolSurface surface = await McpToolSurface.DiscoverAsync(
        [new McpServerSession("first", first), new McpServerSession("second", second)],
        grants: null, TestContext.Current.CancellationToken).ConfigureAwait(true);

    McpToolFunction advertised = Assert.Single(surface.Tools);
    Assert.Equal("first", advertised.ServerName);
    string notice = Assert.Single(surface.Notices);
    Assert.Contains("search", notice, StringComparison.Ordinal);
    Assert.Contains("second", notice, StringComparison.Ordinal);
  }

  /// <summary>The seam hands back the SDK's own tool objects, so a schema is the server's
  ///     declaration rather than a mapping the harness maintains.</summary>
  [Fact]
  public async Task ListClientTools_ReturnsTheSdksOwnToolCarryingTheServersSchema()
  {
    (FullDuplexStream clientStream, FullDuplexStream serverStream) = FullDuplexStream.CreatePair();
    McpServerOptions serverOptions = new()
    {
      ServerInfo = new Implementation { Name = "schema-demo", Version = "1.0.0" },
      Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
      ToolCollection = [],
    };
    serverOptions.ToolCollection.Add(McpServerTool.Create(
        ([Description("The query.")] string query) => "found: " + query,
        new McpServerToolCreateOptions { Name = "search", Description = "Search the corpus." }));
#pragma warning disable CA2000 // The in-memory server and its transport live for the one test that drives them.
    StreamServerTransport serverTransport = new(serverStream, serverStream);
    McpServer server = McpServer.Create(serverTransport, serverOptions);
#pragma warning restore CA2000
    using CancellationTokenSource serverCts = new(TestCeiling.Value);
    Task serverTask = server.RunAsync(serverCts.Token);
    using CancellationTokenSource connectCts = new(TestCeiling.Value);
    McpConnectResult connected = await SdkMcpClientSessionFactory.ConnectOverTransportAsync(
        () => new StreamClientTransport(clientStream, clientStream), connectCts.Token)
        .ConfigureAwait(true);
    McpConnectResult.Success success = Assert.IsType<McpConnectResult.Success>(connected);
    IMcpClientSession session = success.Session;
    try
    {
      using CancellationTokenSource listCts = new(TestCeiling.Value);
      IReadOnlyList<AIFunction> tools = await session.ListClientToolsAsync(listCts.Token)
          .ConfigureAwait(true);

      McpClientTool tool = Assert.IsType<McpClientTool>(Assert.Single(tools));
      Assert.Equal("search", tool.Name);
      Assert.Equal("query", Assert.Single(
          tool.JsonSchema.GetProperty("properties").EnumerateObject()).Name);
    }
    finally
    {
      await session.DisposeAsync().ConfigureAwait(true);
      await serverCts.CancelAsync().ConfigureAwait(true);
      try
      {
        await serverTask.ConfigureAwait(true);
      }
      catch (OperationCanceledException)
      {
        // The server's run ends by cancellation at teardown.
      }
    }
  }

  /// <summary>A session over a scripted server: it records every call and answers from the
  ///     script, and its listing either answers or faults on demand.</summary>
  private sealed class FakeSession : IMcpClientSession
  {
    public List<(string Tool, string Json)> Calls { get; } = [];

    public IReadOnlyList<McpToolInfo> Tools { get; init; } = [];

    public Exception? ListFails { get; init; }

    public string Reply { get; init; } = "ok";

    public bool ReplyIsError { get; init; }

    public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken ct = default) =>
        ListFails is null
            ? Task.FromResult(Tools)
            : Task.FromException<IReadOnlyList<McpToolInfo>>(ListFails);

    public Task<IReadOnlyList<AIFunction>> ListClientToolsAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AIFunction>>([]);

    public Task<McpToolCallResult> CallToolAsync(string tool, string argumentsJson,
        CancellationToken ct = default)
    {
      Calls.Add((tool, argumentsJson));
      return Task.FromResult(new McpToolCallResult(Reply, ReplyIsError));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
  }
}
