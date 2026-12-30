using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The per-(provider, workspace) model choice store: one place that names the stored
///     keys, composes the full choice from them, and writes a complete choice back - skipping
///     a value already stored unchanged and clearing one the choice leaves unset.</summary>
public class PreferenceWorkspaceModelChoiceStoreTests
{
  private const string Provider = "openrouter";
  private const string Root = @"C:\work\choice-store";

  private sealed class FakePreferenceStore : IAppPreferenceStore
  {
    public Dictionary<string, string> Stored { get; } = [];
    public List<(string Key, string Value)> Writes { get; } = [];
    public List<string> Deletions { get; } = [];

    public Task<string?> GetAsync(string key, CancellationToken ct = default)
        => Task.FromResult(Stored.TryGetValue(key, out string? value) ? value : null);

    public Task<bool> SetAsync(string key, string value, CancellationToken ct = default)
    {
      Writes.Add((key, value));
      Stored[key] = value;
      return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(string key, CancellationToken ct = default)
    {
      Deletions.Add(key);
      return Task.FromResult(Stored.Remove(key));
    }
  }

  private static string ModelChoiceKey => $"model_provider_choice:{Provider}:{Root}";
  private static string LegacyKey => $"model_choice:{Provider}:{Root}";
  private static string EffortKey => $"effort_choice:{Provider}:{Root}";
  private static string SamplingKey => $"sampling_prefs:{Provider}:{Root}";
  private static string ProviderSettingsKey => $"provider_settings:{Provider}:{Root}";

  [Fact]
  public async Task ReadAsync_WithNothingStored_AnswersNull()
  {
    PreferenceWorkspaceModelChoiceStore store = new(new FakePreferenceStore());

    Result<ModelChoice?> read = await store.ReadAsync(Provider, Root,
        TestContext.Current.CancellationToken);

    Assert.True(read.IsSuccess, read.Error?.Message);
    Assert.Null(read.Value);
  }

  [Fact]
  public async Task WriteAsync_ThenReadAsync_RoundTripsTheWholeChoice()
  {
    PreferenceWorkspaceModelChoiceStore store = new(new FakePreferenceStore());
    ModelChoice choice = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a/b"), new ModelSelectionEntry("c/d", ModelVendors.Cloudflare)],
        variant: ModelVariant.Nitro,
        retention: RetentionPolicy.SafetyRetention,
        effort: ReasoningEffort.High,
        temperature: 0.2f,
        maxTokens: 2048,
        topP: 0.9f,
        topK: 40,
        seed: 7,
        verbosity: VerbosityLevel.XHigh,
        parallelToolCalls: false,
        providerSettings: /*lang=json,strict*/ "{\"a\":1}",
        mode: ModelListMode.RoundRobin).Value!;

    Result<bool> written = await store.WriteAsync(Provider, Root, choice,
        TestContext.Current.CancellationToken);
    Result<ModelChoice?> read = await store.ReadAsync(Provider, Root,
        TestContext.Current.CancellationToken);

    Assert.True(written.IsSuccess, written.Error?.Message);
    Assert.True(read.IsSuccess, read.Error?.Message);
    Assert.Equal(choice, read.Value);
  }

  [Fact]
  public async Task WriteAsync_WritesTheStoredSelectionDocumentShape()
  {
    FakePreferenceStore preferences = new();
    PreferenceWorkspaceModelChoiceStore store = new(preferences);
    ModelChoice choice = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a"), new ModelSelectionEntry("b")],
        variant: ModelVariant.Nitro,
        retention: RetentionPolicy.ZeroDataRetention).Value!;

    _ = await store.WriteAsync(Provider, Root, choice, TestContext.Current.CancellationToken);

    Assert.Equal(
        /*lang=json,strict*/ "{\"Models\":[\"a\",\"b\"],\"Variant\":\"Nitro\",\"Retention\":\"ZeroDataRetention\",\"Mode\":\"Priority\"}",
        preferences.Stored[ModelChoiceKey]);
  }

  [Fact]
  public async Task WriteAsync_WritesARoundRobinModeInTheStoredDocument()
  {
    FakePreferenceStore preferences = new();
    PreferenceWorkspaceModelChoiceStore store = new(preferences);
    ModelChoice choice = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a")],
        mode: ModelListMode.RoundRobin).Value!;

    _ = await store.WriteAsync(Provider, Root, choice, TestContext.Current.CancellationToken);

    Assert.Equal(
        /*lang=json,strict*/
        "{\"Models\":[\"a\"],\"Variant\":\"Standard\",\"Retention\":\"ZeroDataRetention\",\"Mode\":\"RoundRobin\"}",
        preferences.Stored[ModelChoiceKey]);
    Result<ModelChoice?> read = await store.ReadAsync(Provider, Root,
        TestContext.Current.CancellationToken);
    Assert.Equal(ModelListMode.RoundRobin, read.Value!.Mode);
  }

  [Fact]
  public async Task WriteAsync_SkipsAKeyAlreadyStoredUnchanged()
  {
    FakePreferenceStore preferences = new();
    PreferenceWorkspaceModelChoiceStore store = new(preferences);
    ModelChoice choice = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a")],
        variant: ModelVariant.Nitro,
        retention: RetentionPolicy.ZeroDataRetention,
        effort: ReasoningEffort.High).Value!;
    _ = await store.WriteAsync(Provider, Root, choice, TestContext.Current.CancellationToken);
    preferences.Writes.Clear();

    _ = await store.WriteAsync(Provider, Root, choice, TestContext.Current.CancellationToken);

    Assert.Empty(preferences.Writes);
  }

  [Fact]
  public async Task WriteAsync_WithNoKnobs_DeletesTheSamplingKey()
  {
    FakePreferenceStore preferences = new();
    preferences.Stored[SamplingKey] = /*lang=json,strict*/ "{\"temperature\":\"0.3\"}";
    PreferenceWorkspaceModelChoiceStore store = new(preferences);
    ModelChoice choice = ModelChoice.Create(entries: [new ModelSelectionEntry("a")]).Value!;

    _ = await store.WriteAsync(Provider, Root, choice, TestContext.Current.CancellationToken);

    Assert.Contains(SamplingKey, preferences.Deletions);
    Assert.False(preferences.Stored.ContainsKey(SamplingKey));
  }

  [Fact]
  public async Task WriteAsync_WithARefusedSelection_WritesNothing()
  {
    FakePreferenceStore preferences = new();
    PreferenceWorkspaceModelChoiceStore store = new(preferences);
    ModelChoice duplicate = new()
    {
      Entries = [new ModelSelectionEntry("a"), new ModelSelectionEntry("a")],
    };

    Result<bool> written = await store.WriteAsync(Provider, Root, duplicate,
        TestContext.Current.CancellationToken);

    Assert.False(written.IsSuccess);
    Assert.Empty(preferences.Writes);
  }

  [Fact]
  public async Task ReadAsync_ReadsTheLegacyKeyAsAFallback()
  {
    FakePreferenceStore preferences = new();
    preferences.Stored[LegacyKey] = "anthropic/claude";
    PreferenceWorkspaceModelChoiceStore store = new(preferences);

    Result<ModelChoice?> read = await store.ReadAsync(Provider, Root,
        TestContext.Current.CancellationToken);

    Assert.True(read.IsSuccess, read.Error?.Message);
    Assert.NotNull(read.Value);
    Assert.Equal(["anthropic/claude"], read.Value.Entries!.Select(entry => entry.ModelId));
    Assert.Null(read.Value.Variant);
  }

  [Fact]
  public async Task ReadAsync_ReadsTheKnobTextsBackIntoTypedKnobs()
  {
    FakePreferenceStore preferences = new();
    preferences.Stored[SamplingKey] =
                             /*lang=json,strict*/
                             "{\"temperature\":\"0.3\",\"topP\":\"0.9\",\"seed\":\"7\",\"verbosity\":\"xhigh\",\"parallelToolCalls\":\"false\"}";
    PreferenceWorkspaceModelChoiceStore store = new(preferences);

    Result<ModelChoice?> read = await store.ReadAsync(Provider, Root,
        TestContext.Current.CancellationToken);

    Assert.True(read.IsSuccess, read.Error?.Message);
    Assert.NotNull(read.Value);
    Assert.Equal(0.3f, read.Value.Temperature);
    Assert.Equal(0.9f, read.Value.TopP);
    Assert.Equal(7, read.Value.Seed);
    Assert.Equal(VerbosityLevel.XHigh, read.Value.Verbosity);
    Assert.False(read.Value.ParallelToolCalls);
  }

  [Fact]
  public async Task WriteAsync_StoresTheEffortAndClearsItWhenUnset()
  {
    FakePreferenceStore preferences = new();
    PreferenceWorkspaceModelChoiceStore store = new(preferences);
    ModelChoice withEffort = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a")], effort: ReasoningEffort.High).Value!;

    _ = await store.WriteAsync(Provider, Root, withEffort, TestContext.Current.CancellationToken);
    Assert.Equal("High", preferences.Stored[EffortKey]);

    ModelChoice withoutEffort = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a")]).Value!;
    _ = await store.WriteAsync(Provider, Root, withoutEffort,
        TestContext.Current.CancellationToken);

    Assert.Contains(EffortKey, preferences.Deletions);
    Assert.False(preferences.Stored.ContainsKey(EffortKey));
  }

  [Fact]
  public async Task WriteAsync_StoresTheProviderSettingsAndClearsThemWhenUnset()
  {
    FakePreferenceStore preferences = new();
    PreferenceWorkspaceModelChoiceStore store = new(preferences);
    ModelChoice withSettings = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a")], providerSettings: /*lang=json,strict*/ "{\"x\":1}").Value!;

    _ = await store.WriteAsync(Provider, Root, withSettings, TestContext.Current.CancellationToken);
    Assert.Equal(/*lang=json,strict*/ "{\"x\":1}", preferences.Stored[ProviderSettingsKey]);

    ModelChoice withoutSettings = ModelChoice.Create(
        entries: [new ModelSelectionEntry("a")]).Value!;
    _ = await store.WriteAsync(Provider, Root, withoutSettings,
        TestContext.Current.CancellationToken);

    Assert.False(preferences.Stored.ContainsKey(ProviderSettingsKey));
  }
}
