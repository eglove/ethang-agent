using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
namespace eThangAgent.OpenRouter.ACL.Tests;

// The Cheapest variant on the wire: provider.order carrying the model's priced endpoints ordered
// by total cost per input token at the workspace's measured usage shape, with fallbacks allowed so
// an unavailable endpoint cannot fail the turn. Every other variant sends its own order or none.
#pragma warning disable CA2000 // HttpClient owns the handler; provider lifetime bounds it
public class CheapestWireTests
{
  private const string BaseModel = "alpha/model";
  private static readonly Uri BaseUrl = new("https://openrouter.test");
  private static OpenRouterConfiguration Config => new("test-key", BaseUrl);

  /// <summary>The workspace median shape the ledger reports: 90.13% cache hits, 0.007284 output
  ///     tokens per input token.</summary>
  private static readonly CostShape WorkspaceShape = new(0.9013m, 0.007284m);

  private static ModelProviderEntry Endpoint(string? slug, decimal? input, decimal? cacheRead, decimal? output)
      => Endpoint(slug, "Provider", input, cacheRead, output);

  private static ModelProviderEntry Endpoint(string? slug, string provider, decimal? input,
      decimal? cacheRead, decimal? output)
      => new(BaseModel, provider, input, cacheRead, output, 128_000, 8_192,
          SupportsToolUse: true, SupportsVision: false, SupportsTextOutput: true,
          IntelligenceScore: null, CodingScore: null, AgenticScore: null,
          LatencyMs: null, ThroughputTokensPerSec: null, Description: null)
      {
        Variant = slug is null ? EndpointVariant.Unspecified : new EndpointVariant(slug),
      };

  /// <summary>The two priced endpoints of the brief's first example: a/fp4 is cheaper at every
  ///     rate, so it leads at any shape.</summary>
  private static ModelProviderEntry[] TwoPricedEndpoints()
      =>
      [
          Endpoint("a/fp4", 1e-7m, 1e-8m, 2e-7m),
          Endpoint("b/fp8", 2e-7m, 3e-8m, 4e-7m),
      ];

  [Fact]
  public async Task Body_Cheapest_SendsTheOrderCheapestTotalCostFirst()
  {
    string body = await CaptureBodyAsync(ModelVariant.Cheapest, TwoPricedEndpoints(),
        new FakeUsageQueries(WorkspaceShape)).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    JsonElement provider = doc.RootElement.GetProperty("provider");
    Assert.Equal(["a/fp4", "b/fp8"],
        provider.GetProperty("order").EnumerateArray().Select(e => e.GetString()));
    Assert.True(provider.GetProperty("allow_fallbacks").GetBoolean());
    Assert.False(provider.TryGetProperty("only", out _));
  }

  [Fact]
  public async Task Body_Cheapest_LeavesTheModelIdBare_BecauseTheProviderDocumentsNoSuffix()
  {
    string body = await CaptureBodyAsync(ModelVariant.Cheapest, TwoPricedEndpoints(),
        new FakeUsageQueries(WorkspaceShape)).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.Equal(BaseModel, doc.RootElement.GetProperty("model").GetString());
  }

  [Fact]
  public async Task Body_Cheapest_OrdersByTotalCost_NotByCacheReadPriceAlone()
  {
    // The two orders disagree here: b/fp16 advertises the cheaper cache READ, but its input price
    // is ten times a/fp4's, so total cost puts a/fp4 first. This is the whole reason the variant
    // exists, and it is what tells a Cheapest request apart from a Cache Floor one.
    ModelProviderEntry[] rows =
    [
        Endpoint("a/fp4", 1e-8m, 5e-8m, 1e-7m),
        Endpoint("b/fp16", 1e-6m, 1e-8m, 1e-7m),
    ];

    string cheapest = await CaptureBodyAsync(ModelVariant.Cheapest, rows,
        new FakeUsageQueries(WorkspaceShape)).ConfigureAwait(true);
    string cacheFloor = await CaptureBodyAsync(ModelVariant.CacheFloor, rows,
        new FakeUsageQueries(WorkspaceShape)).ConfigureAwait(true);

    using JsonDocument cheapestDoc = JsonDocument.Parse(cheapest);
    Assert.Equal(["a/fp4", "b/fp16"], cheapestDoc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));

    using JsonDocument floorDoc = JsonDocument.Parse(cacheFloor);
    Assert.Equal(["b/fp16", "a/fp4"], floorDoc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Fact]
  public async Task Body_Cheapest_LeavesOutAnEndpointWhoseProviderRefused()
  {
    // The order is a preference, so leaving a refused provider out of it puts the next best
    // endpoint first - measured live, an endpoint omitted from order is not chosen while the
    // named ones are healthy.
    ModelProviderEntry[] rows =
    [
        Endpoint("sail-research/fp4", "Sail Research", 1e-7m, 1e-8m, 2e-7m),
        Endpoint("parasail/fp4", "Parasail", 2e-7m, 3e-8m, 4e-7m),
    ];
    FakeEndpointRefusals refusals = new(
        new EndpointRefusal(BaseModel, "Sail Research", "RateLimited",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5)));

    string body = await CaptureBodyAsync(ModelVariant.Cheapest, rows,
        new FakeUsageQueries(WorkspaceShape), refusals: refusals).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.Equal(["parasail/fp4"], doc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Fact]
  public async Task Body_Cheapest_LeavesOutAnEndpointTheCatalogPublishesAsServingNothing()
  {
    // MEASURED LIVE 2026-12-07 on deepseek/deepseek-v4.1-flash-1017: the two Sail Research
    // endpoints published 0% uptime AND were the two cheapest, so a price-only order named them
    // first on every request. A request whose order led with them answered 200 in 19.5s; the same
    // order with them removed answered in 0.4s. The turn succeeds, so no 4xx ever reaches the
    // refusal ledger - the published uptime is the only evidence the harness can act on.
    ModelProviderEntry[] rows =
    [
        WithUptime(Endpoint("sail-research/fp4/us", "Sail Research", 2e-8m, 1e-9m, 2e-7m), 0d, 0d, 0d),
        WithUptime(Endpoint("sail-research/fp4", "Sail Research", 2e-8m, 1e-9m, 2e-7m), null, null, 0d),
        WithUptime(Endpoint("tenstorrent/fp8", "Tenstorrent", 5.1e-8m, 2.1e-9m, 2.5e-7m), 100d, 100d, 99.6d),
    ];

    string body = await CaptureBodyAsync(ModelVariant.Cheapest, rows,
        new FakeUsageQueries(WorkspaceShape)).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.Equal(["tenstorrent/fp8"], doc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Fact]
  public async Task Body_Cheapest_NamesEveryEndpointWhenTheCatalogPublishesAllOfThemAsDown()
  {
    // A routing preference must never fail a turn: with nothing healthy left the order is the whole
    // list and the provider's own routing decides, exactly as the all-refused case does.
    ModelProviderEntry[] rows =
    [
        WithUptime(Endpoint("a/fp4", 1e-7m, 1e-8m, 2e-7m), 0d, 0d, 0d),
        WithUptime(Endpoint("b/fp8", 2e-7m, 3e-8m, 4e-7m), 0d, 0d, 0d),
    ];

    string body = await CaptureBodyAsync(ModelVariant.Cheapest, rows,
        new FakeUsageQueries(WorkspaceShape)).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.Equal(["a/fp4", "b/fp8"], doc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  /// <summary>The same endpoint carrying the uptime the catalog published for it.</summary>
  private static ModelProviderEntry WithUptime(ModelProviderEntry entry, double? uptime5m,
      double? uptime30m, double? uptime1d)
      => entry with { UptimeLast5m = uptime5m, UptimeLast30m = uptime30m, UptimeLast1d = uptime1d };

  /// <summary>A refusal learned AFTER the order was cached still takes effect on the next
  ///     request. The order's expensive half - the catalog read and the workspace shape - is
  ///     cached per conversation, but the refusals are not: they are the one input that changes
  ///     while a conversation is open, and caching them left a refused endpoint named first for
  ///     the rest of the session.
  ///     </summary>
  [Fact]
  public async Task Body_Cheapest_ReflectsARefusalLearnedAfterTheOrderWasCached()
  {
    ModelProviderEntry[] rows =
    [
        Endpoint("sail-research/fp4", "Sail Research", 1e-7m, 1e-8m, 2e-7m),
        Endpoint("parasail/fp4", "Parasail", 2e-7m, 3e-8m, 4e-7m),
    ];
    MutableRefusals refusals = new();
    List<string> bodies = [];
    FakeHttpMessageHandler handler = new(async req =>
    {
      Assert.NotNull(req.Content);
      bodies.Add(await req.Content.ReadAsStringAsync().ConfigureAwait(false));
      return Wire.Ok();
    });
    using HttpClient http = new(handler);
    OpenRouterModelProvider provider = new(http, Config, catalog: new FakeCatalog(rows),
        usageQueries: new FakeUsageQueries(WorkspaceShape), refusalStore: refusals)
    { WorkspaceId = "ws-1" };
    ModelConfig config = Model(ModelVariant.Cheapest);

    _ = await provider.SendAsync(config, Request(), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    refusals.Add(new EndpointRefusal(BaseModel, "Sail Research", "RateLimited",
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5)));
    _ = await provider.SendAsync(config, Request(), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    using JsonDocument first = JsonDocument.Parse(bodies[0]);
    Assert.Equal(["sail-research/fp4", "parasail/fp4"], first.RootElement
        .GetProperty("provider").GetProperty("order").EnumerateArray().Select(e => e.GetString()));
    using JsonDocument second = JsonDocument.Parse(bodies[1]);
    Assert.Equal(["parasail/fp4"], second.RootElement
        .GetProperty("provider").GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  /// <summary>A refusal ledger a test can add to between calls, so a refusal learned mid-
  ///     conversation is observable rather than assumed.</summary>
  private sealed class MutableRefusals : IEndpointRefusalStore
  {
    private readonly List<EndpointRefusal> _refusals = [];

    public void Add(EndpointRefusal refusal) => _refusals.Add(refusal);

    public Task<Result<bool>> RecordAsync(string workspaceId, EndpointRefusal refusal,
        CancellationToken ct = default)
    {
      _refusals.Add(refusal);
      return Task.FromResult(Result.Success(true));
    }

    public Task<Result<EndpointRefusals>> ReadAsync(string workspaceId, DateTimeOffset now,
        CancellationToken ct = default)
        => Task.FromResult(Result.Success(new EndpointRefusals([.. _refusals])));
  }

  [Fact]
  public async Task Body_Cheapest_KeepsAnEndpointNobodyRefused()
  {
    ModelProviderEntry[] rows =
    [
        Endpoint("sail-research/fp4", "Sail Research", 1e-7m, 1e-8m, 2e-7m),
        Endpoint("parasail/fp4", "Parasail", 2e-7m, 3e-8m, 4e-7m),
    ];

    string body = await CaptureBodyAsync(ModelVariant.Cheapest, rows,
        new FakeUsageQueries(WorkspaceShape), refusals: FakeEndpointRefusals.None)
        .ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.Equal(["sail-research/fp4", "parasail/fp4"], doc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Fact]
  public async Task Body_Cheapest_WithNoEndpointSlug_SendsNoProviderObject()
  {
    // An order names endpoints. A catalog that tags none cannot name one, so the variant degrades
    // to the provider's own routing rather than sending an instruction that names nothing.
    string body = await CaptureBodyAsync(ModelVariant.Cheapest,
        [Endpoint(null, 1e-7m, 1e-8m, 2e-7m)], new FakeUsageQueries(WorkspaceShape))
        .ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.False(doc.RootElement.TryGetProperty("provider", out _));
  }

  [Fact]
  public async Task Body_Cheapest_OmitsARowWhoseInputPriceIsUnknown()
  {
    // Unknown is never cheapest: a row with no advertised input price cannot be priced, so it is
    // not named in an order that claims to rank endpoints by cost.
    ModelProviderEntry[] rows =
    [
        Endpoint("a/fp4", 1e-7m, 1e-8m, 2e-7m),
        Endpoint("c/fp16", null, 1e-9m, 2e-7m),
    ];

    string body = await CaptureBodyAsync(ModelVariant.Cheapest, rows,
        new FakeUsageQueries(WorkspaceShape)).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.Equal(["a/fp4"], doc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Fact]
  public async Task Body_Cheapest_WithNoPricedEndpoint_SendsNoProviderObject()
  {
    string body = await CaptureBodyAsync(ModelVariant.Cheapest,
        [Endpoint("c/fp16", null, 1e-9m, 2e-7m)], new FakeUsageQueries(WorkspaceShape))
        .ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.False(doc.RootElement.TryGetProperty("provider", out _));
  }

  [Fact]
  public async Task Body_Cheapest_WhenTheCatalogReadFails_StillSendsAValidRequest()
  {
    // A routing preference must never make a model unservable: a catalog that cannot be read
    // leaves the request intact and the provider's own routing in charge.
    string? captured = null;
    FakeHttpMessageHandler handler = new(async req =>
    {
      captured = await req.Content!.ReadAsStringAsync().ConfigureAwait(false);
      return Wire.Ok();
    });
    using HttpClient http = new(handler);
    OpenRouterModelProvider provider = new(http, Config, catalog: new FailingCatalog(),
        usageQueries: new FakeUsageQueries(WorkspaceShape))
    { WorkspaceId = "ws-1" };

    Result<ModelResponse> result = await provider.SendAsync(Model(ModelVariant.Cheapest), Request(),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    using JsonDocument doc = JsonDocument.Parse(captured!);
    Assert.Equal(BaseModel, doc.RootElement.GetProperty("model").GetString());
    Assert.False(doc.RootElement.TryGetProperty("provider", out _));
  }

  [Fact]
  public async Task Body_Cheapest_WithAnUnwiredUsageQuery_StillSendsAnOrderAtTheDefaultShape()
  {
    // The catalog alone is enough to price the endpoints, so an unwired ledger resolves the
    // documented default rung and the order is still sent.
    string body = await CaptureBodyAsync(ModelVariant.Cheapest, TwoPricedEndpoints(),
        usage: null).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.Equal(["a/fp4", "b/fp8"], doc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Fact]
  public async Task Body_Cheapest_WithAFailingUsageQuery_StillSendsTheOrderFromTheDefaultShape()
  {
    string body = await CaptureBodyAsync(ModelVariant.Cheapest, TwoPricedEndpoints(),
        new FakeUsageQueries(WorkspaceShape) { FailAll = true }).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.True(doc.RootElement.GetProperty("provider").TryGetProperty("order", out _));
  }

  [Fact]
  public async Task Body_Cheapest_WithAnEnforcedTier_CarriesBothTheOrderAndTheOnlyList()
  {
    // The two keys coexist: only narrows the pool to what the tier admits, order prefers within
    // it. Neither overwrites the other.
    string body = await CaptureBodyAsync(ModelVariant.Cheapest, TwoPricedEndpoints(),
        new FakeUsageQueries(WorkspaceShape), retention: RetentionPolicy.ZeroDataRetention,
        eligible: ["a/fp4", "b/fp8"]).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    JsonElement provider = doc.RootElement.GetProperty("provider");
    Assert.True(provider.GetProperty("zdr").GetBoolean());
    Assert.Equal(["a/fp4", "b/fp8"],
        provider.GetProperty("only").EnumerateArray().Select(e => e.GetString()));
    Assert.Equal(["a/fp4", "b/fp8"],
        provider.GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Theory]
  [InlineData(ModelVariant.Standard)]
  [InlineData(ModelVariant.Nitro)]
  [InlineData(ModelVariant.Floor)]
  public async Task Body_EveryVariantWithoutAnOrder_SendsNoProviderObject(ModelVariant variant)
  {
    string body = await CaptureBodyAsync(variant, TwoPricedEndpoints(),
        new FakeUsageQueries(WorkspaceShape)).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.False(doc.RootElement.TryGetProperty("provider", out _));
  }

  [Fact]
  public async Task Body_Cheapest_OrdersFromTheModelRung_WhenTheLedgerMeasuredThisModel()
  {
    // The endpoint rung cannot answer for a model-level variant, so the model rung carries it -
    // and it outranks the workspace median. These two endpoints swap places between the two
    // shapes, so the order on the wire states which rung actually answered.
    ModelProviderEntry[] rows =
    [
        Endpoint("a/fp4", 1e-7m, 1e-9m, 1e-7m),
        Endpoint("b/fp8", 2e-8m, 2e-8m, 1e-7m),
    ];

    // 2,000,000 input tokens with nothing cached: a genuine 0% hit rate, which is evidence.
    ProviderPerformance measured = new(BaseModel, "Provider", null, null, null, null, 0, 0, 0, 0, 40,
        2_000_000, 0)
    {
      OutputTokens = 14_568,
    };
    ProviderPerformanceReport report = new(UsageScope.Workspace, 0m, 2_000_000, 0, 40, 0, [measured]);

    string body = await CaptureBodyAsync(ModelVariant.Cheapest, rows,
        new FakeUsageQueries(WorkspaceShape) { Report = report }).ConfigureAwait(true);

    using JsonDocument doc = JsonDocument.Parse(body);
    Assert.Equal(["b/fp8", "a/fp4"], doc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Fact]
  public async Task Body_Cheapest_ResolvesTheShapeOncePerModelAndWorkspace()
  {
    // The workspace shape is an aggregate over the whole ledger, so a per-turn query would be
    // paid on every request of a conversation. Two consecutive turns reuse one resolution.
    FakeUsageQueries usage = new(WorkspaceShape);
    string? captured = null;
    FakeHttpMessageHandler handler = new(async req =>
    {
      captured = await req.Content!.ReadAsStringAsync().ConfigureAwait(false);
      return Wire.Ok();
    });
    using HttpClient http = new(handler);
    OpenRouterModelProvider provider = new(http, Config,
        catalog: new FakeCatalog(TwoPricedEndpoints()), usageQueries: usage)
    { WorkspaceId = "ws-1" };

    _ = await provider.SendAsync(Model(ModelVariant.Cheapest), Request(),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    _ = await provider.SendAsync(Model(ModelVariant.Cheapest), Request(),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal(1, usage.WorkspaceShapeCalls);
    Assert.Equal(1, usage.PerformanceCalls);
    using JsonDocument doc = JsonDocument.Parse(captured!);
    Assert.Equal(["a/fp4", "b/fp8"], doc.RootElement.GetProperty("provider")
        .GetProperty("order").EnumerateArray().Select(e => e.GetString()));
  }

  [Fact]
  public async Task Body_Cheapest_ResolvesAfreshForADifferentModel()
  {
    FakeUsageQueries usage = new(WorkspaceShape);
    FakeHttpMessageHandler handler = new(_ => Task.FromResult(Wire.Ok()));
    using HttpClient http = new(handler);
    OpenRouterModelProvider provider = new(http, Config,
        catalog: new FakeCatalog(TwoPricedEndpoints()), usageQueries: usage)
    { WorkspaceId = "ws-1" };

    _ = await provider.SendAsync(Model(ModelVariant.Cheapest), Request(),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    _ = await provider.SendAsync(Model(ModelVariant.Cheapest, "beta/other"), Request(),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.Equal(2, usage.PerformanceCalls);
  }

  private static ModelConfig Model(ModelVariant variant, string modelId = BaseModel)
      => ModelConfig.Create(modelId, 64, 0.7f, 4096, variant: variant,
          retention: RetentionPolicy.RetentionAndTraining).Value!;

  private static ModelRequest Request()
      => new([new Message(Role.User, "hi", DateTimeOffset.UtcNow)]);

  private static async Task<string> CaptureBodyAsync(ModelVariant variant,
      IReadOnlyList<ModelProviderEntry> endpoints, FakeUsageQueries? usage,
      RetentionPolicy retention = RetentionPolicy.RetentionAndTraining,
      IReadOnlyList<string>? eligible = null,
      IEndpointRefusalStore? refusals = null)
  {
    string? captured = null;
    FakeHttpMessageHandler handler = new(async req =>
    {
      Assert.NotNull(req.Content);
      captured = await req.Content.ReadAsStringAsync().ConfigureAwait(false);
      return Wire.Ok();
    });
    using HttpClient http = new(handler);
    OpenRouterModelProvider provider = new(http, Config,
        catalog: new FakeCatalog(endpoints, eligible), usageQueries: usage,
        refusalStore: refusals)
    { WorkspaceId = "ws-1" };

    ModelConfig config = ModelConfig.Create(BaseModel, 64, 0.7f, 4096, variant: variant,
        retention: retention).Value!;
    _ = await provider.SendAsync(config, Request(), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    return captured!;
  }

  private sealed class FakeCatalog(IReadOnlyList<ModelProviderEntry> entries,
      IReadOnlyList<string>? eligible = null) : IModelCatalog
  {
    public Task<Result<IReadOnlyList<ModelProviderEntry>>> GetAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success(entries));

    public Task<RetentionEligibleList?> GetRetentionEligibleAsync(CancellationToken ct = default)
        => Task.FromResult(eligible is null
            ? null
            : RetentionEligibleList.Of(eligible.Select(slug =>
                new RetentionEligibleEndpoint(BaseModel, "Provider", slug, false))));
  }

  private sealed class FailingCatalog : IModelCatalog
  {
    public Task<Result<IReadOnlyList<ModelProviderEntry>>> GetAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Failure<IReadOnlyList<ModelProviderEntry>>(
            new DomainError("CatalogUnavailable", "the catalog could not be read.")));
  }

  /// <summary>The refusal ledger as the provider sees it: a fixed set of refusals, and a record
  ///     of what the provider wrote so the write side is observable rather than assumed.</summary>
  private sealed class FakeEndpointRefusals(params EndpointRefusal[] refusals) : IEndpointRefusalStore
  {
    public static FakeEndpointRefusals None { get; } = new();

    public List<EndpointRefusal> Recorded { get; } = [];

    public Task<Result<bool>> RecordAsync(string workspaceId, EndpointRefusal refusal,
        CancellationToken ct = default)
    {
      Recorded.Add(refusal);
      return Task.FromResult(Result.Success(true));
    }

    public Task<Result<EndpointRefusals>> ReadAsync(string workspaceId, DateTimeOffset now,
        CancellationToken ct = default)
      => Task.FromResult(Result.Success(new EndpointRefusals(refusals)));
  }

  /// <summary>The usage ledger as the provider sees it, counting the reads so the caching
  ///     behaviour is observable rather than asserted.</summary>
  private sealed class FakeUsageQueries(CostShape? workspaceShape) : IUsageQueries
  {
    public bool FailAll { get; init; }

    /// <summary>The report the performance query answers with, or null for an empty one.</summary>
    public ProviderPerformanceReport? Report { get; init; }

    public int WorkspaceShapeCalls { get; private set; }

    public int PerformanceCalls { get; private set; }

    public Task<Result<UsageSummary>> SessionSummaryAsync(string sessionId, CancellationToken ct = default)
        => Task.FromResult(Result.Success(UsageSummary.Empty));

    public Task<Result<ProviderPerformanceReport>> ProviderPerformanceAsync(
        ProviderPerformanceRequest request, CancellationToken ct = default)
    {
      PerformanceCalls++;
      return Task.FromResult(FailAll
          ? Result.Failure<ProviderPerformanceReport>(new DomainError("QueryFailed", "unreadable."))
          : Result.Success(Report ?? ProviderPerformanceReport.Empty(UsageScope.Workspace)));
    }

    public Task<Result<CostShape?>> WorkspaceShapeAsync(CancellationToken ct = default)
    {
      WorkspaceShapeCalls++;
      return Task.FromResult(FailAll
          ? Result.Failure<CostShape?>(new DomainError("QueryFailed", "unreadable."))
          : Result.Success(workspaceShape));
    }
  }
}
#pragma warning restore CA2000
