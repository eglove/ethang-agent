namespace eThangAgent.ModelDomain;

/// <summary>Which endpoints a Cheapest order may name, judged by how long they have actually taken
///     to send a first token in this ledger.
///     <para>WHY A LATENCY BOUND BELONGS TO THE CHEAPEST VARIANT: the order is a preference the
///     provider is asked to honour, and a listed endpoint that takes many seconds to start
///     streaming turns a cheap call into a stalled one. The user chose 'cheapest', not 'cheapest
///     at any speed', so an endpoint that has measurably failed to be responsive is dropped from
///     the order rather than preferred by it.</para>
///     <para>THE BOUND IS A CEILING ON THE MEASURED MEDIAN, NOT A LATENCY CONTRACT: it decides
///     membership of an order, and an order is a preference with fallbacks allowed, so a dropped
///     endpoint is still reachable through the provider's own routing. Nothing here fails a
///     turn.</para>
///     <para>AN UNMEASURED ENDPOINT IS NOT DROPPED. Null is 'nobody measured it', which is a
///     different fact from 'it was slow' - and dropping every endpoint this ledger has not yet
///     seen would leave a fresh workspace with no order at all, which is the opposite of what
///     the variant exists to do.</para></summary>
public static class CheapestLatency
{
  /// <summary>How long an endpoint's measured median time to first token may be before a
  ///     Cheapest order stops naming it. One second is the point at which a reply stops
  ///     feeling immediate, which is the whole of what the user asked this variant to
  ///     protect.</summary>
  public static readonly TimeSpan FirstTokenCeiling = TimeSpan.FromSeconds(1);

  /// <summary>True when the endpoint's measured median first-token latency is at or below
  ///     <see cref="FirstTokenCeiling"/>.
  ///     <para>A NEGATIVE OR ABSENT MEASUREMENT IS NOT SLOW: a row nothing timed, and a median
  ///     that cannot exist, both read as unmeasured, and unmeasured endpoints stay in the
  ///     order.</para></summary>
  /// <param name="medianFirstTokenMs">The endpoint's measured median time to first token in
  ///     milliseconds, or null when nothing measured it.</param>
  public static bool IsResponsive(double? medianFirstTokenMs)
      => medianFirstTokenMs is not { } measured
          || measured < 0d
          || measured <= FirstTokenCeiling.TotalMilliseconds;

  /// <summary>The endpoints an order may name: those that are responsive, or - when every
  ///     endpoint measured is slow - the whole list.
  ///     <para>ALL-SLOW FALLS BACK TO EVERYTHING. Dropping every endpoint would leave the
  ///     variant with no order and silently hand the turn to the provider's own routing, which
  ///     is a different decision from the one the user made. The order then still ranks them by
  ///     cost, and the slowest is simply not preferred over a cheaper one.</para></summary>
  /// <param name="endpoints">The model's priced endpoints.</param>
  /// <param name="latencyOf">The measured median first-token latency for one endpoint, or null
  ///     when nothing measured it.</param>
  public static IReadOnlyList<ModelProviderEntry> Responsive(
      IReadOnlyList<ModelProviderEntry> endpoints,
      Func<ModelProviderEntry, double?> latencyOf)
  {
    ArgumentNullException.ThrowIfNull(endpoints);
    ArgumentNullException.ThrowIfNull(latencyOf);
    List<ModelProviderEntry> responsive = [.. endpoints.Where(entry => IsResponsive(latencyOf(entry)))];
    return responsive.Count > 0 ? responsive : endpoints;
  }
}
