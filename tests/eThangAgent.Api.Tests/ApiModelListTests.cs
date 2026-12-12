using eThangAgent.ModelDomain;

namespace eThangAgent.Api.Tests;

/// <summary>The model-list projection: the provider's catalog is per endpoint, and a client
///     choosing a model must get one row per model id rather than the same id repeated.
///     <para>PURE: no server, no network. The projection is the contract this file pins.</para>
///     </summary>
public class ApiModelListTests
{
  [Fact]
  public void DescribeModels_CollapsesOneModelToTheWidestEndpoint()
  {
    IReadOnlyList<ModelResponse> models = ApiEndpoints.DescribeModels(
    [
        Entry("model-a", contextLength: 8_000, promptPrice: 0.5m),
        Entry("model-a", contextLength: 200_000, promptPrice: 2m),
    ]);

    ModelResponse model = models.Single();
    Assert.Equal("model-a", model.Id);
    Assert.Equal(200_000, model.ContextLength);
    Assert.Equal(2, model.Endpoints);
  }

  [Fact]
  public void DescribeModels_ExcludesModelsThatProduceNoText()
  {
    IReadOnlyList<ModelResponse> models = ApiEndpoints.DescribeModels(
    [
        Entry("chat-model", supportsText: true),
        Entry("music-model", supportsText: false),
    ]);

    Assert.Equal("chat-model", models.Single().Id);
  }

  [Fact]
  public void DescribeModels_OrdersById()
  {
    IReadOnlyList<ModelResponse> models = ApiEndpoints.DescribeModels(
    [
        Entry("zeta"),
        Entry("alpha"),
    ]);

    Assert.Equal(["alpha", "zeta"], models.Select(model => model.Id));
  }

  [Fact]
  public void DescribeModels_ReportsNoPriceAsNullRatherThanFree()
  {
    IReadOnlyList<ModelResponse> models = ApiEndpoints.DescribeModels(
        [Entry("unpriced", promptPrice: null)]);

    Assert.Null(models.Single().PromptPricePerToken);
  }

  private static ModelProviderEntry Entry(string modelId, int contextLength = 4_096,
      decimal? promptPrice = 1m, bool supportsText = true)
      => new(
          ModelId: modelId,
          ProviderName: "endpoint",
          PromptPricePerToken: promptPrice,
          PromptCacheReadPricePerToken: null,
          CompletionPricePerToken: 2m,
          ContextLength: contextLength,
          MaxCompletionTokens: 1_024,
          SupportsToolUse: true,
          SupportsVision: false,
          SupportsTextOutput: supportsText,
          IntelligenceScore: null,
          CodingScore: null,
          AgenticScore: null,
          LatencyMs: null,
          ThroughputTokensPerSec: null,
          Description: "a model");
}
