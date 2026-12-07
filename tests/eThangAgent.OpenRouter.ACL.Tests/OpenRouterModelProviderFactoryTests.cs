using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

#pragma warning disable CA2000 // HttpClient owns the handler; provider lifetime bounds it
namespace eThangAgent.OpenRouter.ACL.Tests;

public class OpenRouterModelProviderFactoryTests
{
  private static readonly Uri BaseUrl = new("https://openrouter.test");

  [Fact]
  public async Task Create_PerSpawnModel_ReachesWireWithBaseCredentials()
  {
    HttpRequestMessage? captured = null;
    string? body = null;
    FakeHttpMessageHandler handler = new(async req =>
    {
      captured = req;
      Assert.NotNull(req.Content);
      body = await req.Content.ReadAsStringAsync().ConfigureAwait(false);
      return Wire.Ok();
    });
    using HttpClient http = new(handler);
    OpenRouterModelProviderFactory factory = new(
        new OpenRouterConfiguration("test-key", BaseUrl), http);
    IModelProvider provider = factory.Create(ModelConfig.Create("mock/sub-model", 128, 0.7f, 4096).Value!);

    Result<ModelResponse> result = await provider.SendAsync(
        ModelConfig.Create("mock/sub-model", 128, 0.7f, 4096).Value!,
        new ModelRequest([new Message(Role.User, "hi", DateTimeOffset.UtcNow)]), TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.Contains("\"model\":\"mock/sub-model\"", body, StringComparison.Ordinal);
    Assert.Equal("Bearer test-key", captured!.Headers.Authorization!.ToString());
  }

  [Fact]
  public async Task Create_CacheFloor_UsesCatalogForChildProvider()
  {
    string? body = null;
    FakeHttpMessageHandler handler = new(async request =>
    {
      Assert.NotNull(request.Content);
      body = await request.Content.ReadAsStringAsync().ConfigureAwait(false);
      return Wire.Ok();
    });
    using HttpClient http = new(handler);
    ModelProviderEntry endpoint = new("mock/sub-model", "Provider", 0.1m, 0.01m, 0.2m,
        128_000, 8192, true, false, true, null, null, null, null, null, null)
    { Variant = new EndpointVariant("provider/flex") };
    OpenRouterModelProviderFactory factory = new(new OpenRouterConfiguration("test-key", BaseUrl),
        http, new Catalog([endpoint]));
    ModelConfig config = ModelConfig.Create("mock/sub-model", 128, 0.7f, 4096,
        variant: ModelVariant.CacheFloor).Value!;

    Result<ModelResponse> result = await factory.Create(config).SendAsync(config,
        new ModelRequest([new Message(Role.User, "hi", DateTimeOffset.UtcNow)]),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(body!);
    Assert.Equal("provider/flex", doc.RootElement.GetProperty("provider")
        .GetProperty("order")[0].GetString());
  }

  /// <summary>A provider the factory built carries the workspace it was built for: the
  ///     refusal ledger and the Cheapest order are both scoped by it, so a provider that
  ///     arrives without one can neither record a refusal nor drop a refused endpoint.
  ///     </summary>
  [Fact]
  public void Create_CarriesTheWorkspaceIdOntoTheProvider()
  {
    using HttpClient http = new();
    OpenRouterModelProviderFactory factory = new(new OpenRouterConfiguration("k", BaseUrl), http,
        workspaceId: "ws-1");

    OpenRouterModelProvider provider = Assert.IsType<OpenRouterModelProvider>(
        factory.Create(ModelConfig.Create("mock/sub-model", 128, 0.7f, 4096).Value!));

    Assert.Equal("ws-1", provider.WorkspaceId);
  }

  /// <summary>A 429 naming the provider that refused, sent through a FACTORY-BUILT provider,
  ///     reaches the refusal ledger. This is the end-to-end shape the live app runs, and the
  ///     one that was silently inert: the provider was built without a workspace, so the
  ///     write was skipped and the Cheapest order never learned anything.
  ///     </summary>
  [Fact]
  public async Task Create_A429ThroughTheFactory_ReachesTheRefusalLedger()
  {
    const string refusalBody =
        /*lang=json,strict*/
        """
        {"error":{"message":"Provider returned error","code":429,"metadata":{"provider_name":"Sail Research"}}}
        """;
    FakeHttpMessageHandler handler = new(_ => Task.FromResult(new HttpResponseMessage(
        System.Net.HttpStatusCode.TooManyRequests)
    {
      Content = new StringContent(refusalBody, System.Text.Encoding.UTF8, "application/json"),
    }));
    using HttpClient http = new(handler);
    RecordingRefusals store = new();
    OpenRouterModelProviderFactory factory = new(new OpenRouterConfiguration("k", BaseUrl), http,
        refusalStore: store, workspaceId: "ws-1");
    ModelConfig config = ModelConfig.Create("mock/sub-model", 128, 0.7f, 4096,
        variant: ModelVariant.Cheapest).Value!;

    _ = await factory.Create(config).SendAsync(config,
        new ModelRequest([new Message(Role.User, "hi", DateTimeOffset.UtcNow)]),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Contains(store.Recorded, refusal => refusal.ProviderName == "Sail Research");
  }

  private sealed class RecordingRefusals : IEndpointRefusalStore
  {
    public List<EndpointRefusal> Recorded { get; } = [];

    public Task<Result<bool>> RecordAsync(string workspaceId, EndpointRefusal refusal,
        CancellationToken ct = default)
    {
      Recorded.Add(refusal);
      return Task.FromResult(Result.Success(true));
    }

    public Task<Result<EndpointRefusals>> ReadAsync(string workspaceId, DateTimeOffset now,
        CancellationToken ct = default)
        => Task.FromResult(Result.Success(EndpointRefusals.None));
  }

  private sealed class Catalog(IReadOnlyList<ModelProviderEntry> entries) : IModelCatalog
  {
    public Task<Result<IReadOnlyList<ModelProviderEntry>>> GetAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success(entries));
  }

  [Fact]
  public void Create_NullConfig_Throws()
  {
    using HttpClient http = new();
    OpenRouterModelProviderFactory factory = new(
        new OpenRouterConfiguration("k", BaseUrl), http);

    _ = Assert.Throws<ArgumentNullException>(() => factory.Create(null!));
  }
}
