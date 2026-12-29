using eThangAgent.SharedKernel;

namespace eThangAgent.CapabilityDomain;

/// <summary>The plan-mode gate over a capability registry: while plan mode is enabled it
///     refuses every action that is not read-only with an in-band Error [PlanMode] result,
///     and loading the plan skill through skill_view or skill_invoke switches plan mode on.
///     Resolution stays untouched so unknown and grant errors read exactly as before.</summary>
public sealed class PlanModeCapabilityRegistry(
    ICapabilityRegistry inner,
    Func<bool> isEnabled,
    Action onPlanSkillLoaded) : ICapabilityRegistry
{
  /// <summary>The built-in skill whose loading switches plan mode on.</summary>
  public const string PlanSkillName = "plan";

  private readonly ICapabilityRegistry _inner = inner ?? throw new ArgumentNullException(nameof(inner));
  private readonly Func<bool> _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
  private readonly Action _onPlanSkillLoaded = onPlanSkillLoaded ?? throw new ArgumentNullException(nameof(onPlanSkillLoaded));

  public Result<ResolvedCapability> Resolve(string nameOrRef)
  {
    ArgumentNullException.ThrowIfNull(nameOrRef);
    return _inner.Resolve(nameOrRef);
  }

  public IReadOnlyList<ProviderCapabilities> Providers => _inner.Providers;

  public async Task<CapabilityInvocationResult> InvokeAsync(
      ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(capability);
    ArgumentNullException.ThrowIfNull(jsonArguments);
    bool enabled = _isEnabled();
    if (enabled && PlanModePolicy.Refusal(capability.Action.Name, jsonArguments) is { } refusal)
    {
      return CapabilityInvocationResult.Fail(refusal);
    }

    CapabilityInvocationResult result =
        await _inner.InvokeAsync(capability, jsonArguments, ct).ConfigureAwait(false);
    if (!enabled && !result.IsError && LoadsPlanSkill(capability.Action.Name, jsonArguments))
    {
      _onPlanSkillLoaded();
    }

    return result;
  }

  /// <summary>True when this call loads the plan skill: skill_view or skill_invoke with
  ///     name 'plan'.</summary>
  public static bool LoadsPlanSkill(string actionName, string jsonArguments)
  {
    if (actionName is not ("skill_view" or "skill_invoke"))
    {
      return false;
    }

    try
    {
      using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(jsonArguments);
      return document.RootElement.ValueKind is System.Text.Json.JsonValueKind.Object
          && document.RootElement.TryGetProperty("name", out System.Text.Json.JsonElement name)
          && name.ValueKind is System.Text.Json.JsonValueKind.String
          && string.Equals(name.GetString()?.Trim(), PlanSkillName, StringComparison.OrdinalIgnoreCase);
    }
    catch (System.Text.Json.JsonException)
    {
      return false;
    }
  }
}
