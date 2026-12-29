using System.ComponentModel;
using System.Globalization;
using Avalonia.Threading;
using eThangAgent.ModelDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>Turn phase for the status bar — parity with the terminal StatusLine states.</summary>
internal enum TurnPhase
{
  Ready,
  Thinking,
  Streaming,
}

/// <summary>
///     Status bar state: the model id, the reasoning effort,
///     and an animated spinner whose frame advances via <see cref="Tick"/> while a turn
///     is in flight. Tool elapsed timing lives in the transcript's tool cards
///     (<see cref="TranscriptViewModel"/>), not here. Phase may be set from any thread
///     (agent callbacks run off-UI); property-changed notifications marshal onto the UI
///     thread so bindings stay safe.
/// </summary>
internal sealed class StatusViewModel(string modelId, string effort) : INotifyPropertyChanged
{
  // Identical glyph set to the terminal spinner (Program.SpinnerFrames).
  private static readonly string[] Frames =
  [
        "\u280b", "\u2819", "\u2839", "\u2838", "\u283c",
          "\u2834", "\u2826", "\u2827", "\u2807", "\u280f",
  ];

  /// <summary>The session's running spend (issue #24): seeded from the persisted rollup
  ///     at tab open, advanced by each recorded call. Not thread-safe; every mutation runs
  ///     on the status bar's own marshaled thread.</summary>
  private readonly UsageTally _usage = new();

  private int _frame;

  /// <summary>The wire name of an ordinary agent-loop provider call. Repeated here so the bar
  ///     reads the class without the wire vocabulary travelling any further than this
  ///     reader.</summary>
  private const string MainLoopCallClass = "main_loop";

  public string ModelId
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(ModelId));
    }
  } = modelId;

  /// <summary>The routing variant committed for the session's model, or empty when none was
  ///     committed and the provider's own routing decides.
  ///     <para>THE VARIANT IS THE DECISION'S SECOND HALF, so the status line names it - as its
  ///     bare name ('Nitro', 'Floor'), because the bar is a summary and the tradeoff each name
  ///     stands for is explained once in the caption beneath the Routing dropdown. Empty renders
  ///     nothing, because Standard is the absence of a decision rather than one, and a session
  ///     that never committed a variant must not display a fabricated one.</para></summary>
  public string ServingVariant
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(ServingVariant));
    }
  } = "";

  /// <summary>The plan-mode readout ("plan · read-only"), or empty when the session is not in
  ///     plan mode. The exit control beside it is the user's only way out.</summary>
  public string PlanMode
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(PlanMode));
    }
  } = "";

  /// <summary>The retention tier in force, named for all three: what the provider may keep of
  ///     this session's prompts.
  ///     <para>EVERY TIER IS NAMED, never left silent. The strict tier is the default, so a bar
  ///     that only badged the exceptions would say nothing about the normal case; and the
  ///     loosened tier is exactly the one a user must be able to see at a glance, because it is
  ///     the one that lets a provider keep their prompts.</para></summary>
  public string ServingRetention
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(ServingRetention));
    }
  } = "";

  /// <summary>How many ordered backups the session's model list carries, as '· 2 backups'.
  ///     <para>EMPTY FOR A ONE-ENTRY LIST: a session with no failover says nothing extra, and the
  ///     bar stays as it reads today. The head is already named by
  ///     <see cref="ModelId"/>.</para></summary>
  public string BackupCountText
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(BackupCountText));
    }
  } = "";

  /// <summary>The models this session can still be served by, most preferred first: the stored
  ///     list minus every model a turn dropped. This is the list the next turn carries, while
  ///     <see cref="ModelId"/> names whichever model actually served.</summary>
  public IReadOnlyList<string> SurvivingModelIds
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(SurvivingModelIds));
    }
  } = [];

  /// <summary>The session's current reasoning effort as a display string — "Model default"
  ///     when no level is set. Updated by the effort picker and the shell's restore-on-open
  ///     (callers own the display-name vocabulary, <see cref="EffortLevels"/>).</summary>
  public string Effort
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(Effort));
    }
  } = effort;

  public TurnPhase Phase
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      RaiseAll();
    }
  } = TurnPhase.Ready;

  /// <summary>The workspace's current git branch ("feature/demo"), or "" when
  ///     the workspace is not a git repository. Fed by the session's
  ///     <see cref="GitBranchWatcher"/> (event-driven on .git/HEAD changes).</summary>
  public string Branch
  {
    get;
    set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(Branch));
    }
  } = "";

  /// <summary>Current spinner frame; empty whenever the turn phase is Ready.</summary>
  public string Spinner => Phase == TurnPhase.Ready ? "" : Frames[_frame];

  /// <summary>CTX statusline text, e.g. "CTX 148.2K/1M, 15%". "" until the first
  ///     context update; unknown window shows session totals only. A provider-reported
  ///     prompt-cache hit adds ", cache 82%", covering the whole session; a provider
  ///     that reports no cache count renders exactly the plain line.</summary>
  public string ContextDisplay
  {
    get;
    private set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(ContextDisplay));
    }
  } = "";

  /// <summary>The session's cumulative spend (issue #24), e.g. "$0.0123". "" until the
  ///     session has recorded a call; a session whose rows could not be priced shows its
  ///     token total instead ("12.3K tok"), because a cost of zero would be a lie about
  ///     spend nobody measured (B13).</summary>
  public string CostDisplay
  {
    get;
    private set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(CostDisplay));
    }
  } = "";

  /// <summary>Hover text for the cost segment: what the number covers and what it does
  ///     not, so a partial cost is never read as the whole bill.</summary>
  public string CostBreakdownText
  {
    get;
    private set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(CostBreakdownText));
    }
  } = "";

  /// <summary>Seeds the accumulator from the persisted rollup at tab open, so a resumed or
  ///     reopened session starts from its real history instead of from zero. Must run
  ///     before the first turn's events arrive.</summary>
  public void SeedUsage(UsageTotal totals)
  {
    ArgumentNullException.ThrowIfNull(totals);
    _usage.Seed(totals);
    RenderUsage();
  }

  /// <summary>Adds one recorded provider call (a `usage` event, or an in-process
  ///     callback). Event-driven by design: the ledger row is written in the host process,
  ///     so polling for it would be the only alternative.
  ///     <para>A main-loop row whose provider named a serving model ALSO sets
  ///     <see cref="ModelId"/>: on an ordered model list the provider may answer on a backup, so
  ///     the row is the only statement of which entry ran. A row that names no serving model
  ///     leaves the name alone.</para>
  ///     <para>THE VENDOR TRAVELS WITH THE NAME, through the same callback the shell hands the
  ///     session: a bar that moved to another model while keeping the previous model's vendor
  ///     would name a pairing that served nothing.</para></summary>
  public void AddUsage(UsageRow row)
  {
    ArgumentNullException.ThrowIfNull(row);
    _usage.Add(row);
    UsageRecorded?.Invoke(row);
    RenderUsage();
    if (row.ServedModelId is { Length: > 0 } served
        && string.Equals(row.CallClass, MainLoopCallClass, StringComparison.Ordinal))
    {
      ModelId = served;
    }
  }

  /// <summary>Raised for every call added to this statusline's tally, whether it was this
  ///     session's own call or a background agent's rolled-up one.
  ///     <para>THE SHELL SUBSCRIBES A BACKGROUND AGENT'S STATUSLINE TO THE REQUESTING CELL'S,
  ///     so a background agent's own background agents reach the visible cell through the same
  ///     event, each row carried up once per level.</para></summary>
  public event Action<UsageRow>? UsageRecorded;

  /// <summary>Whether this statusline's spend includes at least one background agent, so the
  ///     hover breakdown says what the number covers.</summary>
  private bool _includesBackground;

  /// <summary>Notes that this statusline's spend includes a background agent. Idempotent: the
  ///     breakdown states the fact once however many agents it covers.</summary>
  public void NoteBackgroundAgent()
  {
    if (_includesBackground)
    {
      return;
    }

    _includesBackground = true;
    RenderUsage();
  }

  /// <summary>Adds one background agent's call to this statusline's tally.
  ///     <para>IT NEVER MOVES <see cref="ModelId"/>: the background agent's model is not the
  ///     model this session is served by, and a bar that renamed itself to the background
  ///     agent's model would claim a serving model that never served this conversation.</para>
  ///     </summary>
  /// <param name="row">The call the background agent recorded.</param>
  public void AddBackgroundUsage(UsageRow row)
  {
    ArgumentNullException.ThrowIfNull(row);
    _usage.Add(row);
    UsageRecorded?.Invoke(row);
    RenderUsage();
  }

  /// <summary>Re-renders both cost strings from the accumulator.</summary>
  private void RenderUsage()
  {
    UsageTotal totals = _usage.Totals;
    if (totals.Calls == 0)
    {
      CostDisplay = "";
      CostBreakdownText = "";
      return;
    }

    // A priced session shows money; an unpriced one shows the tokens it did measure. The
    // two are never mixed into one number, because a partial cost presented as the total
    // is exactly the overstatement/understatement the ledger's null rules exist to avoid.
    string estimatePrefix = totals.EstimatedCalls > 0 || totals.UnpricedCalls > 0 ? "~" : "";
    CostDisplay = totals.Cost is { } cost
        ? estimatePrefix + FormatCost(cost)
        : $"{FormatTokens((int)Math.Min(totals.TotalTokens, int.MaxValue))} tok";
    string unpriced = totals.UnpricedCalls > 0
        ? $" · {totals.UnpricedCalls} unpriced call(s) not included"
        : "";
    string estimates = totals.EstimatedCalls > 0
        ? $" · {totals.EstimatedCalls} estimated call(s)"
        : "";
    string background = _includesBackground ? " · includes background agents" : "";
    CostBreakdownText = $"{FormatTokens((int)Math.Min(totals.TotalTokens, int.MaxValue))} tokens "
        + $"({FormatTokens((int)Math.Min(totals.InputTokens, int.MaxValue))} in · "
        + $"{FormatTokens((int)Math.Min(totals.OutputTokens, int.MaxValue))} out) · "
        + $"{totals.Calls} call(s){unpriced}{estimates}{background}";
  }

  /// <summary>Formats a cost: cents and below keep four decimals so a single cheap call is
  ///     visible at all, dollars and above keep two. Invariant culture — the status line is
  ///     a readout, not a locale-formatted amount.</summary>
  private static string FormatCost(decimal cost)
      => cost < 1m
          ? $"${cost.ToString("0.0000", CultureInfo.InvariantCulture)}"
          : $"${cost.ToString("0.00", CultureInfo.InvariantCulture)}";
  /// <summary>Hover breakdown line, or "" when no breakdown estimate exists.</summary>
  public string ContextBreakdownText
  {
    get;
    private set
    {
      if (field == value)
      {
        return;
      }

      field = value;
      Raise(nameof(ContextBreakdownText));
    }
  } = "";

  /// <summary>Applies a new context snapshot (null clears the display). Any thread.</summary>
  public void SetContext(ContextSnapshot? snapshot)
  {
    if (snapshot is null)
    {
      ContextDisplay = "";
      ContextBreakdownText = "";
      return;
    }

    ContextStatus status = snapshot.Status;
    string totals = FormatTokens(status.LastInputTokens ?? (int)status.TotalInputTokens);

    // The cache segment appears ONLY when the provider reported a count: an unreported
    // count renders exactly as it did before the field existed, and a reported zero
    // renders as a real zero.
    string cache = status.CacheHitPercent is { } hit ? $", cache {hit:0}%" : "";
    ContextDisplay = status.ContextWindow is { } window
        ? $"CTX {totals}/{FormatTokens(window)}, {status.UtilizationPercent:0}%{cache}"
        : $"CTX {totals} total{cache}";

    ContextBreakdownText = snapshot.Breakdown is not { } breakdown
        ? ""
        : $"System ~{FormatTokens(breakdown.SystemPromptTokens ?? 0)} · Messages ~{FormatTokens(breakdown.MessageTokens ?? 0)} · Tools ~{FormatTokens(breakdown.ToolTokens ?? 0)}";
  }

  /// <summary>Formats token counts: raw below 1000, one-decimal K below a million,
  ///     and M above that (exactly one million renders as "1M").</summary>
  private static string FormatTokens(int tokens)
  {
    return tokens switch
    {
      >= 1_000_000 => tokens == 1_000_000 ? "1M" : $"{tokens / 1_000_000.0:0.#}M",
      >= 1000 => $"{tokens / 1000.0:0.#}K",
      _ => tokens.ToString(CultureInfo.InvariantCulture),
    };
  }

  /// <summary>Human-readable phase label: Ready / Thinking… / Streaming…</summary>
  public string PhaseLabel => Phase switch
  {
    TurnPhase.Thinking => "Thinking\u2026",
    TurnPhase.Streaming => "Streaming\u2026",
    TurnPhase.Ready => "Ready",
    _ => "Ready",
  };

  /// <summary>Advances the spinner frame. Called by an 80 ms DispatcherTimer in the
  ///     view while busy; a no-op when Ready so an idle status bar never re-renders.</summary>
  public void Tick()
  {
    if (Phase == TurnPhase.Ready)
    {
      return;
    }

    _frame = (_frame + 1) % Frames.Length;
    Raise(nameof(Spinner));
  }

  public event PropertyChangedEventHandler? PropertyChanged;

  private void RaiseAll()
  {
    Raise(nameof(Phase));
    Raise(nameof(Spinner));
    Raise(nameof(PhaseLabel));
  }

  private void Raise(string name)
  {
    PropertyChangedEventHandler? handlers = PropertyChanged;
    if (handlers is null)
    {
      return;
    }

    if (Dispatcher.UIThread.CheckAccess())
    {
      handlers(this, new PropertyChangedEventArgs(name));
    }
    else
    {
      Dispatcher.UIThread.Post(() => handlers(this, new PropertyChangedEventArgs(name)));
    }
  }
}
