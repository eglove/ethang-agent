namespace eThangAgent.ModelDomain.Tests;

// A Cheapest order names endpoints the provider should prefer. One that has measurably taken
// longer than a second to start streaming here is left out of that order: the user asked for
// cheap, not cheap-at-any-speed. Unmeasured endpoints stay eligible, and an all-slow list falls
// back to the whole list rather than to no order at all.
public class CheapestLatencyTests
{
  private const string Model = "alpha/model";

  private static ModelProviderEntry Endpoint(string slug, decimal input = 1e-7m)
      => new(Model, "Provider", input, 1e-8m, 2e-7m, 128_000, 8_192,
          SupportsToolUse: true, SupportsVision: false, SupportsTextOutput: true,
          IntelligenceScore: null, CodingScore: null, AgenticScore: null,
          LatencyMs: null, ThroughputTokensPerSec: null, Description: null)
      {
        Variant = new EndpointVariant(slug),
      };

  [Fact]
  public void AnUnmeasuredEndpoint_StaysEligible()
      => Assert.True(CheapestLatency.IsResponsive(null));

  [Theory]
  [InlineData(0d)]
  [InlineData(1d)]
  [InlineData(999d)]
  [InlineData(1000d)]
  public void AnEndpointAtOrBelowTheCeiling_IsResponsive(double medianFirstTokenMs)
      => Assert.True(CheapestLatency.IsResponsive(medianFirstTokenMs));

  [Fact]
  public void AnEndpointAboveTheCeiling_IsNotResponsive()
      => Assert.False(CheapestLatency.IsResponsive(1001d));

  [Fact]
  public void ANegativeMeasurement_IsUnmeasured_NotSlow()
      => Assert.True(CheapestLatency.IsResponsive(-5d));

  [Fact]
  public void TheCeiling_IsOneSecond()
      => Assert.Equal(TimeSpan.FromSeconds(1), CheapestLatency.FirstTokenCeiling);

  [Fact]
  public void ASlowEndpoint_IsLeftOut_AndTheRestKeepTheirOrder()
  {
    ModelProviderEntry fast = Endpoint("a/fp4");
    ModelProviderEntry slow = Endpoint("b/fp8");
    ModelProviderEntry unmeasured = Endpoint("c/fp16");

    IReadOnlyList<ModelProviderEntry> responsive = CheapestLatency.Responsive(
        [fast, slow, unmeasured],
        entry => entry.Variant.Slug == "b/fp8" ? 4_000d : null);

    Assert.Equal(["a/fp4", "c/fp16"], responsive.Select(e => e.Variant.Slug));
  }

  [Fact]
  public void AnAllSlowList_FallsBackToTheWholeList_SoTheVariantStillSendsAnOrder()
  {
    ModelProviderEntry first = Endpoint("a/fp4");
    ModelProviderEntry second = Endpoint("b/fp8");

    IReadOnlyList<ModelProviderEntry> responsive = CheapestLatency.Responsive(
        [first, second], _ => 9_000d);

    Assert.Equal(["a/fp4", "b/fp8"], responsive.Select(e => e.Variant.Slug));
  }

  [Fact]
  public void AnEmptyList_IsReturnedEmpty()
      => Assert.Empty(CheapestLatency.Responsive([], _ => 9_000d));

  [Fact]
  public void ANullList_IsRefused()
      => Assert.Throws<ArgumentNullException>(() => CheapestLatency.Responsive(null!, _ => null));

  [Fact]
  public void ANullMeasurementSource_IsRefused()
      => Assert.Throws<ArgumentNullException>(() => CheapestLatency.Responsive([], null!));
}
