using eThangAgent.SharedKernel;

namespace eThangAgent.CapabilityDomain;

/// <summary>A capability registry narrowed to ONE action, advertisement included: the
///     surface a turn exposes when the harness has told it to hand the work to a successor.
///     <para>THE ADVERTISEMENT IS NARROWED TOO, unlike <see cref="FilteredCapabilityRegistry"/>,
///     which leaves metadata alone because a grant filter is a policy over a surface the
///     model may still see. Here the surface itself is the message: one provider listing one
///     action is what tells the model, without any prose, that there is nothing else to do.
///     </para>
///     <para>Every other name fails with GrantViolation naming the action, so a script that
///     reaches for a tool it held a moment ago reads the same refusal shape a grant denial
///     produces.</para></summary>
public sealed class SingleActionCapabilityRegistry(ICapabilityRegistry inner, string providerId,
    string actionName, Action<string>? onDenial = null) : ICapabilityRegistry
{
  private readonly ICapabilityRegistry _inner = inner ?? throw new ArgumentNullException(nameof(inner));
  private readonly string _actionName = string.IsNullOrWhiteSpace(actionName)
      ? throw new ArgumentException("An action name is required.", nameof(actionName))
      : actionName;
  private readonly Action<string>? _onDenial = onDenial;

  /// <summary>The one provider carrying the one action, or an empty list when the inner
  ///     surface does not expose it at all (a host with no launch seam wired).</summary>
  public IReadOnlyList<ProviderCapabilities> Providers { get; } =
      Narrow(inner, providerId, actionName);

  public Result<ResolvedCapability> Resolve(string nameOrRef)
  {
    ArgumentNullException.ThrowIfNull(nameOrRef);
    Result<ResolvedCapability> resolved = _inner.Resolve(nameOrRef);
    // An unknown name keeps the inner registry's own error: a typo must stay
    // distinguishable from a policy refusal.
    return !resolved.IsSuccess || resolved.Value.Action.Name == _actionName
        ? resolved
        : Result.Failure<ResolvedCapability>(Denied(resolved.Value.Action.Name));
  }

  public Task<CapabilityInvocationResult> InvokeAsync(
      ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(capability);
    if (capability.Action.Name != _actionName)
    {
      _onDenial?.Invoke(capability.Action.Name);
      return Task.FromResult(CapabilityInvocationResult.Fail(
          "Error [GrantViolation]: action '" + capability.Action.Name
          + "' is not granted to this agent."));
    }

    return _inner.InvokeAsync(capability, jsonArguments, ct);
  }

  /// <summary>The refusal for an action this surface does not expose, audited once.</summary>
  private DomainError Denied(string deniedAction)
  {
    _onDenial?.Invoke(deniedAction);
    return new DomainError("GrantViolation",
        "action '" + deniedAction + "' is not granted to this agent.");
  }

  private static IReadOnlyList<ProviderCapabilities> Narrow(ICapabilityRegistry source,
      string providerId, string actionName)
  {
    ProviderCapabilities? provider = source.Providers
        .FirstOrDefault(p => p.Actions.Any(a => a.Name == actionName));
    return provider is null
        ? []
        : [new ProviderCapabilities(providerId, [provider.Actions.First(a => a.Name == actionName)])];
  }
}
