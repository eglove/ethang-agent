using System.Globalization;
using System.Text.Json;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Storage.ACL;

/// <summary>The per-(provider, workspace) model choice stored in the app preference store.
///     <para>THE STORED KEYS ARE THE ONES THE DESKTOP HAS ALWAYS WRITTEN, so every workspace
///     that committed a choice before this store existed keeps it: the model choice document
///     under <c>model_provider_choice</c> (with the retired <c>model_choice</c> key still read
///     as a fallback), the effort under <c>effort_choice</c>, the sampling knob texts under
///     <c>sampling_prefs</c>, and the opaque provider settings under <c>provider_settings</c>.
///     </para>
///     <para>THIS STORE IS THE ONE PLACE THOSE KEYS ARE NAMED. The desktop's pickers, the
///     background launches, the workflow nodes, and the HTTP API all resolve their default
///     through it, so no surface can read a different choice than another.</para></summary>
/// <param name="preferences">The app preference store the choice is kept in.</param>
public sealed class PreferenceWorkspaceModelChoiceStore(IAppPreferenceStore preferences)
    : IWorkspaceModelChoiceStore
{
  private const string TemperatureKnob = "temperature";
  private const string MaxTokensKnob = "maxTokens";
  private const string TopPKnob = "topP";
  private const string TopKKnob = "topK";
  private const string FrequencyPenaltyKnob = "frequencyPenalty";
  private const string PresencePenaltyKnob = "presencePenalty";
  private const string RepetitionPenaltyKnob = "repetitionPenalty";
  private const string MinPKnob = "minP";
  private const string TopAKnob = "topA";
  private const string SeedKnob = "seed";
  private const string VerbosityKnob = "verbosity";
  private const string ParallelToolCallsKnob = "parallelToolCalls";

  private readonly IAppPreferenceStore _preferences =
      preferences ?? throw new ArgumentNullException(nameof(preferences));

  /// <inheritdoc />
  public async Task<Result<ModelChoice?>> ReadAsync(string providerName, string workspaceRoot,
      CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ModelSelection? selection = await ReadSelectionAsync(providerName, workspaceRoot, ct)
        .ConfigureAwait(false);
    ReasoningEffort? effort = await ReadEffortAsync(providerName, workspaceRoot, ct)
        .ConfigureAwait(false);
    Dictionary<string, string>? knobs = await ReadKnobsAsync(providerName, workspaceRoot, ct)
        .ConfigureAwait(false);
    string? providerSettings = await _preferences
        .GetAsync(ProviderSettingsKey(providerName, workspaceRoot), ct).ConfigureAwait(false);

    return selection is null && effort is null && knobs is null && providerSettings is null
        ? Result.Success<ModelChoice?>(null)
        : Result.Success<ModelChoice?>(Compose(selection, effort, knobs, providerSettings));
  }

  /// <inheritdoc />
  public async Task<Result<IReadOnlyDictionary<string, string>?>> ReadKnobTextsAsync(
      string providerName, string workspaceRoot, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    Dictionary<string, string>? knobs = await ReadKnobsAsync(providerName, workspaceRoot, ct)
        .ConfigureAwait(false);
    return Result.Success<IReadOnlyDictionary<string, string>?>(knobs);
  }

  /// <inheritdoc />
  public async Task<Result<bool>> WriteAsync(string providerName, string workspaceRoot,
      ModelChoice choice, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(choice);
    Result<ModelChoice> validated = Validate(choice);
    if (!validated.IsSuccess)
    {
      return Result.Failure<bool>(validated.Error);
    }

    ModelChoice value = validated.Value;
    bool landed = await WriteSelectionAsync(providerName, workspaceRoot, value, ct)
        .ConfigureAwait(false);
    landed &= await WriteKeyAsync(EffortKey(providerName, workspaceRoot),
        value.Effort?.ToString(), ct).ConfigureAwait(false);
    landed &= await WriteKeyAsync(SamplingKey(providerName, workspaceRoot),
        SamplingPayload(value), ct).ConfigureAwait(false);
    landed &= await WriteKeyAsync(ProviderSettingsKey(providerName, workspaceRoot),
        value.ProviderSettings, ct).ConfigureAwait(false);
    return Result.Success(landed);
  }

  /// <summary>The choice the stored keys compose: the selection document's entries, variant,
  ///     tier, and mode, the effort, the typed knobs, and the opaque provider settings.</summary>
  private static ModelChoice Compose(ModelSelection? selection, ReasoningEffort? effort,
      Dictionary<string, string>? knobs, string? providerSettings) => new()
      {
        Entries = selection?.Entries,
        Variant = selection is { Variant: var variant } && variant != ModelVariant.Standard
            ? variant
            : null,
        Retention = selection?.Retention,
        Mode = selection is { Mode: var mode } && mode != ModelListMode.Priority ? mode : null,
        Effort = effort,
        Temperature = ParseFloat(knobs, TemperatureKnob),
        MaxTokens = ParseInt(knobs, MaxTokensKnob),
        TopP = ParseFloat(knobs, TopPKnob),
        TopK = ParseInt(knobs, TopKKnob),
        FrequencyPenalty = ParseFloat(knobs, FrequencyPenaltyKnob),
        PresencePenalty = ParseFloat(knobs, PresencePenaltyKnob),
        RepetitionPenalty = ParseFloat(knobs, RepetitionPenaltyKnob),
        MinP = ParseFloat(knobs, MinPKnob),
        TopA = ParseFloat(knobs, TopAKnob),
        Seed = ParseInt(knobs, SeedKnob),
        Verbosity = ParseVerbosity(knobs),
        ParallelToolCalls = ParseBool(knobs, ParallelToolCallsKnob),
        ProviderSettings = providerSettings,
      };

  /// <summary>Validates the complete choice through the domain's own rules, so a refused
  ///     selection or knob never reaches the store.</summary>
  private static Result<ModelChoice> Validate(ModelChoice choice)
      => ModelChoice.Create(
          entries: choice.Entries,
          variant: choice.Variant,
          retention: choice.Retention,
          effort: choice.Effort,
          temperature: choice.Temperature,
          maxTokens: choice.MaxTokens,
          topP: choice.TopP,
          topK: choice.TopK,
          frequencyPenalty: choice.FrequencyPenalty,
          presencePenalty: choice.PresencePenalty,
          repetitionPenalty: choice.RepetitionPenalty,
          minP: choice.MinP,
          topA: choice.TopA,
          seed: choice.Seed,
          verbosity: choice.Verbosity,
          parallelToolCalls: choice.ParallelToolCalls,
          providerSettings: choice.ProviderSettings,
          mode: choice.Mode);

  /// <summary>Writes (or clears) the model choice document and drops the retired key.</summary>
  private async Task<bool> WriteSelectionAsync(string providerName, string workspaceRoot,
      ModelChoice choice, CancellationToken ct)
      => choice.Entries is { Count: > 0 } entries
          ? await WriteEntriesAsync(providerName, workspaceRoot, choice, entries, ct)
              .ConfigureAwait(false)
          : await ClearSelectionAsync(providerName, workspaceRoot, ct).ConfigureAwait(false);

  /// <summary>Writes the selection document for a choice that names a model list, and drops
  ///     the retired key.</summary>
  private async Task<bool> WriteEntriesAsync(string providerName, string workspaceRoot,
      ModelChoice choice, IReadOnlyList<ModelSelectionEntry> entries, CancellationToken ct)
  {
    Result<ModelSelection> selection = ModelSelection.Create(entries,
        choice.Variant ?? ModelVariant.Standard,
        choice.Retention ?? RetentionPolicy.ZeroDataRetention,
        choice.Mode ?? ModelListMode.Priority);
    bool landed = await WriteKeyAsync(ModelChoiceKey(providerName, workspaceRoot),
        selection.Value!.Serialize(), ct).ConfigureAwait(false);
    _ = await _preferences.DeleteAsync(LegacyModelChoiceKey(providerName, workspaceRoot), ct)
        .ConfigureAwait(false);
    return landed;
  }

  /// <summary>Clears both the current and the retired model choice keys.</summary>
  private async Task<bool> ClearSelectionAsync(string providerName, string workspaceRoot,
      CancellationToken ct)
  {
    bool cleared = await WriteKeyAsync(ModelChoiceKey(providerName, workspaceRoot), null, ct)
        .ConfigureAwait(false);
    return await WriteKeyAsync(LegacyModelChoiceKey(providerName, workspaceRoot), null, ct)
        .ConfigureAwait(false) && cleared;
  }

  /// <summary>Writes one key, skipping a value already stored unchanged and deleting one the
  ///     choice leaves unset.</summary>
  private async Task<bool> WriteKeyAsync(string key, string? value, CancellationToken ct)
  {
    string? current = await _preferences.GetAsync(key, ct).ConfigureAwait(false);
    return value is null
        ? current is null || await _preferences.DeleteAsync(key, ct).ConfigureAwait(false)
        : string.Equals(current, value, StringComparison.Ordinal)
            || await _preferences.SetAsync(key, value, ct).ConfigureAwait(false);
  }

  /// <summary>The stored selection document, or null when none is stored. The retired key is
  ///     the fallback, not a second source: a workspace that has not committed since the
  ///     rename still restores its model from it.</summary>
  private async Task<ModelSelection?> ReadSelectionAsync(string providerName,
      string workspaceRoot, CancellationToken ct)
  {
    string? stored = await _preferences.GetAsync(ModelChoiceKey(providerName, workspaceRoot), ct)
        .ConfigureAwait(false)
        ?? await _preferences.GetAsync(LegacyModelChoiceKey(providerName, workspaceRoot), ct)
            .ConfigureAwait(false);
    if (stored is null)
    {
      return null;
    }

    Result<ModelSelection> parsed = ModelSelection.Parse(stored);
    return parsed.IsSuccess ? parsed.Value : null;
  }

  /// <summary>The stored effort, or null when unset or not a level this build defines.
  ///     </summary>
  private async Task<ReasoningEffort?> ReadEffortAsync(string providerName, string workspaceRoot,
      CancellationToken ct)
  {
    string? stored = await _preferences.GetAsync(EffortKey(providerName, workspaceRoot), ct)
        .ConfigureAwait(false);
    return Enum.TryParse(stored, ignoreCase: true, out ReasoningEffort effort)
        && Enum.IsDefined(effort)
            ? effort
            : null;
  }

  /// <summary>The stored knob text map, or null when unset or unreadable.</summary>
  private async Task<Dictionary<string, string>?> ReadKnobsAsync(string providerName,
      string workspaceRoot, CancellationToken ct)
  {
    string? stored = await _preferences.GetAsync(SamplingKey(providerName, workspaceRoot), ct)
        .ConfigureAwait(false);
    if (stored is null)
    {
      return null;
    }

    try
    {
      return JsonSerializer.Deserialize<Dictionary<string, string>>(stored);
    }
    catch (JsonException)
    {
      return null;
    }
  }

  /// <summary>The knob text map the typed knobs serialize to, or null when every knob is
  ///     unset. The texts are the settings window's own vocabulary, so the window prefills
  ///     from the same map it saves.</summary>
  private static string? SamplingPayload(ModelChoice choice)
  {
    Dictionary<string, string> texts = [];
    AddFloat(texts, TemperatureKnob, choice.Temperature);
    AddInt(texts, MaxTokensKnob, choice.MaxTokens);
    AddFloat(texts, TopPKnob, choice.TopP);
    AddInt(texts, TopKKnob, choice.TopK);
    AddFloat(texts, FrequencyPenaltyKnob, choice.FrequencyPenalty);
    AddFloat(texts, PresencePenaltyKnob, choice.PresencePenalty);
    AddFloat(texts, RepetitionPenaltyKnob, choice.RepetitionPenalty);
    AddFloat(texts, MinPKnob, choice.MinP);
    AddFloat(texts, TopAKnob, choice.TopA);
    AddInt(texts, SeedKnob, choice.Seed);
    AddText(texts, VerbosityKnob,
        choice.Verbosity is { } verbosity ? VerbosityText(verbosity) : null);
    AddText(texts, ParallelToolCallsKnob, BoolText(choice.ParallelToolCalls));
    return texts.Count == 0 ? null : JsonSerializer.Serialize(texts);
  }

  /// <summary>The settings window's vocabulary text for one verbosity level.</summary>
  private static string VerbosityText(VerbosityLevel level) => level switch
  {
    VerbosityLevel.Low => "low",
    VerbosityLevel.Medium => "medium",
    VerbosityLevel.High => "high",
    VerbosityLevel.XHigh => "xhigh",
    VerbosityLevel.Max => "max",
    _ => throw new ArgumentOutOfRangeException(nameof(level), level,
        "every verbosity level must state its vocabulary text."),
  };

  /// <summary>The settings window's vocabulary text for one boolean knob, or null when
  ///     unstated.</summary>
  private static string? BoolText(bool? value) => value switch
  {
    null => null,
    true => "true",
    false => "false",
  };

  /// <summary>Records one float knob's text when the knob is stated.</summary>
  private static void AddFloat(Dictionary<string, string> texts, string knob, float? value)
  {
    if (value is { } number)
    {
      texts[knob] = number.ToString(CultureInfo.InvariantCulture);
    }
  }

  /// <summary>Records one integer knob's text when the knob is stated.</summary>
  private static void AddInt(Dictionary<string, string> texts, string knob, int? value)
  {
    if (value is { } number)
    {
      texts[knob] = number.ToString(CultureInfo.InvariantCulture);
    }
  }

  /// <summary>Records one text knob when it is stated.</summary>
  private static void AddText(Dictionary<string, string> texts, string knob, string? value)
  {
    if (value is not null)
    {
      texts[knob] = value;
    }
  }

  private static float? ParseFloat(Dictionary<string, string>? knobs, string name)
      => knobs is not null && knobs.TryGetValue(name, out string? text)
          && float.TryParse(text, CultureInfo.InvariantCulture, out float value)
              ? value
              : null;

  private static int? ParseInt(Dictionary<string, string>? knobs, string name)
      => knobs is not null && knobs.TryGetValue(name, out string? text)
          && int.TryParse(text, CultureInfo.InvariantCulture, out int value)
              ? value
              : null;

  private static bool? ParseBool(Dictionary<string, string>? knobs, string name)
      => knobs is not null && knobs.TryGetValue(name, out string? text)
          && bool.TryParse(text, out bool value)
              ? value
              : null;

  private static VerbosityLevel? ParseVerbosity(Dictionary<string, string>? knobs)
      => knobs is not null && knobs.TryGetValue(VerbosityKnob, out string? text)
          && Enum.TryParse(text, ignoreCase: true, out VerbosityLevel value)
          && Enum.IsDefined(value)
              ? value
              : null;

  /// <summary>The key of the stored model choice document for one (provider, workspace)
  ///     pair.</summary>
  private static string ModelChoiceKey(string providerName, string workspaceRoot)
      => $"model_provider_choice:{providerName}:{workspaceRoot}";

  /// <summary>The retired key that stored a bare model id; read as a fallback only.</summary>
  private static string LegacyModelChoiceKey(string providerName, string workspaceRoot)
      => $"model_choice:{providerName}:{workspaceRoot}";

  /// <summary>The key of the stored effort choice.</summary>
  private static string EffortKey(string providerName, string workspaceRoot)
      => $"effort_choice:{providerName}:{workspaceRoot}";

  /// <summary>The key of the stored sampling knob texts.</summary>
  private static string SamplingKey(string providerName, string workspaceRoot)
      => $"sampling_prefs:{providerName}:{workspaceRoot}";

  /// <summary>The key of the stored opaque provider settings.</summary>
  private static string ProviderSettingsKey(string providerName, string workspaceRoot)
      => $"provider_settings:{providerName}:{workspaceRoot}";
}
