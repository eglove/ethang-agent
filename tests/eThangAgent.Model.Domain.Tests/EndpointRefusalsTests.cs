namespace eThangAgent.ModelDomain.Tests;

// A Cheapest order names endpoints the provider should prefer. One whose provider has just
// refused a call with a 4xx is left out of that order: the user asked for cheap, and an
// endpoint that is out of capacity is not cheap, it is a wait. The refusal is keyed by the
// PROVIDER NAME the error body reports, because that is the identity a 4xx actually gives us -
// so every endpoint of that provider goes, not just the one that happened to be tried.
public class EndpointRefusalsTests
{
  private const string Model = "alpha/model";
  private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

  private static ModelProviderEntry Endpoint(string slug, string provider = "Sail Research")
      => new(Model, provider, 1e-7m, 1e-8m, 2e-7m, 128_000, 8_192,
          SupportsToolUse: true, SupportsVision: false, SupportsTextOutput: true,
          IntelligenceScore: null, CodingScore: null, AgenticScore: null,
          LatencyMs: null, ThroughputTokensPerSec: null, Description: null)
      {
        Variant = new EndpointVariant(slug),
      };

  private static EndpointRefusal Refusal(string provider, DateTimeOffset? expiresAt = null,
      string model = Model)
      => new(model, provider, "RateLimited", Now, expiresAt ?? Now.AddMinutes(5));

  [Fact]
  public void AnEndpointWhoseProviderRefused_IsLeftOut()
  {
    ModelProviderEntry sail = Endpoint("sail-research/fp4");
    ModelProviderEntry other = Endpoint("parasail/fp4", "Parasail");

    IReadOnlyList<ModelProviderEntry> reachable = new EndpointRefusals([Refusal("Sail Research")])
        .Reachable([sail, other], Now);

    Assert.Equal(["parasail/fp4"], reachable.Select(e => e.Variant.Slug));
  }

  [Fact]
  public void EveryEndpointOfTheRefusingProvider_IsLeftOut_NotJustTheOneTried()
  {
    // The error body names a provider, never a tag, so the refusal cannot distinguish
    // sail-research/fp4 from sail-research/fp4/us - and dropping only one would leave the
    // other to absorb the next call and refuse it too.
    ModelProviderEntry primary = Endpoint("sail-research/fp4");
    ModelProviderEntry regional = Endpoint("sail-research/fp4/us");
    ModelProviderEntry other = Endpoint("parasail/fp4", "Parasail");

    IReadOnlyList<ModelProviderEntry> reachable = new EndpointRefusals([Refusal("Sail Research")])
        .Reachable([primary, regional, other], Now);

    Assert.Equal(["parasail/fp4"], reachable.Select(e => e.Variant.Slug));
  }

  [Fact]
  public void ARefusalForAnotherModel_DoesNotDropThisModelsEndpoints()
  {
    ModelProviderEntry sail = Endpoint("sail-research/fp4");
    EndpointRefusals refusals = new([Refusal("Sail Research", model: "beta/other")]);

    Assert.Equal(["sail-research/fp4"],
        refusals.Reachable([sail], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public void AnExpiredRefusal_IsNoLongerARefusal()
  {
    // A rate limit is a capacity signal that recovers, so the drop is a window and not a ban.
    ModelProviderEntry sail = Endpoint("sail-research/fp4");
    EndpointRefusals refusals = new([Refusal("Sail Research", Now.AddSeconds(-1))]);

    Assert.Equal(["sail-research/fp4"],
        refusals.Reachable([sail], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public void ARefusalExpiringExactlyNow_IsStillInForce()
  {
    ModelProviderEntry sail = Endpoint("sail-research/fp4");
    ModelProviderEntry other = Endpoint("parasail/fp4", "Parasail");
    EndpointRefusals refusals = new([Refusal("Sail Research", Now)]);

    Assert.Equal(["parasail/fp4"],
        refusals.Reachable([sail, other], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public void AnAllRefusedList_FallsBackToTheWholeList_SoTheVariantStillSendsAnOrder()
  {
    // An order naming nothing is a routing instruction the catalog never justified; the
    // provider's own routing is the honest answer when every endpoint is out of capacity.
    ModelProviderEntry first = Endpoint("sail-research/fp4");
    ModelProviderEntry second = Endpoint("parasail/fp4", "Parasail");
    EndpointRefusals refusals = new([Refusal("Sail Research"), Refusal("Parasail")]);

    Assert.Equal(["sail-research/fp4", "parasail/fp4"],
        refusals.Reachable([first, second], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public void NoRefusals_LeavesEveryEndpointReachable()
  {
    ModelProviderEntry sail = Endpoint("sail-research/fp4");

    Assert.Equal(["sail-research/fp4"],
        EndpointRefusals.None.Reachable([sail], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public void AnEmptyList_IsReturnedEmpty()
      => Assert.Empty(EndpointRefusals.None.Reachable([], Now));

  [Fact]
  public void ANullList_IsRefused()
      => Assert.Throws<ArgumentNullException>(() => EndpointRefusals.None.Reachable(null!, Now));

  [Fact]
  public void ANullRefusalList_IsRefused()
      => Assert.Throws<ArgumentNullException>(() => new EndpointRefusals(null!));
}
