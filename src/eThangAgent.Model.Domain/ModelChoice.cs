using eThangAgent.SharedKernel;

namespace eThangAgent.ModelDomain;

/// <summary>One model choice, stated once and shared by every surface that serves a session:
///     the agent chat's pickers, a workspace UI's background turn, a workflow node's session,
///     the HTTP API, and the agent.launch tool.
///     <para>EVERY MEMBER IS OPTIONAL BECAUSE A CALLER STATES ONLY WHAT IT NAMES. Null is
///     'not stated', never 'clear': applying a choice over a session's live preferences changes
///     exactly the members it names and leaves the rest as the session already had them. A
///     caller that names only a model therefore keeps the workspace's routing variant, retention
///     tier, reasoning effort, and sampling knobs instead of silently dropping them.</para>
///     <para>THE ORDERED LIST IS THE DECISION: entry 1 runs and the rest are the ordered
///     fallbacks, each paired with the vendor that serves it.</para></summary>
public sealed record ModelChoice
{
  /// <summary>The ordered model+vendor entries, or null when the choice names no list.</summary>
  public IReadOnlyList<ModelSelectionEntry>? Entries { get; init; }

  /// <summary>The routing variant the list is served under, or null when unstated.</summary>
  public ModelVariant? Variant { get; init; }

  /// <summary>The retention tier the session routes under, or null when unstated.</summary>
  public RetentionPolicy? Retention { get; init; }

  /// <summary>How each turn walks the ordered list (Priority or Round Robin), or null when
  ///     unstated.</summary>
  public ModelListMode? Mode { get; init; }

  /// <summary>Reasoning effort, or null when unstated.</summary>
  public ReasoningEffort? Effort { get; init; }

  /// <summary>Sampling temperature, or null when unstated.</summary>
  public float? Temperature { get; init; }

  /// <summary>Maximum output tokens, or null when unstated.</summary>
  public int? MaxTokens { get; init; }

  /// <summary>Nucleus-sampling cutoff, or null when unstated.</summary>
  public float? TopP { get; init; }

  /// <summary>Top-K sample size, or null when unstated.</summary>
  public int? TopK { get; init; }

  /// <summary>Frequency penalty, or null when unstated.</summary>
  public float? FrequencyPenalty { get; init; }

  /// <summary>Presence penalty, or null when unstated.</summary>
  public float? PresencePenalty { get; init; }

  /// <summary>Repetition penalty, or null when unstated.</summary>
  public float? RepetitionPenalty { get; init; }

  /// <summary>Minimum probability cutoff, or null when unstated.</summary>
  public float? MinP { get; init; }

  /// <summary>Top-A sampling cutoff, or null when unstated.</summary>
  public float? TopA { get; init; }

  /// <summary>Deterministic seed, or null when unstated.</summary>
  public int? Seed { get; init; }

  /// <summary>Output verbosity, or null when unstated.</summary>
  public VerbosityLevel? Verbosity { get; init; }

  /// <summary>Whether parallel tool calls are allowed, or null when unstated.</summary>
  public bool? ParallelToolCalls { get; init; }

  /// <summary>Opaque provider-specific settings carried verbatim, or null when unstated.</summary>
  public string? ProviderSettings { get; init; }

  /// <summary>True when this choice names at least one model, so a session can serve it.</summary>
  public bool NamesAModel => Entries is { Count: > 0 };

  /// <summary>Builds a choice naming one model and nothing else.</summary>
  /// <param name="modelId">The base catalog model id.</param>
  /// <param name="vendor">The vendor that serves the model, or null for the session's own.
  ///     </param>
  public static ModelChoice For(string modelId, string? vendor = null)
      => new() { Entries = [new ModelSelectionEntry(modelId, vendor)] };

  /// <summary>Builds a choice, refusing anything that would put a request on the wire under a
  ///     model or a knob the caller did not name. The entries go through the same rules the
  ///     stored selection uses (no blank id, no unknown vendor, no repeat), and the knobs through
  ///     the same ranges a resolved config enforces.</summary>
  public static Result<ModelChoice> Create(
      IEnumerable<ModelSelectionEntry>? entries = null,
      ModelVariant? variant = null,
      RetentionPolicy? retention = null,
      ReasoningEffort? effort = null,
      float? temperature = null,
      int? maxTokens = null,
      float? topP = null,
      int? topK = null,
      float? frequencyPenalty = null,
      float? presencePenalty = null,
      float? repetitionPenalty = null,
      float? minP = null,
      float? topA = null,
      int? seed = null,
      VerbosityLevel? verbosity = null,
      bool? parallelToolCalls = null,
      string? providerSettings = null,
      ModelListMode? mode = null)
  {
    Result<IReadOnlyList<ModelSelectionEntry>?> normalized = NormalizeEntries(entries, variant,
        retention);
    if (!normalized.IsSuccess)
    {
      return Result.Failure<ModelChoice>(normalized.Error);
    }

    ModelChoice choice = new()
    {
      Entries = normalized.Value,
      Variant = variant,
      Retention = retention,
      Mode = mode,
      Effort = effort,
      Temperature = temperature,
      MaxTokens = maxTokens,
      TopP = topP,
      TopK = topK,
      FrequencyPenalty = frequencyPenalty,
      PresencePenalty = presencePenalty,
      RepetitionPenalty = repetitionPenalty,
      MinP = minP,
      TopA = topA,
      Seed = seed,
      Verbosity = verbosity,
      ParallelToolCalls = parallelToolCalls,
      ProviderSettings = providerSettings,
    };
    DomainError? knobError = ValidateKnobs(choice);
    return knobError is not null
        ? Result.Failure<ModelChoice>(knobError)
        : Result.Success(choice);
  }

  /// <summary>The first knob refusal, or null when every stated knob is in range. The
  ///     temperature and token-budget checks run first, then the shared sampling ranges.</summary>
  private static DomainError? ValidateKnobs(ModelChoice choice)
      => ModelConfig.ValidateTemperature(choice.Temperature)
          ?? (choice.MaxTokens is < 1
              ? new DomainError("InvalidModel", "MaxTokens must be positive.")
              : null)
          ?? ModelConfig.ValidateSampling(choice.TopP, choice.TopK, choice.FrequencyPenalty,
              choice.PresencePenalty, choice.RepetitionPenalty, choice.MinP, choice.TopA);

  /// <summary>The entries a choice may commit: unchanged when none were named, otherwise the
  ///     normalized list <see cref="ModelSelection.Create(IEnumerable{ModelSelectionEntry}, ModelVariant, RetentionPolicy, ModelListMode)"/>
  ///     accepts, or its refusal.</summary>
  private static Result<IReadOnlyList<ModelSelectionEntry>?> NormalizeEntries(
      IEnumerable<ModelSelectionEntry>? entries, ModelVariant? variant, RetentionPolicy? retention)
  {
    if (entries is null)
    {
      return Result.Success<IReadOnlyList<ModelSelectionEntry>?>(null);
    }

    Result<ModelSelection> selection = ModelSelection.Create(entries,
        variant ?? ModelVariant.Standard, retention ?? RetentionPolicy.ZeroDataRetention);
    return selection.IsSuccess
        ? Result.Success<IReadOnlyList<ModelSelectionEntry>?>(selection.Value.Entries)
        : Result.Failure<IReadOnlyList<ModelSelectionEntry>?>(selection.Error);
  }

  /// <summary>Captures a session's whole live preference set as one choice.</summary>
  /// <param name="source">The preferences to capture.</param>
  public static ModelChoice From(SessionModelPreferences source)
  {
    ArgumentNullException.ThrowIfNull(source);
    return new ModelChoice
    {
      Entries = source.Entries,
      Variant = source.ModelVariant,
      Retention = source.Retention,
      Mode = source.ModelListMode,
      Effort = source.ReasoningEffort,
      Temperature = source.Temperature,
      MaxTokens = source.MaxTokens,
      TopP = source.TopP,
      TopK = source.TopK,
      FrequencyPenalty = source.FrequencyPenalty,
      PresencePenalty = source.PresencePenalty,
      RepetitionPenalty = source.RepetitionPenalty,
      MinP = source.MinP,
      TopA = source.TopA,
      Seed = source.Seed,
      Verbosity = source.Verbosity,
      ParallelToolCalls = source.ParallelToolCalls,
      ProviderSettings = source.ProviderSettings,
    };
  }

  /// <summary>Applies every member this choice states onto <paramref name="target"/>,
  ///     leaving every member it does not state exactly as the target had it.</summary>
  /// <param name="target">The live preferences to change.</param>
  public void ApplyTo(SessionModelPreferences target)
  {
    ArgumentNullException.ThrowIfNull(target);
    ApplySelection(target);
    ApplySampling(target);
    ApplyOutput(target);
  }

  /// <summary>The selection members: the ordered list, the routing variant, the retention tier,
  ///     and the list mode.</summary>
  private void ApplySelection(SessionModelPreferences target)
  {
    if (Entries is not null)
    {
      target.Entries = Entries;
    }

    if (Variant is { } variant)
    {
      target.ModelVariant = variant;
    }

    if (Retention is { } retention)
    {
      target.Retention = retention;
    }

    if (Mode is { } mode)
    {
      target.ModelListMode = mode;
    }
  }

  /// <summary>The sampling knobs: temperature, the token budget, and the cutoffs and
  ///     penalties.</summary>
  private void ApplySampling(SessionModelPreferences target)
  {
    if (Temperature is { } temperature)
    {
      target.Temperature = temperature;
    }

    if (MaxTokens is { } maxTokens)
    {
      target.MaxTokens = maxTokens;
    }

    if (TopP is { } topP)
    {
      target.TopP = topP;
    }

    if (TopK is { } topK)
    {
      target.TopK = topK;
    }

    if (FrequencyPenalty is { } frequencyPenalty)
    {
      target.FrequencyPenalty = frequencyPenalty;
    }

    if (PresencePenalty is { } presencePenalty)
    {
      target.PresencePenalty = presencePenalty;
    }

    if (RepetitionPenalty is { } repetitionPenalty)
    {
      target.RepetitionPenalty = repetitionPenalty;
    }

    if (MinP is { } minP)
    {
      target.MinP = minP;
    }

    if (TopA is { } topA)
    {
      target.TopA = topA;
    }
  }

  /// <summary>The output-shape members: effort, seed, verbosity, parallel tool calls, and the
  ///     opaque provider settings.</summary>
  private void ApplyOutput(SessionModelPreferences target)
  {
    if (Effort is { } effort)
    {
      target.ReasoningEffort = effort;
    }

    if (Seed is { } seed)
    {
      target.Seed = seed;
    }

    if (Verbosity is { } verbosity)
    {
      target.Verbosity = verbosity;
    }

    if (ParallelToolCalls is { } parallelToolCalls)
    {
      target.ParallelToolCalls = parallelToolCalls;
    }

    if (ProviderSettings is not null)
    {
      target.ProviderSettings = ProviderSettings;
    }
  }

  /// <summary>This choice with every unstated member filled from <paramref name="fallback"/>.
  ///     A member this choice states wins; a member it leaves null takes the fallback's value.
  ///     </summary>
  /// <param name="fallback">The choice to fall back to, or null for this choice unchanged.
  ///     </param>
  public ModelChoice Over(ModelChoice? fallback) => fallback is null
      ? this
      : OverSelection(fallback).OverCore(fallback).OverPenalties(fallback).OverOutput(fallback);

  /// <summary>The selection members filled from the fallback where this choice is silent.</summary>
  private ModelChoice OverSelection(ModelChoice fallback) => this with
  {
    Entries = Entries ?? fallback.Entries,
    Variant = Variant ?? fallback.Variant,
    Retention = Retention ?? fallback.Retention,
    Mode = Mode ?? fallback.Mode,
  };

  /// <summary>The core sampling knobs filled from the fallback where this choice is silent.
  ///     </summary>
  private ModelChoice OverCore(ModelChoice fallback) => this with
  {
    Temperature = Temperature ?? fallback.Temperature,
    MaxTokens = MaxTokens ?? fallback.MaxTokens,
    TopP = TopP ?? fallback.TopP,
    TopK = TopK ?? fallback.TopK,
  };

  /// <summary>The penalty and cutoff knobs filled from the fallback where this choice is
  ///     silent.</summary>
  private ModelChoice OverPenalties(ModelChoice fallback) => this with
  {
    FrequencyPenalty = FrequencyPenalty ?? fallback.FrequencyPenalty,
    PresencePenalty = PresencePenalty ?? fallback.PresencePenalty,
    RepetitionPenalty = RepetitionPenalty ?? fallback.RepetitionPenalty,
    MinP = MinP ?? fallback.MinP,
    TopA = TopA ?? fallback.TopA,
  };

  /// <summary>The output-shape members filled from the fallback where this choice is
  ///     silent.</summary>
  private ModelChoice OverOutput(ModelChoice fallback) => this with
  {
    Effort = Effort ?? fallback.Effort,
    Seed = Seed ?? fallback.Seed,
    Verbosity = Verbosity ?? fallback.Verbosity,
    ParallelToolCalls = ParallelToolCalls ?? fallback.ParallelToolCalls,
    ProviderSettings = ProviderSettings ?? fallback.ProviderSettings,
  };

  /// <summary>Value equality over the ordered entries and every stated member: the default
  ///     record equality compares the list by reference, so two choices carrying the same
  ///     entries would compare unequal.</summary>
  /// <param name="other">The choice to compare with.</param>
  public bool Equals(ModelChoice? other)
      => other is not null && SelectionEquals(other) && SamplingEquals(other)
          && OutputEquals(other);

  /// <summary>The selection members compare equal.</summary>
  private bool SelectionEquals(ModelChoice other)
      => Variant == other.Variant && Retention == other.Retention
          && Mode == other.Mode && SameEntries(Entries, other.Entries);

  /// <summary>The sampling knobs compare equal, bit for bit on the floats.</summary>
  private bool SamplingEquals(ModelChoice other)
      => SameBit(Temperature, other.Temperature) && MaxTokens == other.MaxTokens
          && SameBit(TopP, other.TopP) && TopK == other.TopK
          && SameBit(FrequencyPenalty, other.FrequencyPenalty)
          && SameBit(PresencePenalty, other.PresencePenalty)
          && SameBit(RepetitionPenalty, other.RepetitionPenalty)
          && SameBit(MinP, other.MinP) && SameBit(TopA, other.TopA);

  /// <summary>The output-shape members compare equal.</summary>
  private bool OutputEquals(ModelChoice other)
      => Effort == other.Effort && Seed == other.Seed && Verbosity == other.Verbosity
          && ParallelToolCalls == other.ParallelToolCalls
          && string.Equals(ProviderSettings, other.ProviderSettings, StringComparison.Ordinal);

  /// <summary>The hash matching <see cref="Equals(ModelChoice)"/>.</summary>
  public override int GetHashCode()
  {
    HashCode hash = new();
    hash.Add(Variant);
    hash.Add(Retention);
    hash.Add(Mode);
    hash.Add(Effort);
    hash.Add(Temperature is { } temperature ? BitConverter.SingleToInt32Bits(temperature) : 0);
    hash.Add(MaxTokens);
    hash.Add(TopP is { } topP ? BitConverter.SingleToInt32Bits(topP) : 0);
    hash.Add(TopK);
    hash.Add(FrequencyPenalty is { } frequency ? BitConverter.SingleToInt32Bits(frequency) : 0);
    hash.Add(PresencePenalty is { } presence ? BitConverter.SingleToInt32Bits(presence) : 0);
    hash.Add(RepetitionPenalty is { } repetition ? BitConverter.SingleToInt32Bits(repetition) : 0);
    hash.Add(MinP is { } minP ? BitConverter.SingleToInt32Bits(minP) : 0);
    hash.Add(TopA is { } topA ? BitConverter.SingleToInt32Bits(topA) : 0);
    hash.Add(Seed);
    hash.Add(Verbosity);
    hash.Add(ParallelToolCalls);
    hash.Add(ProviderSettings, StringComparer.Ordinal);
    if (Entries is not null)
    {
      foreach (ModelSelectionEntry entry in Entries)
      {
        hash.Add(entry.ModelId, StringComparer.Ordinal);
        hash.Add(entry.Vendor, StringComparer.Ordinal);
      }
    }

    return hash.ToHashCode();
  }

  /// <summary>True when both entry lists state the same ordered (model, vendor) pairs, with
  ///     null equal only to null.</summary>
  private static bool SameEntries(IReadOnlyList<ModelSelectionEntry>? left,
      IReadOnlyList<ModelSelectionEntry>? right)
      => (left, right) switch
      {
        (null, null) => true,
        (null, _) or (_, null) => false,
        _ => left.Count == right.Count
            && left.Zip(right).All(pair =>
                string.Equals(pair.First.ModelId, pair.Second.ModelId, StringComparison.Ordinal)
                && string.Equals(pair.First.Vendor, pair.Second.Vendor, StringComparison.Ordinal)),
      };

  /// <summary>True when both nullable floats hold the same value bit for bit.</summary>
  private static bool SameBit(float? left, float? right)
      => left.HasValue == right.HasValue
          && (!left.HasValue || BitConverter.SingleToInt32Bits(left.Value)
                  == BitConverter.SingleToInt32Bits(right!.Value));
}
