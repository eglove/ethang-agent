namespace eThangAgent.ModelDomain.Tests;

// The published-health rule: an endpoint the catalog reports as serving no traffic is dropped from
// the order an order-building surface names, because a price-only order would otherwise put it
// first on every request and pay its retry cost before falling back.
public class EndpointHealthTests
{
  private static ModelProviderEntry Endpoint(string slug, double? uptime5m, double? uptime30m,
      double? uptime1d, decimal input = 1e-8m)
      => new("test/model", "Provider", input, 1e-9m, 1e-7m, 128_000, 8_192,
          SupportsToolUse: true, SupportsVision: false, SupportsTextOutput: true,
          IntelligenceScore: null, CodingScore: null, AgenticScore: null,
          LatencyMs: null, ThroughputTokensPerSec: null, Description: null,
          UptimeLast30m: uptime30m, UptimeLast5m: uptime5m, UptimeLast1d: uptime1d)
      {
        Variant = new EndpointVariant(slug),
      };

  [Fact]
  public void Reachable_DropsTheEndpointThatServesNoTraffic()
  {
    // The live shape of deepseek/deepseek-v4.1-flash-1017 on 2026-12-07: two Sail Research
    // endpoints at 0% uptime and the cheapest prices, one healthy endpoint dearer than both.
    ModelProviderEntry sailUs = Endpoint("sail-research/fp4/us", 0d, 0d, 0d, 2e-8m);
    ModelProviderEntry sail = Endpoint("sail-research/fp4", null, null, 0d, 2e-8m);
    ModelProviderEntry healthy = Endpoint("tenstorrent/fp8", 100d, 100d, 99.6d, 5.1e-8m);

    IReadOnlyList<ModelProviderEntry> reachable =
        EndpointHealth.Of([sailUs, sail, healthy]).Reachable([sailUs, sail, healthy]);

    Assert.Equal(["tenstorrent/fp8"], reachable.Select(entry => entry.Variant.Slug));
  }

  [Fact]
  public void Of_ReportsTheEndpointsItDrops()
  {
    ModelProviderEntry down = Endpoint("sail-research/fp4/us", 0d, 0d, 0d);
    ModelProviderEntry up = Endpoint("wafer/us", 100d, 100d, 100d);

    EndpointHealth health = EndpointHealth.Of([down, up]);

    Assert.Equal(["sail-research/fp4/us"], health.Down([down, up]).Select(entry => entry.Variant.Slug));
  }

  [Fact]
  public void Of_JudgesTheMostRecentWindowSoARecoveryIsNotAnOutage()
  {
    // A five-minute figure outranks the thirty-minute one: an endpoint that served nothing over
    // the half hour and is serving now has recovered, and dropping it would discard live capacity.
    ModelProviderEntry recovered = Endpoint("wafer/us", 100d, 0d, 0d);

    EndpointHealth health = EndpointHealth.Of([recovered]);

    Assert.Empty(health.Down([recovered]));
  }

  [Fact]
  public void Of_JudgesAnOlderWindowWhenNoNewerOneWasPublished()
  {
    ModelProviderEntry stale = Endpoint("wafer/us", null, null, 0d);

    _ = Assert.Single(EndpointHealth.Of([stale]).Down([stale]));
  }

  [Fact]
  public void Of_TreatsAnEndpointThatPublishedNoUptimeAsHealthy()
  {
    // AN UNPUBLISHED FIGURE IS NOT AN OUTAGE. Dropping a row that said nothing would remove
    // capacity on no evidence.
    ModelProviderEntry unknown = Endpoint("wafer/us", null, null, null);

    Assert.Empty(EndpointHealth.Of([unknown]).Down([unknown]));
    Assert.Equal(["wafer/us"],
        EndpointHealth.Of([unknown]).Reachable([unknown]).Select(entry => entry.Variant.Slug));
  }

  [Fact]
  public void Reachable_FallsBackToEveryEndpointWhenAllAreDown()
  {
    // A routing preference that recovers must never fail a turn: an all-down list is the whole
    // list, and the provider's own routing decides.
    ModelProviderEntry a = Endpoint("a/fp4", 0d, 0d, 0d);
    ModelProviderEntry b = Endpoint("b/fp8", 0d, 0d, 0d);

    IReadOnlyList<ModelProviderEntry> reachable = EndpointHealth.Of([a, b]).Reachable([a, b]);

    Assert.Equal(["a/fp4", "b/fp8"], reachable.Select(entry => entry.Variant.Slug));
  }

  [Fact]
  public void None_DropsNothing()
      => Assert.Equal(2, EndpointHealth.None
          .Reachable([Endpoint("a", 0d, 0d, 0d), Endpoint("b", 0d, 0d, 0d)]).Count);

  [Fact]
  public void Of_RejectsANullList()
      => Assert.Throws<ArgumentNullException>(() => EndpointHealth.Of(null!));
}
