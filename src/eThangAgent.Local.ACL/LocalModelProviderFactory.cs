using eThangAgent.ModelDomain;

namespace eThangAgent.Local.ACL;

/// <summary>Creates local providers for per-spawn models. One address serves every model: the
///     model id travels in the request body, so every provider this factory creates shares the
///     base configuration and the transport.
///     <para>THE MODEL CONFIG IS NOT BOUND HERE. A local call names its model per request, and
///     the harness's walk resolves one entry per attempt, so a provider built once serves every
///     model the session selects.</para></summary>
/// <param name="baseConfig">The address every created provider calls.</param>
/// <param name="http">The HTTP client every created provider goes through.</param>
public sealed class LocalModelProviderFactory(LocalServerConfiguration baseConfig, HttpClient http)
    : IModelProviderFactory
{
  private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));

  private readonly LocalServerConfiguration _baseConfig =
      baseConfig ?? throw new ArgumentNullException(nameof(baseConfig));

  /// <inheritdoc />
  public IModelProvider Create(ModelConfig config)
  {
    ArgumentNullException.ThrowIfNull(config);
    return new LocalModelProvider(_http, _baseConfig);
  }
}
