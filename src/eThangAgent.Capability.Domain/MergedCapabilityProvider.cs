namespace eThangAgent.CapabilityDomain;

/// <summary>Aggregates several capability providers under one provider id, merging their action lists and dispatching invocations to the owning source.</summary>
public sealed class MergedCapabilityProvider : ICapabilityProvider
{
  private readonly IReadOnlyList<ICapabilityProvider> _sources;

  public MergedCapabilityProvider(string id, IReadOnlyList<ICapabilityProvider> sources)
  {
    Id = id;
    _sources = sources ?? throw new ArgumentNullException(nameof(sources));
    Actions = [.. _sources.SelectMany(s => s.Actions)];
  }

  public string Id { get; }

  public IReadOnlyList<ActionDescriptor> Actions { get; }

  public async Task<CapabilityInvocationResult> InvokeAsync(
      string actionName, string jsonArguments, CancellationToken ct = default)
  {
    // FirstOrDefault short-circuits exactly like the original loop: the first
    // source exposing the action wins.
    ICapabilityProvider? source = _sources.FirstOrDefault(s => s.Actions.Any(a => a.Name == actionName));
    return source is not null
      ? await source.InvokeAsync(actionName, jsonArguments, ct).ConfigureAwait(false)
      : CapabilityInvocationResult.Fail($"Error [UnknownAction]: Unknown action: {actionName}.");
  }
}
