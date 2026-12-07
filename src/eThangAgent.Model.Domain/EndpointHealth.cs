namespace eThangAgent.ModelDomain;

/// <summary>Which endpoints the catalog itself publishes as serving no traffic, and the rule that
///     turns that into the list an order may name.
///     <para>THIS IS THE EVIDENCE A SUCCESSFUL TURN CANNOT SUPPLY. The refusal ledger learns from a
///     4xx the harness receives, but the router retries a failing upstream itself and answers 200, so
///     a provider that is simply down never produces a failure the harness sees. The catalog already
///     carries the verdict: an endpoint that has served nothing publishes <c>uptime_last_30m</c> of
///     zero, and measured live on 2026-12-07 the two endpoints of
///     <c>deepseek/deepseek-v4.1-flash-1017</c> at 0% were also the two cheapest, so a price-only
///     order named them first on every request and paid their retry cost before falling back.
///     </para>
///     <para>THE ORDER IS A PREFERENCE, SO THIS DROPS RATHER THAN FORBIDS, and an all-down list falls
///     back to every endpoint. Dropping is what puts the next best endpoint first; falling back is what
///     keeps a routing signal that recovers in minutes from ever failing a turn.</para>
///     <para>UNKNOWN IS NOT DOWN. A row that published no uptime figure at any window has said nothing
///     about its health, and dropping it would remove capacity on no evidence - the same rule the
///     unknown-price and unknown-caching facts already follow.</para></summary>
public sealed class EndpointHealth
{
  private readonly IReadOnlyList<ModelProviderEntry> _down;

  /// <summary>Holds the endpoints the catalog publishes as serving no traffic.</summary>
  /// <param name="down">Every endpoint of the model being ordered that published no uptime.</param>
  public EndpointHealth(IReadOnlyList<ModelProviderEntry> down)
  {
    ArgumentNullException.ThrowIfNull(down);
    _down = down;
  }

  /// <summary>Nothing published as down: every endpoint stays reachable.</summary>
  public static EndpointHealth None { get; } = new([]);

  /// <summary>The endpoints an order may name: every endpoint whose most recent published uptime is
  ///     not zero, or - when every endpoint is down - the whole list.
  ///     <para>AN ENDPOINT IS JUDGED ON ITS MOST RECENT WINDOW, because that is the freshest fact the
  ///     catalog holds: a five-minute figure outranks a thirty-minute one, which outranks the day.
  ///     Reading an older window when a newer one exists would report a recovery as an outage.
  ///     </para></summary>
  /// <param name="endpoints">The model's endpoints, in the order they are to be ranked.</param>
  public IReadOnlyList<ModelProviderEntry> Reachable(IReadOnlyList<ModelProviderEntry> endpoints)
  {
    ArgumentNullException.ThrowIfNull(endpoints);
    List<ModelProviderEntry> reachable = [.. endpoints.Where(entry => !IsDown(entry))];
    return reachable.Count > 0 ? reachable : endpoints;
  }

  /// <summary>The endpoints of <paramref name="endpoints"/> this holds as down.</summary>
  /// <param name="endpoints">The model's endpoints.</param>
  public IReadOnlyList<ModelProviderEntry> Down(IReadOnlyList<ModelProviderEntry> endpoints)
  {
    ArgumentNullException.ThrowIfNull(endpoints);
    return [.. endpoints.Where(IsDown)];
  }

  /// <summary>True when this holds <paramref name="entry"/> as down.</summary>
  private bool IsDown(ModelProviderEntry entry) => _down.Any(down => ReferenceEquals(down, entry));

  /// <summary>The endpoints <paramref name="endpoints"/> publishes as serving no traffic: the ones
  ///     whose most recent published uptime figure is exactly zero.
  ///     <para>A NULL FIGURE AT EVERY WINDOW IS NOT DOWN, and neither is a figure the row never
  ///     carried. Only a published zero is a statement that the endpoint served nothing.</para>
  ///     </summary>
  /// <param name="endpoints">The model's endpoints.</param>
  public static EndpointHealth Of(IReadOnlyList<ModelProviderEntry> endpoints)
  {
    ArgumentNullException.ThrowIfNull(endpoints);
    return new EndpointHealth([.. endpoints.Where(entry => MostRecentUptime(entry) == 0d)]);
  }

  /// <summary>The endpoint's most recent published uptime percentage, or null when it published none
  ///     at any window.</summary>
  private static double? MostRecentUptime(ModelProviderEntry entry)
      => entry.UptimeLast5m ?? entry.UptimeLast30m ?? entry.UptimeLast1d;
}
