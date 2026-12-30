using eThangAgent.SharedKernel;

namespace eThangAgent.ModelDomain.Tests;

/// <summary>The one model-choice contract every surface shares: the ordered model list with
///     vendors, the routing variant, the retention tier, reasoning effort, the sampling knobs,
///     and the opaque provider settings. Every member is optional because a caller states only
///     what it names - a null member is 'not stated', never 'clear' - and applying a choice
///     over a session's live preferences changes exactly the members it states.</summary>
public class ModelChoiceTests
{
  private const string InvalidChoice = "InvalidModelChoice";

  [Fact]
  public void Create_AcceptsAChoiceThatNamesOnlyAModel()
  {
    Result<ModelChoice> created = ModelChoice.Create(entries: [new ModelSelectionEntry("a/b")]);

    Assert.True(created.IsSuccess, created.Error?.Message);
    Assert.Equal(["a/b"], created.Value.Entries!.Select(entry => entry.ModelId));
    Assert.Null(created.Value.Variant);
    Assert.Null(created.Value.Retention);
    Assert.Null(created.Value.Mode);
  }

  [Fact]
  public void Create_RefusesABlankModelId()
  {
    Result<ModelChoice> created = ModelChoice.Create(entries: [new ModelSelectionEntry("  ")]);

    Assert.False(created.IsSuccess);
    Assert.Equal(InvalidChoice, created.Error.Code);
  }

  [Fact]
  public void Create_RefusesAnUnknownVendor()
  {
    Result<ModelChoice> created = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a/b", "gopher")]);

    Assert.False(created.IsSuccess);
    Assert.Equal(InvalidChoice, created.Error.Code);
    Assert.Contains("gopher", created.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Create_RefusesARepeatedEntry()
  {
    Result<ModelChoice> created = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a/b"), new ModelSelectionEntry("a/b")]);

    Assert.False(created.IsSuccess);
    Assert.Equal(InvalidChoice, created.Error.Code);
  }

  [Theory]
  [InlineData(-0.1f)]
  [InlineData(2.1f)]
  public void Create_RefusesATemperatureOutsideTheRange(float temperature)
  {
    Result<ModelChoice> created = ModelChoice.Create(temperature: temperature);

    Assert.False(created.IsSuccess);
    Assert.Equal("InvalidModel", created.Error.Code);
  }

  [Fact]
  public void Create_RefusesATopPOutsideTheRange()
  {
    Result<ModelChoice> created = ModelChoice.Create(topP: 1.5f);

    Assert.False(created.IsSuccess);
    Assert.Equal("InvalidModel", created.Error.Code);
  }
  [Fact]
  public void Create_WithNoEntries_IsAChoiceThatNamesNoModel()
  {
    ModelChoice choice = Ok(ModelChoice.Create());

    Assert.Null(choice.Entries);
    Assert.Null(choice.Mode);
    Assert.False(choice.NamesAModel);
  }

  [Fact]
  public void NamesAModel_IsTrue_OnlyWhenTheChoiceCarriesAtLeastOneEntry()
  {
    Assert.True(ModelChoice.For("a/b").NamesAModel);
    Assert.False(new ModelChoice { Entries = [] }.NamesAModel);
  }

  [Fact]
  public void Create_RefusesANonPositiveTokenBudget_ByName()
  {
    Result<ModelChoice> created = ModelChoice.Create(maxTokens: 0);

    Assert.False(created.IsSuccess);
    Assert.Equal("InvalidModel", created.Error.Code);
    Assert.Equal("MaxTokens must be positive.", created.Error.Message);
  }

  [Fact]
  public void Create_AcceptsATokenBudgetOfOne()
  {
    Result<ModelChoice> created = ModelChoice.Create(maxTokens: 1);

    Assert.True(created.IsSuccess, created.Error?.Message);
    Assert.Equal(1, created.Value.MaxTokens);
  }

  [Fact]
  public void Create_ReportsTheTemperature_WhenBothItAndTheTokenBudgetAreOutOfRange()
  {
    Result<ModelChoice> created = ModelChoice.Create(temperature: 5f, maxTokens: 0);

    Assert.False(created.IsSuccess);
    Assert.Equal("Temperature must be between 0 and 2.", created.Error.Message);
  }

  [Fact]
  public void Create_ReportsTheTokenBudget_WhenItAndASamplingKnobAreOutOfRange()
  {
    Result<ModelChoice> created = ModelChoice.Create(maxTokens: 0, topP: 5f);

    Assert.False(created.IsSuccess);
    Assert.Equal("MaxTokens must be positive.", created.Error.Message);
  }

  [Fact]
  public void ApplyTo_SetsOnlyTheMembersTheChoiceStates()
  {
    SessionModelPreferences target = new()
    {
      Entries = [new ModelSelectionEntry("old/model")],
      ModelVariant = ModelVariant.Nitro,
      Retention = RetentionPolicy.SafetyRetention,
      ModelListMode = ModelListMode.RoundRobin,
      ReasoningEffort = ReasoningEffort.High,
      Temperature = 0.4f,
    };
    ModelChoice choice = Ok(ModelChoice.Create(entries: [new ModelSelectionEntry("new/model")]));

    choice.ApplyTo(target);

    Assert.Equal(["new/model"], target.ModelIds);
    Assert.Equal(ModelVariant.Nitro, target.ModelVariant);
    Assert.Equal(RetentionPolicy.SafetyRetention, target.Retention);
    Assert.Equal(ModelListMode.RoundRobin, target.ModelListMode);
    Assert.Equal(ReasoningEffort.High, target.ReasoningEffort);
    Assert.Equal(0.4f, target.Temperature);
  }

  [Fact]
  public void ApplyTo_SetsEveryMemberTheChoiceStates()
  {
    SessionModelPreferences target = new();
    ModelChoice choice = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("a/b", ModelVendors.Cloudflare)],
        variant: ModelVariant.Cheapest,
        retention: RetentionPolicy.RetentionAndTraining,
        mode: ModelListMode.RoundRobin,
        effort: ReasoningEffort.Low,
        temperature: 0.2f,
        maxTokens: 2048,
        topP: 0.9f,
        topK: 40,
        frequencyPenalty: 0.1f,
        presencePenalty: 0.2f,
        repetitionPenalty: 1.1f,
        minP: 0.05f,
        topA: 0.8f,
        seed: 7,
        verbosity: VerbosityLevel.High,
        parallelToolCalls: false,
        providerSettings: "{}"));

    choice.ApplyTo(target);

    Assert.Equal([new ModelSelectionEntry("a/b", ModelVendors.Cloudflare)], target.Entries);
    Assert.Equal(ModelVariant.Cheapest, target.ModelVariant);
    Assert.Equal(RetentionPolicy.RetentionAndTraining, target.Retention);
    Assert.Equal(ModelListMode.RoundRobin, target.ModelListMode);
    Assert.Equal(ReasoningEffort.Low, target.ReasoningEffort);
    Assert.Equal(0.2f, target.Temperature);
    Assert.Equal(2048, target.MaxTokens);
    Assert.Equal(0.9f, target.TopP);
    Assert.Equal(40, target.TopK);
    Assert.Equal(0.1f, target.FrequencyPenalty);
    Assert.Equal(0.2f, target.PresencePenalty);
    Assert.Equal(1.1f, target.RepetitionPenalty);
    Assert.Equal(0.05f, target.MinP);
    Assert.Equal(0.8f, target.TopA);
    Assert.Equal(7, target.Seed);
    Assert.Equal(VerbosityLevel.High, target.Verbosity);
    Assert.False(target.ParallelToolCalls);
    Assert.Equal("{}", target.ProviderSettings);
  }

  [Fact]
  public void From_CapturesEveryMemberOfThePreferences()
  {
    SessionModelPreferences preferences = new()
    {
      Entries = [new ModelSelectionEntry("a/b", ModelVendors.Cloudflare)],
      ModelVariant = ModelVariant.Floor,
      Retention = RetentionPolicy.SafetyRetention,
      ModelListMode = ModelListMode.RoundRobin,
      ReasoningEffort = ReasoningEffort.Medium,
      Temperature = 0.3f,
      Seed = 11,
      Verbosity = VerbosityLevel.XHigh,
      ParallelToolCalls = true,
      ProviderSettings = /*lang=json,strict*/ "{\"a\":1}",
    };

    ModelChoice choice = ModelChoice.From(preferences);

    Assert.Equal(preferences.Entries, choice.Entries);
    Assert.Equal(ModelVariant.Floor, choice.Variant);
    Assert.Equal(RetentionPolicy.SafetyRetention, choice.Retention);
    Assert.Equal(ModelListMode.RoundRobin, choice.Mode);
    Assert.Equal(ReasoningEffort.Medium, choice.Effort);
    Assert.Equal(0.3f, choice.Temperature);
    Assert.Equal(11, choice.Seed);
    Assert.Equal(VerbosityLevel.XHigh, choice.Verbosity);
    Assert.True(choice.ParallelToolCalls);
    Assert.Equal(/*lang=json,strict*/ "{\"a\":1}", choice.ProviderSettings);
  }

  [Fact]
  public void Over_FillsEveryUnstatedMemberFromTheFallback()
  {
    ModelChoice fallback = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("stored/model")],
        variant: ModelVariant.Nitro,
        retention: RetentionPolicy.SafetyRetention,
        effort: ReasoningEffort.High,
        temperature: 0.5f));
    ModelChoice named = Ok(ModelChoice.Create(entries: [new ModelSelectionEntry("named/model")]));

    ModelChoice merged = named.Over(fallback);

    Assert.Equal(["named/model"], merged.Entries!.Select(entry => entry.ModelId));
    Assert.Equal(ModelVariant.Nitro, merged.Variant);
    Assert.Equal(RetentionPolicy.SafetyRetention, merged.Retention);
    Assert.Equal(ReasoningEffort.High, merged.Effort);
    Assert.Equal(0.5f, merged.Temperature);
  }

  [Fact]
  public void Over_KeepsWhatTheNamedChoiceStates()
  {
    ModelChoice fallback = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("stored/model")],
        variant: ModelVariant.Nitro));
    ModelChoice named = Ok(ModelChoice.Create(
        variant: ModelVariant.Cheapest));

    ModelChoice merged = named.Over(fallback);

    Assert.Equal(["stored/model"], merged.Entries!.Select(entry => entry.ModelId));
    Assert.Equal(ModelVariant.Cheapest, merged.Variant);
  }

  [Fact]
  public void For_NamesOneModelWithNoOtherMember()
  {
    ModelChoice choice = ModelChoice.For("a/b");

    Assert.Equal([new ModelSelectionEntry("a/b")], choice.Entries);
    Assert.Null(choice.Variant);
    Assert.Null(choice.Retention);
  }

  [Fact]
  public void Over_FillsTheListModeFromTheFallback()
  {
    ModelChoice fallback = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("stored/model")],
        mode: ModelListMode.RoundRobin));
    ModelChoice named = Ok(ModelChoice.Create(entries: [new ModelSelectionEntry("named/model")]));

    ModelChoice merged = named.Over(fallback);

    Assert.Equal(ModelListMode.RoundRobin, merged.Mode);
  }

  [Fact]
  public void Equals_IsFalse_WhenOnlyTheListModeDiffers()
  {
    ModelChoice priority = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("a/b")],
        mode: ModelListMode.Priority));
    ModelChoice roundRobin = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("a/b")],
        mode: ModelListMode.RoundRobin));

    Assert.NotEqual(priority, roundRobin);
  }

  [Fact]
  public void Equals_ComparesTheEntriesByValue()
  {
    ModelChoice left = Ok(ModelChoice.Create(entries: [new ModelSelectionEntry("a/b")]));
    ModelChoice right = Ok(ModelChoice.Create(entries: [new ModelSelectionEntry("a/b")]));

    Assert.Equal(left, right);
    Assert.Equal(left.GetHashCode(), right.GetHashCode());
  }

  [Fact]
  public void Over_WithNoFallback_ReturnsTheSameChoice()
  {
    ModelChoice choice = FullyStated();

    Assert.Same(choice, choice.Over(null));
  }

  [Fact]
  public void Over_FillsAnEmptyChoiceWithEveryFallbackMember()
  {
    ModelChoice fallback = FullyStated();

    ModelChoice merged = Ok(ModelChoice.Create()).Over(fallback);

    Assert.Equal(fallback, merged);
  }

  [Fact]
  public void Over_KeepsEveryMemberTheNamedChoiceStates()
  {
    ModelChoice fallback = Ok(ModelChoice.Create(
        entries: [new ModelSelectionEntry("stored/model")],
        variant: ModelVariant.Floor,
        retention: RetentionPolicy.RetentionAndTraining,
        mode: ModelListMode.Priority,
        effort: ReasoningEffort.Low,
        temperature: 0.1f,
        maxTokens: 512,
        topP: 0.5f,
        topK: 20,
        frequencyPenalty: 0.3f,
        presencePenalty: 0.4f,
        repetitionPenalty: 1.2f,
        minP: 0.02f,
        topA: 0.6f,
        seed: 3,
        verbosity: VerbosityLevel.Low,
        parallelToolCalls: false,
        providerSettings: /*lang=json,strict*/ "{\"stored\":true}"));
    ModelChoice named = FullyStated();

    ModelChoice merged = named.Over(fallback);

    Assert.Equal(named, merged);
  }

  [Fact]
  public void Equals_IsFalse_WhenAnyOneStatedMemberDiffers()
  {
    ModelChoice baseline = FullyStated();
    ModelChoice[] differing =
    [
      baseline with
      {
        Entries = [new ModelSelectionEntry("other/model", ModelVendors.Cloudflare),
          new ModelSelectionEntry("c/d")],
      },
      baseline with
      {
        Entries = [new ModelSelectionEntry("a/b"), new ModelSelectionEntry("c/d")],
      },
      baseline with
      {
        Entries = [new ModelSelectionEntry("a/b", ModelVendors.Cloudflare),
          new ModelSelectionEntry("other/model")],
      },
      baseline with { Entries = [new ModelSelectionEntry("a/b", ModelVendors.Cloudflare)] },
      baseline with { Entries = null },
      baseline with { Variant = ModelVariant.Floor },
      baseline with { Retention = RetentionPolicy.RetentionAndTraining },
      baseline with { Mode = ModelListMode.Priority },
      baseline with { Effort = ReasoningEffort.Low },
      baseline with { Temperature = 0.25f },
      baseline with { Temperature = null },
      baseline with { MaxTokens = 2048 },
      baseline with { TopP = 0.7f },
      baseline with { TopK = 20 },
      baseline with { FrequencyPenalty = 0.2f },
      baseline with { PresencePenalty = 0.3f },
      baseline with { RepetitionPenalty = 1.2f },
      baseline with { MinP = 0.04f },
      baseline with { TopA = 0.6f },
      baseline with { Seed = 8 },
      baseline with { Verbosity = VerbosityLevel.Low },
      baseline with { ParallelToolCalls = false },
      baseline with { ProviderSettings = /*lang=json,strict*/ "{\"b\":2}" },
    ];

    foreach (ModelChoice other in differing)
    {
      Assert.NotEqual(baseline, other);
    }

    ModelChoice same = FullyStated();
    Assert.True(baseline.Equals(same));
    Assert.Equal(baseline.GetHashCode(), same.GetHashCode());
    Assert.False(baseline.Equals(null));
  }

  [Fact]
  public void Equals_TreatsNullEntriesAsEqualOnlyToNull()
  {
    ModelChoice unlisted = new();
    ModelChoice listed = FullyStated();

    Assert.Equal(unlisted, new ModelChoice());
    Assert.False(unlisted.Equals(listed));
    Assert.False(listed.Equals(unlisted));
    Assert.Equal(new ModelChoice().GetHashCode(), unlisted.GetHashCode());
  }

  [Fact]
  public void Equals_ComparesTheFloatsBitForBit_SoZeroAndNegativeZeroDiffer()
  {
    ModelChoice positive = new() { Temperature = 0.0f };
    ModelChoice negative = new() { Temperature = -0.0f };

    Assert.NotEqual(positive, negative);
    Assert.Equal(new ModelChoice { Temperature = 0.2f }, new ModelChoice { Temperature = 0.2f });
  }

  [Fact]
  public void From_RefusesANullSource()
      => Assert.Throws<ArgumentNullException>(() => ModelChoice.From(null!));

  [Fact]
  public void ApplyTo_RefusesANullTarget()
      => Assert.Throws<ArgumentNullException>(() => FullyStated().ApplyTo(null!));

  [Fact]
  public void ApplyTo_WithEveryMemberUnstated_LeavesTheTargetAsItWas()
  {
    SessionModelPreferences target = new()
    {
      Entries = [new ModelSelectionEntry("old/model", ModelVendors.Cloudflare)],
      ModelVariant = ModelVariant.Nitro,
      Retention = RetentionPolicy.SafetyRetention,
      ModelListMode = ModelListMode.RoundRobin,
      ReasoningEffort = ReasoningEffort.High,
      Temperature = 0.4f,
      MaxTokens = 2048,
      TopP = 0.8f,
      TopK = 40,
      FrequencyPenalty = 0.1f,
      PresencePenalty = 0.2f,
      RepetitionPenalty = 1.1f,
      MinP = 0.05f,
      TopA = 0.7f,
      Seed = 7,
      Verbosity = VerbosityLevel.High,
      ParallelToolCalls = true,
      ProviderSettings = "{}",
    };

    Ok(ModelChoice.Create()).ApplyTo(target);

    Assert.Equal([new ModelSelectionEntry("old/model", ModelVendors.Cloudflare)], target.Entries);
    Assert.Equal(ModelVariant.Nitro, target.ModelVariant);
    Assert.Equal(RetentionPolicy.SafetyRetention, target.Retention);
    Assert.Equal(ModelListMode.RoundRobin, target.ModelListMode);
    Assert.Equal(ReasoningEffort.High, target.ReasoningEffort);
    Assert.Equal(0.4f, target.Temperature);
    Assert.Equal(2048, target.MaxTokens);
    Assert.Equal(0.8f, target.TopP);
    Assert.Equal(40, target.TopK);
    Assert.Equal(0.1f, target.FrequencyPenalty);
    Assert.Equal(0.2f, target.PresencePenalty);
    Assert.Equal(1.1f, target.RepetitionPenalty);
    Assert.Equal(0.05f, target.MinP);
    Assert.Equal(0.7f, target.TopA);
    Assert.Equal(7, target.Seed);
    Assert.Equal(VerbosityLevel.High, target.Verbosity);
    Assert.True(target.ParallelToolCalls);
    Assert.Equal("{}", target.ProviderSettings);
  }

  private static ModelChoice FullyStated()
      => Ok(ModelChoice.Create(
          entries: [new ModelSelectionEntry("a/b", ModelVendors.Cloudflare),
            new ModelSelectionEntry("c/d")],
          variant: ModelVariant.Nitro,
          retention: RetentionPolicy.SafetyRetention,
          mode: ModelListMode.RoundRobin,
          effort: ReasoningEffort.High,
          temperature: 0.3f,
          maxTokens: 1024,
          topP: 0.8f,
          topK: 40,
          frequencyPenalty: 0.15f,
          presencePenalty: 0.25f,
          repetitionPenalty: 1.15f,
          minP: 0.06f,
          topA: 0.75f,
          seed: 7,
          verbosity: VerbosityLevel.High,
          parallelToolCalls: true,
          providerSettings: /*lang=json,strict*/ "{\"a\":1}"));
  private static ModelChoice Ok(Result<ModelChoice> result)
      => result.IsSuccess
          ? result.Value
          : throw new InvalidOperationException(result.Error?.Message);
}
