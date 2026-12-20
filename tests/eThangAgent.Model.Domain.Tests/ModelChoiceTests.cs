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
  public void ApplyTo_SetsOnlyTheMembersTheChoiceStates()
  {
    SessionModelPreferences target = new()
    {
      Entries = [new ModelSelectionEntry("old/model")],
      ModelVariant = ModelVariant.Nitro,
      Retention = RetentionPolicy.SafetyRetention,
      ReasoningEffort = ReasoningEffort.High,
      Temperature = 0.4f,
    };
    ModelChoice choice = Ok(ModelChoice.Create(entries: [new ModelSelectionEntry("new/model")]));

    choice.ApplyTo(target);

    Assert.Equal(["new/model"], target.ModelIds);
    Assert.Equal(ModelVariant.Nitro, target.ModelVariant);
    Assert.Equal(RetentionPolicy.SafetyRetention, target.Retention);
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
  public void Equals_ComparesTheEntriesByValue()
  {
    ModelChoice left = Ok(ModelChoice.Create(entries: [new ModelSelectionEntry("a/b")]));
    ModelChoice right = Ok(ModelChoice.Create(entries: [new ModelSelectionEntry("a/b")]));

    Assert.Equal(left, right);
    Assert.Equal(left.GetHashCode(), right.GetHashCode());
  }

  private static ModelChoice Ok(Result<ModelChoice> result)
      => result.IsSuccess
          ? result.Value
          : throw new InvalidOperationException(result.Error?.Message);
}
