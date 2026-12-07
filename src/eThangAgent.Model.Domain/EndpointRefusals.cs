namespace eThangAgent.ModelDomain;

/// <summary>One endpoint's provider refusing a call with a 4xx, as the wire reported it: which
///     model, which provider, what it said, when it was seen, and when the refusal stops
///     counting.
///     <para>THE KEY IS THE PROVIDER NAME, BECAUSE THAT IS WHAT A 4XX GIVES US. A refusal body
///     names the provider that refused (<c>error.metadata.provider_name</c>) and never the
///     endpoint tag, so a refusal cannot distinguish two endpoints of one provider - and
///     pretending it could would leave the second endpoint to absorb the next call and refuse
///     it too. The unit of exclusion is therefore the provider, for one model.</para>
///     <para>A REFUSAL IS A WINDOW, NOT A BAN. Capacity comes back, so the record carries the
///     instant it stops applying and nothing here decides that instant.</para></summary>
/// <param name="ModelId">The base catalog model the refused call was for.</param>
/// <param name="ProviderName">The provider the error body named as having refused.</param>
/// <param name="Code">The domain code the refusal carried, for stating why it is dropped.
///     </param>
/// <param name="ObservedAt">When the refusal was seen.</param>
/// <param name="ExpiresAt">When the refusal stops applying.</param>
public sealed record EndpointRefusal(
    string ModelId,
    string ProviderName,
    string Code,
    DateTimeOffset ObservedAt,
    DateTimeOffset ExpiresAt)
{
  /// <summary>True when this refusal still applies at <paramref name="now"/>: an expiry
  ///     exactly now is still in force, so a window never ends before the instant it names.
  ///     </summary>
  /// <param name="now">The instant to judge the refusal at.</param>
  public bool IsInForceAt(DateTimeOffset now) => ExpiresAt >= now;
}

/// <summary>The endpoint refusals a Cheapest order is built against, and the rule that turns
///     them into the list of endpoints an order may name.
///     <para>THE ORDER IS A PREFERENCE, SO THIS DROPS RATHER THAN FORBIDS. An endpoint left out
///     of <c>provider.order</c> stays reachable through the provider's own routing when the
///     named ones cannot serve, which is the correct degradation for a capacity signal that
///     recovers - and it is why this rule cannot fail a turn.</para>
///     <para>ALL-REFUSED FALLS BACK TO EVERYTHING. An order naming nothing is a routing
///     instruction the catalog never justified, so when every endpoint is out of capacity the
///     honest answer is the whole list and the provider's own routing, not an empty order.
///     </para></summary>
public sealed class EndpointRefusals
{
  private readonly IReadOnlyList<EndpointRefusal> _refusals;

  /// <summary>Holds <paramref name="refusals"/> as the evidence an order is built against.
  ///     </summary>
  /// <param name="refusals">Every refusal known for the scope being ordered.</param>
  public EndpointRefusals(IReadOnlyList<EndpointRefusal> refusals)
  {
    ArgumentNullException.ThrowIfNull(refusals);
    _refusals = refusals;
  }

  /// <summary>No refusal at all: every endpoint stays reachable.</summary>
  public static EndpointRefusals None { get; } = new([]);

  /// <summary>The endpoints an order may name: those whose provider has not refused this
  ///     model, or - when every endpoint is refused - the whole list.
  ///     <para>AN ENDPOINT THAT NAMES NO PROVIDER IS NEVER DROPPED. A refusal is matched on the
  ///     provider name, so a row that names none cannot be shown to be refused, and dropping it
  ///     would remove an endpoint on no evidence.</para></summary>
  /// <param name="endpoints">The model's priced endpoints.</param>
  /// <param name="now">The instant the refusals are judged at.</param>
  public IReadOnlyList<ModelProviderEntry> Reachable(IReadOnlyList<ModelProviderEntry> endpoints,
      DateTimeOffset now)
  {
    ArgumentNullException.ThrowIfNull(endpoints);
    List<ModelProviderEntry> reachable = [.. endpoints.Where(entry => !IsRefused(entry, now))];
    return reachable.Count > 0 ? reachable : endpoints;
  }

  /// <summary>True when some in-force refusal names this endpoint's provider for this
  ///     endpoint's model.</summary>
  private bool IsRefused(ModelProviderEntry entry, DateTimeOffset now)
      => entry.ProviderName is { Length: > 0 } provider
          && _refusals.Any(refusal => refusal.IsInForceAt(now)
              && string.Equals(refusal.ModelId, entry.ModelId, StringComparison.Ordinal)
              && string.Equals(refusal.ProviderName, provider, StringComparison.Ordinal));
}
