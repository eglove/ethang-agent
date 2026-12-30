using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Everything one Model Settings save carries: the live
///     <see cref="SessionModelPreferences"/> (already mutated by the save), the
///     dialog's twelve knob text fields verbatim (the persisted
///     <c>sampling_prefs</c> payload — all twelve; the typed members are the
///     live-wire path, the map is the restore + prefill persistence), and the
///     serialized OpenRouter request settings
///     (null when the section is hidden or everything is default — the persisted
///     <c>provider_settings</c> payload). The shell persists the two text
///     payloads per workspace + provider; the typed values are already on the
///     session's preferences.</summary>
/// <param name="Preferences">The (already-mutated) live session preferences.</param>
/// <param name="KnobTexts">The dialog's knob text fields, trimmed, keyed by the
///     same constants as <see cref="ModelSettingsViewModel.Knobs"/>.</param>
/// <param name="ProviderSettingsJson">The serialized OpenRouter section, or null
///     when hidden or all-default.</param>
/// <param name="Model">The tri-state model choice the save carries. Null (the
///     default) means Unchanged — legacy callers that never touch the model
///     section keep the shell's model persistence untouched.</param>
internal sealed record ModelSettingsSnapshot(
  SessionModelPreferences Preferences,
  IReadOnlyDictionary<string, string> KnobTexts,
  string? ProviderSettingsJson,
  ModelSettingsViewModel.ModelChoice? Model = null);

/// <summary>One selectable row of a fixed-vocabulary setting: the display label the
///     dropdown shows and the exact text the save path persists. The unset row's
///     value is the empty string — the "unset" contract every knob shares.</summary>
internal sealed record SettingChoice(string Display, string Value)
{
  public static SettingChoice Unset { get; } = new("(default)", string.Empty);
}

/// <summary>The documented option vocabularies for the fixed-value settings, each
///     verified against OpenRouter's official documentation: the Model Domain's
///     verbosity levels (API parameters enum: low, medium, high, xhigh, max), the
///     parallel-tool-calls boolean, the data-collection policy (allow, deny),
///     and the web plugin's search engines (web-search plugin guide: native,
///     exa, firecrawl, parallel, perplexity, or unset).
///     A persisted value outside its vocabulary is preserved as a synthetic
///     "(custom)" row — never silently dropped or coerced.</summary>
internal static class SettingChoiceVocabulary
{
  public static IReadOnlyList<SettingChoice> Verbosity { get; } =
  [
    new("low", "low"),
    new("medium", "medium"),
    new("high", "high"),
    new("xhigh", "xhigh"),
    new("max", "max"),
  ];

  public static IReadOnlyList<SettingChoice> ParallelToolCalls { get; } =
  [
    new("true", "true"),
    new("false", "false"),
  ];

  public static IReadOnlyList<SettingChoice> Sort { get; } =
  [
    new("price", "price"),
    new("throughput", "throughput"),
    new("latency", "latency"),
  ];

  public static IReadOnlyList<SettingChoice> DataCollection { get; } =
  [
    new("allow", "allow"),
    new("deny", "deny"),
  ];

  public static IReadOnlyList<SettingChoice> WebSearchEngine { get; } =
  [
    new("native", "native"),
    new("exa", "exa"),
    new("firecrawl", "firecrawl"),
    new("parallel", "parallel"),
    new("perplexity", "perplexity"),
  ];

  /// <summary>The unset row followed by the documented list plus a synthetic row
  ///     when <paramref name="value"/> is a non-empty value outside it — the full
  ///     ItemsSource a dropdown needs: "(default)" selectable, documented values
  ///     selectable, and a persisted out-of-vocabulary value displayed and
  ///     preserved rather than silently dropped.</summary>
  public static IReadOnlyList<SettingChoice> WithUnset(IReadOnlyList<SettingChoice> vocabulary, string? value)
      => [SettingChoice.Unset, .. WithCustom(vocabulary, value)];

  /// <summary>The documented list plus a synthetic row when <paramref name="value"/>
  ///     is a non-empty value outside it (a persisted setting from an older build
  ///     or a future API value must survive a round-trip untouched).</summary>
  public static IReadOnlyList<SettingChoice> WithCustom(IReadOnlyList<SettingChoice> vocabulary, string? value)
  {
    string trimmed = value?.Trim() ?? string.Empty;
    if (trimmed.Length == 0 || vocabulary.Any(choice => choice.Value == trimmed))
    {
      return vocabulary;
    }

    List<SettingChoice> withCustom = [.. vocabulary, new SettingChoice($"(custom) {trimmed}", trimmed)];
    return withCustom;
  }

  /// <summary>The row matching <paramref name="value"/>, or the unset row for
  ///     null/empty text.</summary>
  public static SettingChoice RowFor(IReadOnlyList<SettingChoice> choices, string? value)
  {
    string trimmed = value?.Trim() ?? string.Empty;
    return trimmed.Length == 0
        ? SettingChoice.Unset
        : choices.FirstOrDefault(choice => choice.Value == trimmed) ?? SettingChoice.Unset;
  }
}

/// <summary>One editable sampling knob row: a stable name constant (the test and
///     AXAML key), the display label, the current text, and the editability the
///     provider dictates. The window binds <see cref="Text"/> two-way; the
///     view-model parses and range-checks on save — never per keystroke — so
///     invalid intermediate text is legal to type and blocks only the save.
///     Every text change raises <see cref="ObservableObject.PropertyChanged"/>
///     and invokes the owner's callback, so the validation-derived state
///     (<c>ValidationError</c>, <c>CanSave</c>, the Save command) re-queries on
///     each edit — window edits and programmatic setters behave identically.
///     Empty text means "unset": the live preference returns to null.</summary>
internal sealed partial class KnobEntry(string name, string label, string text, bool isEnabled, Action onTextChanged,
    IReadOnlyList<SettingChoice>? choices = null) : ObservableObject
{
  [ObservableProperty]
  public partial string Text { get; set; } = text;

  partial void OnTextChanged(string value)
  {
    onTextChanged();
    // Choices and SelectedChoice derive from Text: re-notify so the dropdown's
    // selection tracks a programmatic text write (restore path, tests) exactly
    // like a user pick.
    OnPropertyChanged(nameof(Choices));
    OnPropertyChanged(nameof(SelectedChoice));
  }

  public string Name { get; } = name;

  public string Label { get; } = label;

  /// <summary>False when this knob does not apply to the session's provider
  ///     (z.ai's seven N/A knobs): the field renders disabled/greyed and its
  ///     value never reaches the preferences.</summary>
  public bool IsEnabled { get; } = isEnabled;

  private readonly IReadOnlyList<SettingChoice>? _vocabulary = choices;

  /// <summary>Null for a free-text knob (the window renders a TextBox); the
  ///     full dropdown ItemsSource for a fixed-choice knob (the window renders a
  ///     ComboBox): the unset row, the documented vocabulary, plus a synthetic
  ///     row whenever the current text is a value outside it. Computed from Text
  ///     — the single source of truth — so a programmatic write (restore path,
  ///     tests) is reflected exactly like a user pick.</summary>
  public IReadOnlyList<SettingChoice>? Choices
      => _vocabulary is null ? null : SettingChoiceVocabulary.WithUnset(_vocabulary, Text);

  /// <summary>The selected row, derived from Text; picking a row writes Text.
  ///     Meaningful only when <see cref="Choices"/> is not null.</summary>
  public SettingChoice SelectedChoice
  {
    get => SettingChoiceVocabulary.RowFor(Choices ?? [], Text);
    set
    {
      if (_vocabulary is not null)
      {
        Text = value.Value;
      }
    }
  }
}

/// <summary>The ten OpenRouter server-tool toggles available on the responses
///     API plus the server-tool budget fields (max calls as text; stop conditions
///     in the strict <c>type=value</c> text form), projected onto the ACL's typed
///     <see cref="ServerTools"/> record at save time.</summary>
internal sealed class ServerToolsSection
{
  public bool WebSearch { get; set; }
  public bool WebFetch { get; set; }
  public bool Datetime { get; set; }
  public bool ImageGeneration { get; set; }
  public bool Shell { get; set; }
  public bool ApplyPatch { get; set; }
  public bool Fusion { get; set; }
  public bool Advisor { get; set; }
  public bool SearchModels { get; set; }
  public bool ToolSearch { get; set; }
  public string MaxToolCallsText { get; set; } = string.Empty;
  public string StopServerToolsWhenText { get; set; } = string.Empty;

  public ServerTools ToServerTools() => new(
      WebSearch: WebSearch,
      WebFetch: WebFetch,
      Datetime: Datetime,
      ImageGeneration: ImageGeneration,
      Shell: Shell,
      ApplyPatch: ApplyPatch,
      Fusion: Fusion,
      Advisor: Advisor,
      SearchModels: SearchModels,
      ToolSearch: ToolSearch,
      MaxToolCalls: ParseIntOrNull(MaxToolCallsText),
      StopServerToolsWhen: ParseStopConditions(StopServerToolsWhenText));

  /// <summary>Strict stop-condition text: comma-separated <c>type=value</c> pairs in
  ///     the ACL's five condition types. Unknown types, missing values, or
  ///     non-numeric values throw FormatException — the save validates first
  ///     (ValidateBudgetTexts) and blocks, so a throw here is programmer error.</summary>
  private static ServerToolStopCondition[]? ParseStopConditions(string text)
  {
    string trimmed = text.Trim();
    if (trimmed.Length == 0)
    {
      return null;
    }

    List<ServerToolStopCondition> conditions = [];
    foreach (string entry in trimmed.Split(',').Select(part => part.Trim()).Where(part => part.Length > 0))
    {
      Result<ServerToolStopCondition> created = CreateCondition(entry);
      if (created.Error is { } error)
      {
        throw new FormatException(error.Message);
      }

      conditions.Add(created.Value!);
    }

    return [.. conditions];
  }

  /// <summary>Parses one <c>type=value</c> entry. FormatException texts are user
  ///     facing — surfaced by ValidateBudgetTexts before a save can apply.</summary>
  private static Result<ServerToolStopCondition> CreateCondition(string entry)
  {
    string[] pieces = entry.Split('=', 2);
    string type = pieces[0].Trim();
    string? valueText = pieces.Length > 1 ? pieces[1].Trim() : null;
    object? value = type switch
    {
      ServerToolStopCondition.HasToolCall => RequireText(type, valueText),
      ServerToolStopCondition.FinishReasonIs => RequireText(type, valueText),
      ServerToolStopCondition.MaxCost => ParseDecimal(type, valueText),
      _ => ParseInt(type, valueText),
    };
    return ServerToolStopCondition.Create(type, value);
  }

  private static string RequireText(string type, string? text) => string.IsNullOrEmpty(text)
      ? throw new FormatException($"Stop condition '{type}' requires a value.")
      : text;

  private static int ParseInt(string type, string? text)
      => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
          ? value
          : throw new FormatException($"Stop condition '{type}' requires a whole number.");

  private static decimal ParseDecimal(string type, string? text)
      => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value)
          ? value
          : throw new FormatException($"Stop condition '{type}' requires a number.");

  private static int? ParseIntOrNull(string text)
  {
    string trimmed = text.Trim();
    return trimmed.Length == 0 ? null : int.Parse(trimmed, CultureInfo.InvariantCulture);
  }

  /// <summary>Validates the budget text fields without building the record: the max
  ///     calls field must be blank or a whole number; the stop conditions must parse
  ///     strictly. Returns the first fault message, or null.</summary>
  internal static string? ValidateBudgetTexts(string maxToolCallsText, string stopServerToolsWhenText)
  {
    string trimmedCalls = maxToolCallsText.Trim();
    if (trimmedCalls.Length > 0 && !int.TryParse(trimmedCalls, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
    {
      return "Max server-tool calls must be a whole number.";
    }

    string trimmedConditions = stopServerToolsWhenText.Trim();
    if (trimmedConditions.Length == 0)
    {
      return null;
    }

    foreach (string entry in trimmedConditions.Split(',').Select(part => part.Trim()).Where(part => part.Length > 0))
    {
      Result<ServerToolStopCondition> created;
      try
      {
        created = CreateCondition(entry);
      }
      catch (FormatException ex)
      {
        return ex.Message;
      }

      if (created.Error is { } error)
      {
        return error.Message;
      }
    }

    return null;
  }

  internal static ServerToolsSection From(ServerTools tools) => new()
  {
    WebSearch = tools.WebSearch,
    WebFetch = tools.WebFetch,
    Datetime = tools.Datetime,
    ImageGeneration = tools.ImageGeneration,
    Shell = tools.Shell,
    ApplyPatch = tools.ApplyPatch,
    Fusion = tools.Fusion,
    Advisor = tools.Advisor,
    SearchModels = tools.SearchModels,
    ToolSearch = tools.ToolSearch,
    MaxToolCallsText = tools.MaxToolCalls?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
    StopServerToolsWhenText = tools.StopServerToolsWhen is null
        ? string.Empty
        : string.Join(", ", tools.StopServerToolsWhen.Select(ConditionText)),
  };

  /// <summary>One condition rendered back to the strict <c>type=value</c> text form.</summary>
  private static string ConditionText(ServerToolStopCondition condition) => condition.Type switch
  {
    ServerToolStopCondition.StepCountIs => $"{condition.Type}={condition.StepCount}",
    ServerToolStopCondition.HasToolCall => $"{condition.Type}={condition.ToolName}",
    ServerToolStopCondition.MaxTokensUsed => $"{condition.Type}={condition.MaxTokens}",
    ServerToolStopCondition.MaxCost => $"{condition.Type}={condition.MaxCostInDollars}",
    ServerToolStopCondition.FinishReasonIs => $"{condition.Type}={condition.FinishReason}",
    _ => condition.Type,
  };
}

/// <summary>The OpenRouter plugin toggles (web grounding with optional engine
///     override; response healing), projected onto the ACL's typed
///     <see cref="Plugins"/> record at save time.</summary>
internal sealed class PluginsSection
{
  public bool WebGrounding { get; set; }
  public string WebGroundingEngineText { get; set; } = string.Empty;
  public bool ResponseHealing { get; set; }

  // The web plugin's search-engine override is a documented fixed vocabulary
  // (or unset for the provider default); the text property stays the source of
  // truth and the selection is a projection of it.
  public IReadOnlyList<SettingChoice> EngineChoices
      => SettingChoiceVocabulary.WithUnset(SettingChoiceVocabulary.WebSearchEngine, WebGroundingEngineText);

  public SettingChoice SelectedEngine
  {
    get => SettingChoiceVocabulary.RowFor(EngineChoices, WebGroundingEngineText);
    set => WebGroundingEngineText = value.Value;
  }

  public Plugins ToPlugins() => new(
      WebGrounding: WebGrounding,
      ResponseHealing: ResponseHealing,
      WebGroundingEngine: NullIfBlank(WebGroundingEngineText));

  private static string? NullIfBlank(string text)
  {
    string trimmed = text.Trim();
    return trimmed.Length == 0 ? null : trimmed;
  }

  internal static PluginsSection From(Plugins plugins) => new()
  {
    WebGrounding = plugins.WebGrounding,
    WebGroundingEngineText = plugins.WebGroundingEngine ?? string.Empty,
    ResponseHealing = plugins.ResponseHealing,
  };
}

/// <summary>One bindable knob row for the window: wraps a <see cref="KnobEntry"/>
///     and exposes the label the XAML binds. XAML compiled bindings need a concrete
///     x:DataType; the dictionary is surfaced as this row list in fixed display
///     order. Text writes forward to the entry, whose own change notification is
///     the single source of truth.</summary>
internal sealed class KnobRow : ObservableObject
{
  private readonly KnobEntry _entry;

  public KnobRow(KnobEntry entry)
  {
    _entry = entry;
    // Forward the entry's change notifications so a programmatic Text write
    // (tests, future code) updates the row's bound selection too.
    _entry.PropertyChanged += (_, args) => OnPropertyChanged(args.PropertyName);
  }

  public string Label => _entry.Label;

  public bool IsEnabled => _entry.IsEnabled;

  public string Text
  {
    get => _entry.Text;
    set => _entry.Text = value;
  }

  /// <summary>True when the knob is a fixed-choice field: the window renders a
  ///     ComboBox over <see cref="Choices"/> instead of the free-text TextBox.</summary>
  public bool HasChoices => _entry.Choices is not null;

  public IReadOnlyList<SettingChoice>? Choices => _entry.Choices;

  /// <summary>The selected vocabulary row (two-way bound). Writes forward to the
  ///     entry, whose own notification loop writes Text — the single source of
  ///     truth — and re-derives the selection.</summary>
  public SettingChoice SelectedChoice
  {
    get => _entry.SelectedChoice;
    set => _entry.SelectedChoice = value;
  }
}

/// <summary>One bindable server-tool toggle row for the window's checkbox list.
///     </summary>
internal sealed class ToolToggleRow
{
  public string Label { get; }

  private bool _isChecked;

  public bool IsChecked
  {
    get => _isChecked;
    set
    {
      _isChecked = value;
      _onChanged(value);
    }
  }

  private readonly Action<bool> _onChanged;

  public ToolToggleRow(string label, bool isChecked, Action<bool> onChanged)
    => (Label, _isChecked, _onChanged) = (label, isChecked, onChanged);
}

/// <summary>View-model behind the Model Settings window: the effort choice, the
///     twelve sampling knobs, and — on OpenRouter sessions only — the server-tool,
///     plugin, and budget section. Pure state and validation;
///     window mechanics and persistence belong to the caller. Constructed with
///     the session's live <see cref="SessionModelPreferences"/>, the provider id,
///     and a persistence delegate seam (tests inject a recorder; production
///     delegates into the shell's per-workspace+provider persistence). Save is
///     all-or-nothing: any invalid knob text blocks the save with a visible
///     message naming the failing field, and nothing is mutated or persisted.
///     The OpenRouter section's structured fields serialize through
///     <see cref="OpenRouterRequestSettings.Serialize"/> (translation seam — the
///     wire names live only in the ACL); an all-default or hidden section saves
///     null so stale settings never linger. The Model Domain's validation ranges
///     are the single source of truth, mirrored as small private validators
///     (per the brief, <c>ModelConfig.Create</c> is not referenced for per-knob
///     validation).</summary>
/// <summary>The tri-state model choice a save carries: the user did not touch
///     the model section (unchanged - the shell's existing model persistence is
///     untouched) or pinned a concrete model id.</summary>
internal enum ModelChoiceKind
{
  Unchanged,
  Pinned,
}

internal sealed partial class ModelSettingsViewModel : ObservableObject
{
  /// <summary>The model section's choice state, tri-state at save time: the user
  ///     never touched the list (Unchanged - the shell's model persistence is
  ///     untouched) or pinned a concrete pair (Pinned, carrying the model id and the
  ///     provider that should serve it).
  ///     <para>THE PAIR TRAVELS TOGETHER: a model without its routing variant is half a
  ///     decision, because the variant is what states the tradeoff the user chose it for. An
  ///     uncommitted variant travels as null (UNSET, resolved to Standard) rather than being
  ///     guessed - the same rule the model choice follows.</para></summary>
  internal sealed record ModelChoice(ModelChoiceKind Kind,
      IReadOnlyList<ModelSelectionEntry> Entries,
      ModelVariant? Variant = null,
      RetentionPolicy Retention = RetentionPolicy.ZeroDataRetention,
      ModelListMode Mode = ModelListMode.Priority)
  {
    public static readonly ModelChoice Unchanged = new(ModelChoiceKind.Unchanged, []);

    public static ModelChoice Pinned(IReadOnlyList<ModelSelectionEntry> entries,
        ModelVariant? variant = null,
        RetentionPolicy retention = RetentionPolicy.ZeroDataRetention,
        ModelListMode mode = ModelListMode.Priority)
        => new(ModelChoiceKind.Pinned, entries, variant, retention, mode);
  }
  // Knob name constants — the single vocabulary shared by tests, the AXAML keys,
  // and the snapshot's knob-text map.
  public const string KnobTemperature = "temperature";
  public const string KnobMaxTokens = "maxTokens";
  public const string KnobTopP = "topP";
  public const string KnobTopK = "topK";
  public const string KnobFrequencyPenalty = "frequencyPenalty";
  public const string KnobPresencePenalty = "presencePenalty";
  public const string KnobRepetitionPenalty = "repetitionPenalty";
  public const string KnobMinP = "minP";
  public const string KnobTopA = "topA";
  public const string KnobSeed = "seed";
  public const string KnobVerbosity = "verbosity";
  public const string KnobParallelToolCalls = "parallelToolCalls";

  /// <summary>The effort pseudo-choice meaning "no runtime effort — the model
  ///     default applies"; any other value is a ReasoningEffort enum name.</summary>
  public const string EffortDefault = "default";

  public const string EffortHigh = nameof(ReasoningEffort.High);

  private static readonly Dictionary<string, string> KnobLabels = new()
  {
    [KnobTemperature] = "Temperature (0-2)",
    [KnobMaxTokens] = "Max tokens (>= 1)",
    [KnobTopP] = "Top P (0-1)",
    [KnobTopK] = "Top K (>= 0)",
    [KnobFrequencyPenalty] = "Frequency penalty (-2 to 2)",
    [KnobPresencePenalty] = "Presence penalty (-2 to 2)",
    [KnobRepetitionPenalty] = "Repetition penalty (0-2)",
    [KnobMinP] = "Min P (0-1)",
    [KnobTopA] = "Top A (0-1)",
    [KnobSeed] = "Seed",
    [KnobVerbosity] = "Verbosity",
    [KnobParallelToolCalls] = "Parallel tool calls",
  };

  private bool _catalogLoadStarted;


  private readonly Func<string, CancellationToken, Task<Result<IReadOnlyList<ModelProviderEntry>>>>? _refreshCatalog;
  private readonly SessionModelPreferences _live;
  private readonly Action<ModelSettingsSnapshot> _persist;
  /// <summary>The embedded model section: the same searchable catalog view-model
  ///     the standalone picker used (deduped rows, auto row where offered,
  ///     stable-list selection). Null when the host supplies no catalog loader —
  ///     the section then never renders and saves always carry Unchanged.</summary>
  public ModelPickerViewModel? ModelSection { get; }

  /// <summary>Loads the catalog for the embedded model section (delegates to the
  ///     picker view-model's own load). A no-op when there is no section.</summary>
  public async Task LoadModelCatalogAsync(CancellationToken ct = default)
  {
    if (_catalogLoadStarted)
    {
      return;
    }
    _catalogLoadStarted = true;
    if (ModelSection is not null)
    {
      await ModelSection.LoadAsync();
      CapturePreselection();
    }

    if (_refreshCatalog is not null && ModelSection is not null)
    {
      // EVERY OFFERED VENDOR IS REVALIDATED, so one vendor's failure is stated for that vendor
      // and leaves the other vendor's rows as the load left them.
      foreach (string vendor in ModelSection.Vendors)
      {
        Result<IReadOnlyList<ModelProviderEntry>> refreshed;
#pragma warning disable CA1031 // A background loader fault must remain visible in the dialog.
        try
        {
          refreshed = await _refreshCatalog(vendor, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
          return; // Closing the window abandons this waiter, not the shared refresh.
        }
        catch (Exception ex)
        {
          refreshed = Result.Failure<IReadOnlyList<ModelProviderEntry>>(new DomainError(
              "CatalogUnavailable", ex.Message));
        }
#pragma warning restore CA1031
        ApplyCatalogRefresh(vendor, refreshed);
      }
    }
  }

  /// <summary>The twelve knob rows, keyed by name constant.</summary>
  public IReadOnlyDictionary<string, KnobEntry> Knobs { get; }

  public ServerToolsSection ServerTools { get; }

  public PluginsSection Plugins { get; }

  /// <summary>True when the OpenRouter-only section shows at all: OpenRouter
  ///     sessions only. The window collapses it entirely otherwise, and a save
  ///     then persists null provider settings (never stale values).</summary>
  public bool ShowOpenRouterSection => IsOpenRouter;

  private bool IsOpenRouter { get; }

  /// <summary>The chosen reasoning effort: <see cref="EffortDefault"/> or a
  ///     <see cref="ReasoningEffort"/> name. The window binds this to its effort
  ///     selector; the save path parses it back onto the preferences.</summary>
  [ObservableProperty]
  public partial string EffortChoice { get; set; }

  public IRelayCommand SaveCommand { get; }

  /// <summary>Raised after a successful save; carries the snapshot. The window
  ///     closes with it. A cancelled dialog raises nothing and writes nothing.
  ///     </summary>
  public event EventHandler<ModelSettingsSnapshot>? SettingsSaved;

  /// <summary>One choosable effort row: the model-default pseudo-choice or a
  ///     concrete <see cref="ReasoningEffort"/> level (display name from the
  ///     domain's own naming).</summary>
  internal sealed record EffortOption(string DisplayName, string Choice)
  {
    public static readonly EffortOption Default = new("Model default", EffortDefault);

    public static EffortOption For(ReasoningEffort level)
        => new(EffortLevels.DisplayName(level), level.ToString());
  }

  /// <summary>The effort choices in display order: model default first, then the
  ///     seven levels in the picker's documented order.</summary>
  public IReadOnlyList<EffortOption> EffortOptions { get; } =
  [
    EffortOption.Default,
    EffortOption.For(ReasoningEffort.Max),
    EffortOption.For(ReasoningEffort.ExtraHigh),
    EffortOption.For(ReasoningEffort.High),
    EffortOption.For(ReasoningEffort.Medium),
    EffortOption.For(ReasoningEffort.Low),
    EffortOption.For(ReasoningEffort.Minimal),
    EffortOption.For(ReasoningEffort.None),
  ];

  /// <summary>The currently selected effort row (two-way bound). Mirrors
  ///     <see cref="EffortChoice"/> so the save path keeps one source of truth.
  ///     </summary>
  [ObservableProperty]
  public partial EffortOption SelectedEffortOption { get; set; }

  partial void OnSelectedEffortOptionChanged(EffortOption value) => EffortChoice = value.Choice;

  /// <summary>The summary pseudo-choice meaning "no summary request — the provider
  ///     default applies"; any other value is a
  ///     <see cref="ReasoningSummaryLevel"/> name.</summary>
  public const string SummaryDefault = "default";

  /// <summary>One choosable reasoning-summary row: the provider-default
  ///     pseudo-choice or a concrete <see cref="ReasoningSummaryLevel"/>.</summary>
  internal sealed record SummaryOption(string DisplayName, string Choice)
  {
    public static readonly SummaryOption Default = new("Provider default", SummaryDefault);

    public static SummaryOption For(ReasoningSummaryLevel level)
        => new(level.ToString(), level.ToString());
  }

  /// <summary>The summary choices in display order: provider default first, then
  ///     the three levels OpenRouter accepts on reasoning.summary. This is the
  ///     DISPLAY channel's knob — it changes what streams to the transcript and
  ///     never what enters the request's input array.</summary>
  public IReadOnlyList<SummaryOption> SummaryOptions { get; } =
  [
    SummaryOption.Default,
    SummaryOption.For(ReasoningSummaryLevel.Auto),
    SummaryOption.For(ReasoningSummaryLevel.Concise),
    SummaryOption.For(ReasoningSummaryLevel.Detailed),
  ];

  /// <summary>The chosen reasoning summary: <see cref="SummaryDefault"/> or a
  ///     <see cref="ReasoningSummaryLevel"/> name. Persisted inside the OpenRouter
  ///     provider-settings payload, so it round-trips per workspace + provider the
  ///     way the server-tool toggles do.</summary>
  [ObservableProperty]
  public partial string SummaryChoice { get; set; }

  /// <summary>The currently selected summary row (two-way bound). Mirrors
  ///     <see cref="SummaryChoice"/> so the save path keeps one source of truth.
  ///     </summary>
  [ObservableProperty]
  public partial SummaryOption SelectedSummaryOption { get; set; }

  partial void OnSelectedSummaryOptionChanged(SummaryOption value) => SummaryChoice = value.Choice;

  /// <summary>The summary level the save carries: null for the provider default.</summary>
  private ReasoningSummaryLevel? SummaryLevel()
      => SummaryChoice == SummaryDefault ? null : Enum.Parse<ReasoningSummaryLevel>(SummaryChoice);

  /// <summary>The knob rows in fixed display order (the window's ItemsSource).
  ///     </summary>
  public IReadOnlyList<KnobRow> KnobRows { get; }

  /// <summary>The server-tool toggles in wire order (the window's ItemsSource).
  ///     </summary>
  public IReadOnlyList<ToolToggleRow> ToolToggles { get; }

  public ModelSettingsViewModel(SessionModelPreferences current, string providerName,
      Action<ModelSettingsSnapshot> persist,
      IReadOnlyDictionary<string, string>? persistedKnobTexts = null,
      ModelSectionSeams? modelSection = null)
  {
    ArgumentNullException.ThrowIfNull(current);
    ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
    ArgumentNullException.ThrowIfNull(persist);
    _refreshCatalog = modelSection?.RefreshCatalog;
    _live = current;
    _persist = persist;
    IsOpenRouter = string.Equals(providerName, ProvidersOpenRouter, StringComparison.Ordinal);
    persistedKnobTexts ??= new Dictionary<string, string>();
    string Text(string knob, string? fromPreferences) =>
        persistedKnobTexts.TryGetValue(knob, out string? persisted) ? persisted : fromPreferences ?? string.Empty;
    KnobEntry CreateEntry(string knob, string? fromPreferences, IReadOnlyList<SettingChoice>? choices = null)
    {
      string initial = Text(knob, fromPreferences);
      // The RAW documented vocabulary rides the entry; the Choices getter computes
      // the full ItemsSource (unset row + vocabulary + a synthetic custom row for
      // an out-of-vocabulary current text) from it — augmentation happens exactly
      // once, at display time, so the dropdown never shows duplicate rows.
      return new KnobEntry(knob, KnobLabels[knob], initial, isEnabled: true, OnKnobTextChanged, choices);
    }
    Knobs = new Dictionary<string, KnobEntry>
    {
      [KnobTemperature] = CreateEntry(KnobTemperature, Format(_live.Temperature)),
      [KnobMaxTokens] = CreateEntry(KnobMaxTokens, Format(_live.MaxTokens)),
      [KnobTopP] = CreateEntry(KnobTopP, Format(_live.TopP)),
      [KnobTopK] = CreateEntry(KnobTopK, Format(_live.TopK)),
      [KnobFrequencyPenalty] = CreateEntry(KnobFrequencyPenalty, Format(_live.FrequencyPenalty)),
      [KnobPresencePenalty] = CreateEntry(KnobPresencePenalty, Format(_live.PresencePenalty)),
      [KnobRepetitionPenalty] = CreateEntry(KnobRepetitionPenalty, Format(_live.RepetitionPenalty)),
      [KnobMinP] = CreateEntry(KnobMinP, Format(_live.MinP)),
      [KnobTopA] = CreateEntry(KnobTopA, Format(_live.TopA)),
      [KnobSeed] = CreateEntry(KnobSeed, Format(_live.Seed)),
      [KnobVerbosity] = CreateEntry(KnobVerbosity, Format(_live.Verbosity), SettingChoiceVocabulary.Verbosity),
      [KnobParallelToolCalls] = CreateEntry(KnobParallelToolCalls, Format(_live.ParallelToolCalls), SettingChoiceVocabulary.ParallelToolCalls),
    };
    (ServerTools, Plugins, ReasoningSummaryLevel? persistedSummary) = ParseProviderSettings(_live.ProviderSettings);
    foreach (KnobEntry entry in Knobs.Values)
    {
      entry.PropertyChanged += (_, args) =>
      {
        if (args.PropertyName == nameof(KnobEntry.Text))
        {
          OnKnobTextChanged();
        }
      };
    }

    KnobRows = [.. Knobs.Values.Select(entry => new KnobRow(entry))];
    ToolToggles =
    [
      new ToolToggleRow("Web search", ServerTools.WebSearch, value => ServerTools.WebSearch = value),
      new ToolToggleRow("Web fetch", ServerTools.WebFetch, value => ServerTools.WebFetch = value),
      new ToolToggleRow("Date and time", ServerTools.Datetime, value => ServerTools.Datetime = value),
      new ToolToggleRow("Image generation", ServerTools.ImageGeneration, value => ServerTools.ImageGeneration = value),
      new ToolToggleRow("Shell", ServerTools.Shell, value => ServerTools.Shell = value),
      new ToolToggleRow("Apply patch", ServerTools.ApplyPatch, value => ServerTools.ApplyPatch = value),
      new ToolToggleRow("Fusion retrieval", ServerTools.Fusion, value => ServerTools.Fusion = value),
      new ToolToggleRow("Advisor", ServerTools.Advisor, value => ServerTools.Advisor = value),
      new ToolToggleRow("Search models", ServerTools.SearchModels, value => ServerTools.SearchModels = value),
      new ToolToggleRow("Tool search", ServerTools.ToolSearch, value => ServerTools.ToolSearch = value),
    ];
    EffortChoice = _live.ReasoningEffort?.ToString() ?? EffortDefault;
    SelectedEffortOption = EffortOptions.FirstOrDefault(option => option.Choice == EffortChoice) ?? EffortOption.Default;
    PrefillSummary(persistedSummary);
    // The command exists before the observable property is set: setting it raises
    // the changed hook, which requeries save availability. The guard in the action
    // is load-bearing: ICommand.Execute does not consult CanExecute, and a disabled
    // button is only one of several ways this command can be invoked.
    SaveCommand = new RelayCommand(Save, () => CanSave);
    ModelSection = BuildModelSection(modelSection);
  }

  /// <summary>The embedded model + provider section, or null when the host supplied no
  ///     catalog loader (the section then never renders and saves always carry Unchanged).
  ///     Kept out of the constructor so its own complexity stays flat.</summary>
  private static ModelPickerViewModel? BuildModelSection(ModelSectionSeams? seams)
      => seams is null
          ? null
          : new ModelPickerViewModel(seams.LoadCatalog, seams.CurrentEntries ?? [], seams.CurrentVariant,
              seams.CurrentRetention, seams.LoadCheapestEvidence, seams.Vendors, seams.SessionVendor)
          {
            Mode = seams.CurrentMode,
          };

  /// <summary>Prefills the summary picker from the persisted level: the matching
  ///     row when the level is known, the provider-default row otherwise. Kept out
  ///     of the constructor so the ctor's own complexity stays flat.</summary>
  private void PrefillSummary(ReasoningSummaryLevel? persisted)
  {
    SummaryChoice = persisted?.ToString() ?? SummaryDefault;
    SelectedSummaryOption = SummaryOptions.FirstOrDefault(option => option.Choice == SummaryChoice)
        ?? SummaryOption.Default;
  }

  /// <summary>Parses the persisted provider settings for the section prefill.
  ///     Null or blank yields the all-default sections; corrupt JSON degrades to
  ///     the defaults too — prefill is best effort, and the next save overwrites
  ///     the payload (the agent-turn path is where corrupt settings are a
  ///     structured error, not here).</summary>
  private static (ServerToolsSection, PluginsSection, ReasoningSummaryLevel?) ParseProviderSettings(string? json)
  {
    if (string.IsNullOrWhiteSpace(json))
    {
      return (new ServerToolsSection(), new PluginsSection(), null);
    }

    // Named decision (CA1031): a corrupt preference must not crash the dialog.
#pragma warning disable CA1031 // Do not catch general exception types
    try
    {
      OpenRouterRequestSettings parsed = OpenRouterRequestSettings.Parse(json)!;
      return (ServerToolsSection.From(parsed.ServerTools),
          PluginsSection.From(parsed.Plugins), parsed.ReasoningSummary);
    }
    catch
    {
      return (new ServerToolsSection(), new PluginsSection(), null);
    }
#pragma warning restore CA1031
  }

  /// <summary>The first validation problem across all knobs and the OpenRouter
  ///     budget fields, or null when clean. Computed on demand: the window shows
  ///     it after a blocked save, and the Save command requeries availability on
  ///     every knob text edit.</summary>
  public string? ValidationError => ValidateKnobs()
      ?? ServerToolsSection.ValidateBudgetTexts(ServerTools.MaxToolCallsText, ServerTools.StopServerToolsWhenText);

  /// <summary>Save is only actionable when every populated knob validates.</summary>
  public bool CanSave => ValidationError is null;

  /// <summary>Every knob text edit funnels here (entries invoke the owner's
  ///     callback): the validation-derived observables re-notify and the Save
  ///     command re-queries availability — window edits and programmatic setters
  ///     behave identically.</summary>
  private void OnKnobTextChanged()
  {
    OnPropertyChanged(nameof(ValidationError));
    OnPropertyChanged(nameof(CanSave));
    SaveCommand.NotifyCanExecuteChanged();
  }

  /// <summary>Programmatic setter mirroring two-way binding (tests): the entry's
  ///     change notification already requeries save availability.</summary>
  public void SetKnob(string knob, string text) => Knobs[knob].Text = text;

  /// <summary>Applies a catalog refresh to the embedded section without inventing a user
  ///     edit: the preselected PAIR follows the refresh only while the user has not moved off
  ///     it (issue #296), so a refresh never turns an untouched window into a Pinned save.
  ///     </summary>
  private void ApplyCatalogRefresh(string vendor, Result<IReadOnlyList<ModelProviderEntry>> refreshed)
  {
    IReadOnlyList<ModelSelectionEntry> before = ModelSection?.CurrentSelection().Entries ?? [];
    bool unchanged = SameEntries(before, _preselectedEntries);
    ModelSection?.ApplyRefresh(vendor, refreshed);
    if (unchanged)
    {
      CapturePreselection();
    }
  }

  /// <summary>Records the choice the section is showing as the one it opened on, so a save
  ///     that still has it selected carries Unchanged. Called once after the load, and again
  ///     after a catalog refresh that did not move the selection.</summary>
  private void CapturePreselection()
  {
    _preselectedEntries = ModelSection?.CurrentSelection().Entries ?? [];
    _preselectedVariant = ModelSection?.SelectedVariantOption?.Variant;
    _preselectedRetention = RetentionFromSection();
    _preselectedMode = ModelSection?.Mode ?? ModelListMode.Priority;
  }

  /// <summary>The ordered model list the section pre-selected when it loaded: the session's live
  ///     selection. A save that still shows this list carries Unchanged — the user opened the
  ///     window and changed nothing.
  ///     <para>IDENTITY IS THE ORDERED (MODEL, VENDOR) PAIRS, NOT THE ROW OBJECTS OR THE
  ///     COLLECTION. The rows are rebuilt whenever the catalog or its rates are re-resolved, so
  ///     reference equality reported "changed" for a window nobody touched; the pairs in order are
  ///     what the choice actually is, so a REORDER is a real edit and so is moving a model between
  ///     two vendors that both serve it.</para></summary>
  private IReadOnlyList<ModelSelectionEntry> _preselectedEntries = [];

  /// <summary>The routing VARIANT the section pre-selected when it loaded.
  ///     <para>THE PAIR IS THE DECISION, so "nothing changed" must mean BOTH halves are
  ///     unchanged. A user who keeps the model and switches the variant has made a real choice,
  ///     and reporting it as Unchanged would silently discard it - the same class of defect as a
  ///     status line naming a routing the request never carried.</para>
  ///     <para>It is the VARIANT, not an endpoint slug: the retired provider level committed a
  ///     specific endpoint, which is the decision the variant dropdown replaced. Null means the
  ///     session committed no variant (UNSET, resolved to Standard).</para></summary>
  private ModelVariant? _preselectedVariant;

  /// <summary>The retention policy the section showed when it loaded, for the same reason as
  ///     the variant: the choice is a set of independent facts, and 'nothing changed' has to
  ///     mean every one of them is unchanged.</summary>
  private RetentionPolicy _preselectedRetention = RetentionPolicy.ZeroDataRetention;

  /// <summary>The list mode the section showed when it loaded, compared the same way as the
  ///     variant and the retention tier.</summary>
  private ModelListMode _preselectedMode = ModelListMode.Priority;

  /// <summary>The model choice the save carries, derived from the section: no section, or no row
  ///     picked, means Unchanged; any other selected row means Pinned with its pair. Derived at
  ///     save time - the picker view-model keeps no separate dirty flag.</summary>
  private ModelChoice ModelChoiceFromSection()
  {
    if (ModelSection is not { } section || section.CurrentSelection().Entries.Count == 0)
    {
      return ModelChoice.Unchanged; // no section, or no model - the shell's state is untouched
    }

    IReadOnlyList<ModelSelectionEntry> entries = section.CurrentSelection().Entries;
    ModelVariant? variant = section.SelectedVariantOption?.Variant;
    RetentionPolicy retention = RetentionFromSection();
    ModelListMode mode = section.Mode;
    bool sameModels = SameEntries(entries, _preselectedEntries);
    bool sameVariant = variant == _preselectedVariant;
    // THE RETENTION POLICY IS PART OF THE CHOICE, not a side effect of touching the model
    // list: a user who opens the window and only moves the retention control has made a real
    // decision, and reporting it as Unchanged would discard it silently.
    bool sameRetention = retention == _preselectedRetention;
    bool sameMode = mode == _preselectedMode;
    return sameModels && sameVariant && sameRetention && sameMode
        ? ModelChoice.Unchanged // opened on this choice, still on it
        : ModelChoice.Pinned(entries, variant, retention, mode);
  }

  /// <summary>True when two ordered lists name the same (model, vendor) pairs in the same
  ///     order. The vendor is part of the comparison: the same model under two vendors is two
  ///     different choices, so a move between them is an edit rather than 'unchanged'.
  ///     </summary>
  /// <param name="left">The list being compared.</param>
  /// <param name="right">The list it is compared with.</param>
  private static bool SameEntries(IReadOnlyList<ModelSelectionEntry> left,
      IReadOnlyList<ModelSelectionEntry> right)
      => left.Count == right.Count
          && left.Zip(right).All(pair =>
              string.Equals(pair.First.ModelId, pair.Second.ModelId, StringComparison.Ordinal)
              && string.Equals(pair.First.Vendor, pair.Second.Vendor, StringComparison.Ordinal));

  /// <summary>The retention tier the section is showing, or the session's own tier when the
  ///     host supplied no section at all.</summary>
  private RetentionPolicy RetentionFromSection()
      => ModelSection?.Retention ?? _live.Retention ?? RetentionPolicy.ZeroDataRetention;
  /// <summary>The all-or-nothing save: validate every knob, then apply to the
  ///     live preferences, serialize the OpenRouter section (null when hidden or
  ///     all-default), and hand the snapshot to the persistence seam. Returns
  ///     false with a message naming the failing field when any knob is invalid —
  ///     nothing is mutated, nothing persists.</summary>
  public bool TrySave(out string? error)
  {
    error = ValidateKnobs();
    if (error is not null)
    {
      return false;
    }

    ApplyKnobsAndEffort();
    ModelChoice modelChoice = ModelChoiceFromSection();
    if (modelChoice.Kind != ModelChoiceKind.Unchanged)
    {
      // BOTH halves land on the live preferences: the resolver reads the choice from here, so
      // applying only the model would leave the turn routing on Standard while the dialog
      // reported a tradeoff the user chose. A null variant CLEARS it - the user moved to a model
      // with no variant selected, and keeping the old one would silently keep routing under a
      // tradeoff they just moved away from.
      _live.Entries = modelChoice.Entries;
      _live.ModelVariant = modelChoice.Variant;
      _live.ModelListMode = modelChoice.Mode;
    }

    // The retention tier is a KNOB, not a tri-state choice: the dialog always shows the
    // session's current tier, so a save always states it. Null (never stated) resolves to the
    // strict default here rather than being stored as an absence.
    _live.Retention = RetentionFromSection();
    string? serialized = ShowOpenRouterSection ? SerializeSectionOrNull() : null;
    _live.ProviderSettings = serialized;
    ModelSettingsSnapshot snapshot = new(_live, KnobTexts(), serialized, modelChoice);
    _persist(snapshot);
    SettingsSaved?.Invoke(this, snapshot);
    return true;
  }

  private string? SerializeSectionOrNull()
  {
    OpenRouterRequestSettings settings = new()
    {
      ServerTools = ServerTools.ToServerTools(),
      Plugins = Plugins.ToPlugins(),
      ReasoningSummary = SummaryLevel(),
    };
    string? serialized = IsAllDefault(settings) ? null : OpenRouterRequestSettings.Serialize(settings);
    return serialized;
  }

  private static bool IsAllDefault(OpenRouterRequestSettings settings)
      => settings.ServerTools == new ServerTools()
          && settings.Plugins == new Plugins()
          && settings.ReasoningSummary is null;

  private Dictionary<string, string> KnobTexts()
      => Knobs.ToDictionary(pair => pair.Key, pair => pair.Value.Text.Trim(), StringComparer.Ordinal);

  private void Save()
  {
    if (CanSave)
    {
      _ = TrySave(out _);
    }
  }

  /// <summary>Parses and applies every populated knob text plus the effort choice
  ///     onto the live preferences. Called only after validation succeeded. All
  ///     twelve knobs land on their typed preference members; the snapshot's
  ///     knob-text map persists them for the restore + window-prefill path.</summary>
  private void ApplyKnobsAndEffort()
  {
    _live.ReasoningEffort = EffortChoice == EffortDefault ? null : Enum.Parse<ReasoningEffort>(EffortChoice);
    ApplyFloat(KnobTemperature, value => _live.Temperature = value);
    ApplyInt(KnobMaxTokens, value => _live.MaxTokens = value);
    ApplyFloat(KnobTopP, value => _live.TopP = value);
    ApplyInt(KnobTopK, value => _live.TopK = value);
    ApplyFloat(KnobFrequencyPenalty, value => _live.FrequencyPenalty = value);
    ApplyFloat(KnobPresencePenalty, value => _live.PresencePenalty = value);
    ApplyFloat(KnobRepetitionPenalty, value => _live.RepetitionPenalty = value);
    ApplyFloat(KnobMinP, value => _live.MinP = value);
    ApplyFloat(KnobTopA, value => _live.TopA = value);
    ApplyInt(KnobSeed, value => _live.Seed = value);
    string verbosity = Knobs[KnobVerbosity].Text.Trim();
    _live.Verbosity = verbosity.Length == 0 ? null : Enum.Parse<VerbosityLevel>(verbosity, ignoreCase: true);
    string parallel = Knobs[KnobParallelToolCalls].Text.Trim();
    _live.ParallelToolCalls = parallel.Length == 0 ? null : bool.Parse(parallel);
  }

  private void ApplyFloat(string knob, Action<float?> assign)
  {
    string text = Knobs[knob].Text.Trim();
    assign(text.Length == 0
        ? null
        : float.Parse(text, CultureInfo.InvariantCulture));
  }

  private void ApplyInt(string knob, Action<int?> assign)
  {
    string text = Knobs[knob].Text.Trim();
    assign(text.Length == 0 ? null : int.Parse(text, CultureInfo.InvariantCulture));
  }

  /// <summary>Validates every populated knob: parse then range. Returns a message
  ///     naming the failing knob, or null when clean. Ranges mirror the Model
  ///     Domain's <c>ModelConfig.Create</c> rules exactly; unset/empty text is
  ///     always legal.</summary>
  private string? ValidateKnobs()
  {
    return ValidateSamplingKnobs()
        ?? ValidatePenaltyKnobs()
        ?? ValidateChoiceKnobs();
  }

  /// <summary>The sampling-shape knobs: temperature, the token cap, top-p, and
  ///     top-k, in the order their messages surface.</summary>
  private string? ValidateSamplingKnobs()
  {
    return ValidateFloat(KnobTemperature, 0f, 2f)
        ?? ValidateInt(KnobMaxTokens, minimum: 1)
        ?? ValidateFloat(KnobTopP, 0f, 1f)
        ?? ValidateInt(KnobTopK, minimum: 0);
  }

  /// <summary>The penalty knobs plus the two alternative-sampling knobs, in the
  ///     order their messages surface.</summary>
  private string? ValidatePenaltyKnobs()
  {
    return ValidateFloat(KnobFrequencyPenalty, -2f, 2f)
        ?? ValidateFloat(KnobPresencePenalty, -2f, 2f)
        ?? ValidateFloat(KnobRepetitionPenalty, 0f, 2f)
        ?? ValidateFloat(KnobMinP, 0f, 1f)
        ?? ValidateFloat(KnobTopA, 0f, 1f);
  }

  /// <summary>The seed and the two enumerated knobs, in the order their messages
  ///     surface.</summary>
  private string? ValidateChoiceKnobs()
  {
    return ValidateInt(KnobSeed, minimum: int.MinValue)
        ?? ValidateVerbosity()
        ?? ValidateParallelToolCalls();
  }

  private string? ValidateFloat(string knob, float minimum, float maximum)
  {
    string text = Knobs[knob].Text.Trim();
    if (text.Length == 0)
    {
      return null;
    }

    if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
    {
      return NotANumber(knob, text);
    }

    // NumberStyles.Float accepts NaN/Infinity spellings, whose every comparison is
    // false — the range check below would pass them vacuously. Reject them as the
    // not-a-number error before the range check.
    if (!float.IsFinite(value))
    {
      return NotANumber(knob, text);
    }

    string? rangeError = value < minimum || value > maximum ? OutOfRange(knob, text) : null;
    return rangeError;
  }

  private string NotANumber(string knob, string text)
      => $"'{Knobs[knob].Label}' ({knob}) is not a number: '{text}'.";

  private string NotAWholeNumber(string knob, string text)
      => $"'{Knobs[knob].Label}' ({knob}) is not a whole number: '{text}'.";

  private string OutOfRange(string knob, string text)
      => $"'{Knobs[knob].Label}' ({knob}) is out of range: '{text}'. See the field labels for each knob's accepted interval.";

  private string? ValidateInt(string knob, int minimum)
  {
    string text = Knobs[knob].Text.Trim();
    if (text.Length == 0)
    {
      return null;
    }

    if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
    {
      return NotAWholeNumber(knob, text);
    }

    string? rangeError = value < minimum ? OutOfRange(knob, text) : null;
    return rangeError;
  }

  private string? ValidateVerbosity()
  {
    string text = Knobs[KnobVerbosity].Text.Trim();
    bool unset = text.Length == 0;
    bool known = Enum.TryParse<VerbosityLevel>(text, ignoreCase: true, out _);
    return (unset, known) switch
    {
      (true, _) => null,
      (_, true) => null,
      _ => NotAVerbosity(text),
    };
  }

  private string NotAVerbosity(string text)
      => $"'{Knobs[KnobVerbosity].Label}' ({KnobVerbosity}) must be one of low/medium/high/xhigh/max: '{text}'.";

  private string? ValidateParallelToolCalls()
  {
    string text = Knobs[KnobParallelToolCalls].Text.Trim();
    bool unset = text.Length == 0;
    bool known = bool.TryParse(text, out _);
    return (unset, known) switch
    {
      (true, _) => null,
      (_, true) => null,
      _ => NotABool(text),
    };
  }

  private string NotABool(string text)
      => $"'{Knobs[KnobParallelToolCalls].Label}' ({KnobParallelToolCalls}) must be true or false: '{text}'.";

  private static string Format(float? value)
      => value?.ToString("0.0##", CultureInfo.InvariantCulture) ?? string.Empty;

  private static string Format(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

  private static string Format(bool? value) => value switch
  {
    null => string.Empty,
    true => "true",
    false => "false",
  };

  private static string Format(VerbosityLevel? value) => value switch
  {
    null => string.Empty,
    VerbosityLevel.Low => "low",
    VerbosityLevel.Medium => "medium",
    VerbosityLevel.High => "high",
    VerbosityLevel.XHigh => "xhigh",
    VerbosityLevel.Max => "max",
    _ => value.Value.ToString(),
  };

  private const string ProvidersOpenRouter = "openrouter";
}
