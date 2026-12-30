// The raw JSON literals below are deliberately opaque: ProviderSettings is copied verbatim
// and must never be parsed outside the OpenRouter ACL.
#pragma warning disable JSON002
using eThangAgent.ModelDomain;

namespace eThangAgent.Model.Domain.Tests;

/// <summary>Every knob the overlay carries: a non-null preference replaces the resolved
///     config's value and a null preference keeps it, for the cutoffs, the penalties, the
///     output-shape knobs, the opaque provider settings, and the retention tier alike.</summary>
public class ModelPreferencesOverlayKnobTests
{
  private const string BaseProviderSettings = "{\"base\":true}";
  private const string PreferredProviderSettings = "{\"preferred\":1}";

  [Fact]
  public void Apply_ReplacesEveryKnobThePreferencesState()
  {
    ModelConfig applied = ModelPreferencesOverlay.Apply(BaseConfig(), OverriddenPreferences());

    Assert.Equal(0.2f, applied.Temperature);
    Assert.Equal(1024, applied.MaxTokens);
    Assert.Equal(0.8f, applied.TopP);
    Assert.Equal(40, applied.TopK);
    Assert.Equal(0.1f, applied.FrequencyPenalty);
    Assert.Equal(0.2f, applied.PresencePenalty);
    Assert.Equal(1.1f, applied.RepetitionPenalty);
    Assert.Equal(0.05f, applied.MinP);
    Assert.Equal(0.7f, applied.TopA);
    Assert.Equal(11, applied.Seed);
    Assert.Equal(VerbosityLevel.Low, applied.Verbosity);
    Assert.False(applied.ParallelToolCalls);
    Assert.Equal(PreferredProviderSettings, applied.ProviderSettings);
    Assert.Equal(RetentionPolicy.SafetyRetention, applied.Retention);
  }

  [Fact]
  public void Apply_KeepsEveryKnobThePreferencesLeaveNull()
  {
    ModelConfig config = BaseConfig();

    ModelConfig applied = ModelPreferencesOverlay.Apply(config, new SessionModelPreferences());

    Assert.Equal(config, applied);
  }

  [Fact]
  public void Apply_WithNoPreferences_ReturnsTheConfigItself()
  {
    ModelConfig config = BaseConfig();

    Assert.Same(config, ModelPreferencesOverlay.Apply(config, null));
  }

  [Fact]
  public void Apply_RefusesANullConfig()
      => Assert.Throws<ArgumentNullException>(() => ModelPreferencesOverlay.Apply(null!, null));

  private static ModelConfig BaseConfig()
      => ModelConfig.Create("alpha/model", 512, 0.5f, 8192,
          topP: 0.9f, topK: 20, frequencyPenalty: 0.3f, presencePenalty: 0.4f,
          repetitionPenalty: 1.2f, minP: 0.02f, topA: 0.6f, seed: 7,
          verbosity: VerbosityLevel.High, parallelToolCalls: true,
          providerSettings: BaseProviderSettings,
          retention: RetentionPolicy.ZeroDataRetention).Value!;

  private static SessionModelPreferences OverriddenPreferences() => new()
  {
    Temperature = 0.2f,
    MaxTokens = 1024,
    TopP = 0.8f,
    TopK = 40,
    FrequencyPenalty = 0.1f,
    PresencePenalty = 0.2f,
    RepetitionPenalty = 1.1f,
    MinP = 0.05f,
    TopA = 0.7f,
    Seed = 11,
    Verbosity = VerbosityLevel.Low,
    ParallelToolCalls = false,
    ProviderSettings = PreferredProviderSettings,
    Retention = RetentionPolicy.SafetyRetention,
  };
}

#pragma warning restore JSON002
