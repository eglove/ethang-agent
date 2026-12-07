using System.Net;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.OpenRouter.ACL.Tests;

// The write side of the refusal ledger: a 4xx whose body names the provider that refused is
// recorded against that provider and model, and nothing else is. A 5xx is the router failing, and
// a 4xx with no provider name is the ACCOUNT's own limit - neither is a verdict about an endpoint,
// so neither may drop one.
#pragma warning disable CA2000 // HttpClient owns the handler; provider lifetime bounds it
public class EndpointRefusalRecordingTests
{
  private const string BaseModel = "alpha/model";
  private static readonly Uri BaseUrl = new("https://openrouter.test");
  private static OpenRouterConfiguration Config => new("test-key", BaseUrl);

  /// <summary>A 429 as the wire actually sends it when an endpoint is out of capacity:
  ///     measured live, the body names the provider that refused.</summary>
  private const string ProviderRefusalBody =
      /*lang=json,strict*/
      """{"error":{"message":"Provider returned error","code":429,"metadata":{"provider_name":"Sail Research","provider_error_code":"fleet_capacity_exhausted"}}}""";

  /// <summary>A 429 that is the ACCOUNT's limit, not an endpoint's: no provider is named.
  ///     </summary>
  private const string AccountLimitBody =
      /*lang=json,strict*/
      """{"error":{"message":"Rate limit exceeded: free-models-per-min. ","code":429,"metadata":{"provider_name":null}}}""";

  private static ModelConfig Model =>
      ModelConfig.Create(BaseModel, 64, 0.7f, 4096, variant: ModelVariant.Cheapest).Value!;

  private static ModelRequest Request()
      => new([new Message(Role.User, "hi", DateTimeOffset.UtcNow)]);

  private static async Task<FakeEndpointRefusals> SendAgainstAsync(HttpStatusCode status,
      string body, TimeSpan? retryAfter = null)
  {
    FakeEndpointRefusals store = new();
    FakeHttpMessageHandler handler = new(_ =>
    {
      HttpResponseMessage response = new(status)
      {
        Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
      };
      if (retryAfter is { } hint)
      {
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(hint);
      }

      return Task.FromResult(response);
    });
    HttpClient http = new(handler);
    // A 429 is retried by the transport, and each attempt observes the refusal again - so the
    // store sees one write per attempt. The delay is a no-op so the test spends no clock time.
    OpenRouterModelProvider provider = new(http, Config,
        delay: (_, _) => Task.CompletedTask,
        catalog: new FakeCatalog(), usageQueries: null, refusalStore: store)
    { WorkspaceId = "ws-1" };

    _ = await provider.SendAsync(Model, Request(), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    return store;
  }

  [Fact]
  public async Task A429NamingAProvider_IsRecorded()
  {
    FakeEndpointRefusals store = await SendAgainstAsync(HttpStatusCode.TooManyRequests,
        ProviderRefusalBody).ConfigureAwait(true);

    Assert.NotEmpty(store.Recorded);
    Assert.All(store.Recorded, refusal =>
    {
      Assert.Equal("Sail Research", refusal.ProviderName);
      Assert.Equal(BaseModel, refusal.ModelId);
      Assert.Equal("RateLimited", refusal.Code);
    });
  }

  [Fact]
  public async Task A429WithNoProviderName_IsNotRecorded()
  {
    // The account's own rate limit is not a verdict about an endpoint, and dropping one for it
    // would remove capacity that never refused anything.
    FakeEndpointRefusals store = await SendAgainstAsync(HttpStatusCode.TooManyRequests,
        AccountLimitBody).ConfigureAwait(true);

    Assert.Empty(store.Recorded);
  }

  [Fact]
  public async Task A5xx_IsNotRecorded()
  {
    // A 5xx is the router or the network failing, not the endpoint refusing.
    FakeEndpointRefusals store = await SendAgainstAsync(HttpStatusCode.BadGateway,
        ProviderRefusalBody).ConfigureAwait(true);

    Assert.Empty(store.Recorded);
  }

  [Fact]
  public async Task ARefusalWithoutARetryAfterHint_ExpiresInFiveMinutes()
  {
    FakeEndpointRefusals store = await SendAgainstAsync(HttpStatusCode.TooManyRequests,
        ProviderRefusalBody).ConfigureAwait(true);

    EndpointRefusal refusal = store.Recorded[^1];
    Assert.Equal(TimeSpan.FromMinutes(5), refusal.ExpiresAt - refusal.ObservedAt);
  }

  [Fact]
  public async Task ARefusalHonoursTheProvidersOwnRetryAfterHint()
  {
    FakeEndpointRefusals store = await SendAgainstAsync(HttpStatusCode.TooManyRequests,
        ProviderRefusalBody, retryAfter: TimeSpan.FromSeconds(90)).ConfigureAwait(true);

    EndpointRefusal refusal = store.Recorded[^1];
    Assert.Equal(TimeSpan.FromSeconds(90), refusal.ExpiresAt - refusal.ObservedAt);
  }

  private sealed class FakeEndpointRefusals : IEndpointRefusalStore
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

  private sealed class FakeCatalog : IModelCatalog
  {
    public Task<Result<IReadOnlyList<ModelProviderEntry>>> GetAsync(CancellationToken ct = default)
        => Task.FromResult(Result.Success<IReadOnlyList<ModelProviderEntry>>(
        [
            new(BaseModel, "Provider", 1e-7m, 1e-8m, 2e-7m, 128_000, 8_192,
                SupportsToolUse: true, SupportsVision: false, SupportsTextOutput: true,
                IntelligenceScore: null, CodingScore: null, AgenticScore: null,
                LatencyMs: null, ThroughputTokensPerSec: null, Description: null)
            {
              Variant = new EndpointVariant("a/fp4"),
            },
        ]));

    public Task<RetentionEligibleList?> GetRetentionEligibleAsync(CancellationToken ct = default)
        => Task.FromResult<RetentionEligibleList?>(null);
  }
}
