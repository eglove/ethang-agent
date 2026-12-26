using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL;

/// <summary>The ACL adapter (task 18): implements the Tool Domain's
///     <see cref="IComputerAccess"/> over the supervised broker process. Commands
///     translate to broker methods (list_applications, list_windows, capture_app,
///     click, scroll, drag, type_text, press_key, hold_key, element_focus,
///     element_set_value, element_perform_action, element_select_text, element_press,
///     paste, stop_computer_control); the controller lease is taken lazily on the
///     first call that needs one and released by <see cref="ComputerCommand.Stop"/>.
///     Element targets resolve fail-closed through the <see cref="ObservationLedger"/>
///     (ELEMENT_UNAVAILABLE when the index is absent from the latest observation,
///     STALE_STATE when the window changed since the model last looked); coordinate
///     targets resolve through the <see cref="FrameRegistry"/> against the newest
///     delivered frame (STALE_STATE on any miss) and travel to the broker as resolved
///     global screen points. The CancellationToken flows into the pipe client.</summary>
public sealed class BrokerComputerAccess(BrokerSupervisor supervisor, IVisionAccess vision, bool ownsSupervisor = false,
    IChangeNarrator? narrator = null) : IComputerAccess, IAsyncDisposable
{
  private readonly BrokerSupervisor _supervisor = supervisor ?? throw new ArgumentNullException(nameof(supervisor));
  private readonly IVisionAccess _vision = vision ?? throw new ArgumentNullException(nameof(vision));
  private readonly IChangeNarrator? _narrator = narrator;
  private readonly ObservationLedger _ledger = new();
  private readonly Dictionary<LedgerKey, WindowWatch> _changeLogs = [];
  private readonly Dictionary<LedgerKey, CancellationTokenSource> _watchers = [];
  private readonly Lock _changeGate = new();
  private readonly FrameRegistry _frames = new();
  private readonly DeliveredSizeMemory _deliveredSizes = new();
  private readonly ObservedBoxSpaces _boxes = new();
  private readonly bool _ownsSupervisor = ownsSupervisor;

  /// <summary>The connection generation this client took the controller lease on, or null
  ///     when it holds none. A grant is valid only on the connection it was made on.</summary>
  private int? _leaseGeneration;

  /// <summary>Per-command ReturnState readers, keyed by the sealed case's runtime
  ///     type: the dispatch-table form of the flat switch chain.</summary>
  private static readonly FrozenDictionary<Type, Func<ComputerCommand, string?>> ReturnStateReaders =
    new Dictionary<Type, Func<ComputerCommand, string?>>
    {
      [typeof(ComputerCommand.Click)] = static c => ((ComputerCommand.Click)c).ReturnState,
      [typeof(ComputerCommand.Drag)] = static c => ((ComputerCommand.Drag)c).ReturnState,
      [typeof(ComputerCommand.Scroll)] = static c => ((ComputerCommand.Scroll)c).ReturnState,
      [typeof(ComputerCommand.TypeText)] = static c => ((ComputerCommand.TypeText)c).ReturnState,
      [typeof(ComputerCommand.SetValue)] = static c => ((ComputerCommand.SetValue)c).ReturnState,
      [typeof(ComputerCommand.SelectText)] = static c => ((ComputerCommand.SelectText)c).ReturnState,
      [typeof(ComputerCommand.SelectOption)] = static c => ((ComputerCommand.SelectOption)c).ReturnState,
      [typeof(ComputerCommand.Key)] = static c => ((ComputerCommand.Key)c).ReturnState,
      [typeof(ComputerCommand.KeySequence)] = static c => ((ComputerCommand.KeySequence)c).ReturnState,
      [typeof(ComputerCommand.Paste)] = static c => ((ComputerCommand.Paste)c).ReturnState,
      [typeof(ComputerCommand.PerformAction)] = static c => ((ComputerCommand.PerformAction)c).ReturnState,
    }.ToFrozenDictionary();

  /// <summary>Per-command app-reference readers, keyed by the sealed case's runtime
  ///     type: the dispatch-table form of the flat switch chain.</summary>
  private static readonly FrozenDictionary<Type, Func<ComputerCommand, ComputerAppRef?>> AppReaders =
    new Dictionary<Type, Func<ComputerCommand, ComputerAppRef?>>
    {
      [typeof(ComputerCommand.Click)] = static c => ((ComputerCommand.Click)c).App,
      [typeof(ComputerCommand.Drag)] = static c => ((ComputerCommand.Drag)c).App,
      [typeof(ComputerCommand.Scroll)] = static c => ((ComputerCommand.Scroll)c).App,
      [typeof(ComputerCommand.TypeText)] = static c => ((ComputerCommand.TypeText)c).App,
      [typeof(ComputerCommand.SetValue)] = static c => ((ComputerCommand.SetValue)c).App,
      [typeof(ComputerCommand.SelectText)] = static c => ((ComputerCommand.SelectText)c).App,
      [typeof(ComputerCommand.SelectOption)] = static c => ((ComputerCommand.SelectOption)c).App,
      [typeof(ComputerCommand.Key)] = static c => ((ComputerCommand.Key)c).App,
      [typeof(ComputerCommand.KeySequence)] = static c => ((ComputerCommand.KeySequence)c).App,
      [typeof(ComputerCommand.Paste)] = static c => ((ComputerCommand.Paste)c).App,
      [typeof(ComputerCommand.PerformAction)] = static c => ((ComputerCommand.PerformAction)c).App,
    }.ToFrozenDictionary();

  /// <summary>Per-command broker-method selectors, keyed by the sealed case's runtime
  ///     type: the dispatch-table form of the flat switch chain. The Key entry keeps
  ///     its hold/press derivation (hold_seconds &gt; 0 selects hold_key).</summary>
  private static readonly FrozenDictionary<Type, Func<ComputerCommand, string>> MethodSelectors =
    new Dictionary<Type, Func<ComputerCommand, string>>
    {
      [typeof(ComputerCommand.Click)] = static _ => "click",
      [typeof(ComputerCommand.Drag)] = static _ => "drag",
      [typeof(ComputerCommand.Scroll)] = static _ => "scroll",
      [typeof(ComputerCommand.TypeText)] = static _ => "type_text",
      [typeof(ComputerCommand.SetValue)] = static _ => "element_set_value",
      [typeof(ComputerCommand.SelectText)] = static _ => "element_select_text",
      [typeof(ComputerCommand.SelectOption)] = static _ => "element_select_option",
      [typeof(ComputerCommand.Key)] = static c => MethodForKey(((ComputerCommand.Key)c).HoldSeconds),
      [typeof(ComputerCommand.KeySequence)] = static _ => "key_sequence",
      [typeof(ComputerCommand.Paste)] = static _ => "paste",
      [typeof(ComputerCommand.PerformAction)] = static _ => "element_perform_action",
    }.ToFrozenDictionary();

  /// <summary>Per-command parameter builders, keyed by the sealed case's runtime type:
  ///     the dispatch-table form of the flat switch chain. Commands outside the input
  ///     path (never dispatched through ActionAsync) build an empty map.</summary>
  private static readonly FrozenDictionary<Type, Func<ComputerCommand, Dictionary<string, object?>>> ParameterBuilders =
    new Dictionary<Type, Func<ComputerCommand, Dictionary<string, object?>>>
    {
      [typeof(ComputerCommand.Click)] = static c => ParameterMapForClick((ComputerCommand.Click)c),
      [typeof(ComputerCommand.Drag)] = static c => ParameterMapForDrag((ComputerCommand.Drag)c),
      [typeof(ComputerCommand.Scroll)] = static c => ParameterMapForScroll((ComputerCommand.Scroll)c),
      [typeof(ComputerCommand.TypeText)] = static c => ParameterMapForTypeText((ComputerCommand.TypeText)c),
      [typeof(ComputerCommand.SetValue)] = static c => ParameterMapForSetValue((ComputerCommand.SetValue)c),
      [typeof(ComputerCommand.SelectText)] = static c => ParameterMapForSelectText((ComputerCommand.SelectText)c),
      [typeof(ComputerCommand.SelectOption)] = static c => ParameterMapForSelectOption((ComputerCommand.SelectOption)c),
      [typeof(ComputerCommand.Key)] = static c => ParameterMapForKey((ComputerCommand.Key)c),
      [typeof(ComputerCommand.KeySequence)] = static c => ParameterMapForKeySequence((ComputerCommand.KeySequence)c),
      [typeof(ComputerCommand.Paste)] = static c => ParameterMapForPaste((ComputerCommand.Paste)c),
      [typeof(ComputerCommand.PerformAction)] = static c => ParameterMapForPerformAction((ComputerCommand.PerformAction)c),
    }.ToFrozenDictionary();

  /// <inheritdoc />
  public async Task<ComputerOutcome> ExecuteAsync(ComputerCommand command, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(command);
    return command switch
    {
      ComputerCommand.ListApps => await RequestAsync("list_applications", null, ct).ConfigureAwait(false),
      ComputerCommand.ListMonitors => await ListMonitorsAsync(ct).ConfigureAwait(false),
      ComputerCommand.ListWindows list => await RequestAsync("list_windows",
          JsonSerializer.SerializeToElement(new { app_ref = AppRef(list.App) }, BrokerWire.Options), ct)
        .ConfigureAwait(false),
      ComputerCommand.Observe observe => await ObserveAsync(observe, ct).ConfigureAwait(false),
      ComputerCommand.LocateImage or ComputerCommand.ReadText => await VisionAsync(command, ct).ConfigureAwait(false),
      ComputerCommand.ReadClipboard => await ReadClipboardAsync(ct).ConfigureAwait(false),
      ComputerCommand.Stop => await StopAsync(ct).ConfigureAwait(false),
      _ => await ActionAsync(command, ct).ConfigureAwait(false),
    };
  }

  /// <summary>Performs an ordered list of actions in one call, stopping on the first failure.
  ///     Each step runs through the same dispatch a single call takes, so its targeting, lease,
  ///     and receipt are identical.</summary>
  private async Task<ComputerOutcome> SequenceAsync(ComputerCommand.Sequence sequence, CancellationToken ct)
  {
    List<string> receipts = [];
    for (int index = 0; index < sequence.Steps.Count; index++)
    {
      ComputerOutcome outcome = await ExecuteAsync(sequence.Steps[index], ct).ConfigureAwait(false);
      if (outcome is ComputerOutcome.Failure failure)
      {
        return new ComputerOutcome.Failure(failure.Code,
            $"step {index + 1} of {sequence.Steps.Count} failed: {failure.Message}");
      }

      receipts.Add(DescribeStep(sequence.Steps[index], outcome));
    }

    return new ComputerOutcome.Receipt(true, BrokerActionReceipt.Accepted, null, string.Join("\n", receipts));
  }

  /// <summary>One step's receipt line, or the step's observation text when it observed.</summary>
  private static string DescribeStep(ComputerCommand step, ComputerOutcome outcome) => outcome switch
  {
    ComputerOutcome.Receipt receipt => $"[computer] ok {MethodFor(step)} action_sent={(receipt.ActionSent ? "true" : "false")} dispatch={receipt.DispatchStatus}",
    ComputerOutcome.Observation observation => observation.TreeText,
    _ => "",
  };

  /// <summary>Dispatches the two vision commands, so the execute switch carries one arm for
  ///     both.</summary>
  private Task<ComputerOutcome> VisionAsync(ComputerCommand command, CancellationToken ct) => command switch
  {
    ComputerCommand.LocateImage locate => LocateImageAsync(locate, ct),
    ComputerCommand.ReadText read => ReadTextAsync(read, ct),
    _ => throw new InvalidOperationException("unreachable: VisionAsync is called for vision commands only."),
  };

  /// <summary>Captures the window's raster and searches it for the template: the
  ///     vision path that makes a canvas addressable. The raster is the broker's PNG,
  ///     not the downscaled delivery copy, so reported bounds are in the same pixel
  ///     space the observe header's factor converts from.</summary>
  private async Task<ComputerOutcome> LocateImageAsync(ComputerCommand.LocateImage command, CancellationToken ct)
  {
    RasterCapture capture = await CaptureRasterAsync(command.App, ct).ConfigureAwait(false);
    if (capture.Failure is not null)
    {
      return capture.Failure;
    }

    byte[] template;
    try
    {
      template = await File.ReadAllBytesAsync(command.TemplatePath, ct).ConfigureAwait(false);
    }
    catch (IOException ex)
    {
      return new ComputerOutcome.Failure(ComputerErrorCodes.InvalidApp, $"the template could not be read: {ex.Message}");
    }
    catch (UnauthorizedAccessException ex)
    {
      return new ComputerOutcome.Failure(ComputerErrorCodes.InvalidApp, $"the template could not be read: {ex.Message}");
    }

    Result<IReadOnlyList<VisionMatch>> located = _vision.Locate(capture.Png, template, command.MinScore, ct);
    return located.IsSuccess
      ? new ComputerOutcome.VisionResult(located.Value, [], capture.Width, capture.Height)
      : VisionFailure(located.Error);
  }

  /// <summary>Captures the window's raster and reads its text, optionally within one
  ///     region.</summary>
  private async Task<ComputerOutcome> ReadTextAsync(ComputerCommand.ReadText command, CancellationToken ct)
  {
    RasterCapture capture = await CaptureRasterAsync(command.App, ct).ConfigureAwait(false);
    if (capture.Failure is not null)
    {
      return capture.Failure;
    }

    Result<IReadOnlyList<VisionWord>> read = _vision.ReadText(capture.Png, command.Region, ct);
    return read.IsSuccess
      ? new ComputerOutcome.VisionResult([], read.Value, capture.Width, capture.Height)
      : VisionFailure(read.Error);
  }

  /// <summary>Maps a vision failure onto the seam's typed failure surface: the code is
  ///     carried through so the model reads the specific correction, not a generic one.
  ///     </summary>
  private static ComputerOutcome.Failure VisionFailure(DomainError error) =>
      new(error.Code, error.Message);

  /// <summary>One captured raster: the broker's PNG bytes and their pixel size, or the
  ///     typed failure that prevented the capture.</summary>
  private sealed record RasterCapture(byte[] Png, int Width, int Height, ComputerOutcome.Failure? Failure);

  /// <summary>Captures the window's raster for a vision request. A blank raster is
  ///     reported as a failure rather than searched, because there is nothing in it to
  ///     find.</summary>
  private async Task<RasterCapture> CaptureRasterAsync(ComputerAppRef app, CancellationToken ct)
  {
    ComputerOutcome outcome = await RequestAsync("capture_app",
        JsonSerializer.SerializeToElement(new { app_ref = AppRef(app), include_screenshot = true }, BrokerWire.Options), ct)
      .ConfigureAwait(false);
    if (outcome is ComputerOutcome.Failure failure)
    {
      return new RasterCapture([], 0, 0, failure);
    }

    if (outcome is not ComputerOutcome.Observation { Screenshot: { } shot } observation)
    {
      string reason = outcome is ComputerOutcome.Observation { WithheldReason: { } withheld }
        ? withheld
        : "the window's raster could not be captured for vision.";
      return new RasterCapture([], 0, 0, new ComputerOutcome.Failure(ComputerErrorCodes.Internal, reason));
    }

    byte[] png = Convert.FromBase64String(shot.Base64Data);
    return new RasterCapture(png, observation.Frame?.Width ?? 0, observation.Frame?.Height ?? 0, null);
  }

  /// <summary>list_monitors: the broker's display rows rendered as one line per display, so
  ///     the model reads a list rather than a JSON document. A reply that is not the expected
  ///     shape passes through verbatim rather than being replaced with an invented empty
  ///     list.</summary>
  private async Task<ComputerOutcome> ListMonitorsAsync(CancellationToken ct)
  {
    ComputerOutcome outcome = await RequestAsync("list_monitors", null, ct).ConfigureAwait(false);
    return outcome is ComputerOutcome.Observation observation
      ? observation with { TreeText = TreeTextRenderer.MonitorLines(observation.TreeText) }
      : outcome;
  }

  /// <summary>Observes one window, and folds in what the background watcher saw change
  ///     since the model last looked: the change summary is taken before the look is marked,
  ///     so the section describes the interval that just ended. The watcher is started on the
  ///     first observation of a window.</summary>
  private async Task<ComputerOutcome> ObserveAsync(ComputerCommand.Observe command, CancellationToken ct)
  {
    ComputerOutcome outcome = await RequestAsync("capture_app", ObserveParameters(command), ct,
        command.Region, command.DocumentText).ConfigureAwait(false);
    if (outcome is not ComputerOutcome.Observation observation)
    {
      return outcome;
    }

    LedgerKey key = LedgerKeyFor(command.App);
    string summary = TakeChangeSummary(key);
    StartWatcher(key, command.App);
    return summary.Length == 0
        ? observation
        : observation with { TreeText = observation.TreeText + "\n" + summary };
  }

  /// <summary>Reads the watcher's change summary for a window and marks the model's look, so
  ///     the next summary describes only what changed after this observation.</summary>
  private string TakeChangeSummary(LedgerKey key)
  {
    WindowChangeLog? log;
    lock (_changeGate)
    {
      log = _changeLogs.TryGetValue(key, out WindowWatch? watch) ? watch.Log : null;
    }

    if (log is null)
    {
      return "";
    }

    lock (log)
    {
      string summary = ChangeSummaryRenderer.Render(log.SinceLastLook());
      log.MarkModelLook();
      return summary;
    }
  }

  /// <summary>The changes action: what the watcher saw change since the model last looked,
  ///     without a full observe. A window nothing changed in says so.</summary>
  private Task<ComputerOutcome> ChangesAsync(ComputerCommand.Changes command, CancellationToken ct)
  {
    _ = ct;
    LedgerKey key = LedgerKeyFor(command.App);
    WindowChangeLog? log;
    lock (_changeGate)
    {
      log = _changeLogs.TryGetValue(key, out WindowWatch? watch) ? watch.Log : null;
    }

    string text = "no changes since your last look.";
    if (log is not null)
    {
      lock (log)
      {
        string summary = ChangeSummaryRenderer.Render(log.SinceLastLook());
        if (summary.Length > 0)
        {
          text = summary;
        }
      }
    }

    return Task.FromResult<ComputerOutcome>(new ComputerOutcome.Observation(text, "s-changes", [], null, null, null));
  }

  /// <summary>Starts the background sampling loop for one window, once: the first observation
  ///     of a window starts it and later observations leave it running.</summary>
  private void StartWatcher(LedgerKey key, ComputerAppRef app)
  {
    if (key.Pid == 0 || key.WindowId == 0)
    {
      return;
    }

    lock (_changeGate)
    {
      if (_watchers.ContainsKey(key))
      {
        return;
      }

      CancellationTokenSource cts = new();
      _watchers[key] = cts;
      _ = Task.Run(() => WatchLoopAsync(key, app, cts.Token), CancellationToken.None);
    }
  }

  /// <summary>The sampling loop: one capture per tick, fed to the window's change log. A
  ///     window that answers nothing for several consecutive ticks stops the loop.</summary>
  private async Task WatchLoopAsync(LedgerKey key, ComputerAppRef app, CancellationToken ct)
  {
    using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(500));
    int failures = 0;
    try
    {
      while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
      {
        if (await SampleAsync(key, app, ct).ConfigureAwait(false))
        {
          failures = 0;
        }
        else if (++failures >= 5)
        {
          return;
        }
      }
    }
    catch (OperationCanceledException)
    {
      // The watcher was stopped (stop, dispose, or session end).
    }
  }

  /// <summary>One watcher sample: the window's element tree, and a raster sample when the
  ///     gate has opened, each fed to the window's change log. Returns false when the sample
  ///     could not be taken.</summary>
  private async Task<bool> SampleAsync(LedgerKey key, ComputerAppRef app, CancellationToken ct)
  {
    WindowWatch watch = WatchFor(key, app);
    bool raster = watch.Raster.WantsSample();
    BrokerReply? reply = await SampleReplyAsync(app, raster, ct).ConfigureAwait(false);
    if (reply is null || reply.Error is not null || ObservedSurface.From(reply) is not ObservedSurface.AppWindow window)
    {
      return false;
    }

    ChangeEntry? treeChange = ObserveTree(watch, window.Capture);
    watch.Raster.Record(treeChange is not null, raster);
    Narrate(watch, treeChange, ct);
    if (raster && window.Capture.RasterSample is { } sample)
    {
      Narrate(watch, ObserveRaster(watch, sample), ct);
    }

    return true;
  }

  /// <summary>The capture request one watcher tick sends: the element tree always, and the
  ///     raster sample only when the gate asked for one. It is marked as a sample, so the
  ///     broker answers with the full table without advancing the model-facing diff
  ///     baseline or element cache. Internal so the wire shape is asserted without a
  ///     broker.</summary>
  internal static JsonElement SampleParameters(ComputerAppRef app, bool rasterSample)
  {
    ArgumentNullException.ThrowIfNull(app);
    return JsonSerializer.SerializeToElement(new
    {
      app_ref = AppRef(app),
      include_screenshot = false,
      snapshot_mode = "force_full",
      raster_sample = rasterSample,
      sample = true,
    }, BrokerWire.Options);
  }

  /// <summary>One watcher tick's reply, or null when the broker could not be reached. The
  ///     sample travels on its own broker connection, so it never queues ahead of a
  ///     model-issued action on the primary connection.</summary>
  private async Task<BrokerReply?> SampleReplyAsync(ComputerAppRef app, bool rasterSample, CancellationToken ct)
  {
    try
    {
      return await _supervisor.RequestSampleEnvelopeAsync("capture_app",
          SampleParameters(app, rasterSample), ct).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      return null;
    }
  }

  /// <summary>The watcher's state for one window, created on the first sample.</summary>
  private WindowWatch WatchFor(LedgerKey key, ComputerAppRef app)
  {
    lock (_changeGate)
    {
      if (!_changeLogs.TryGetValue(key, out WindowWatch? watch))
      {
        watch = new WindowWatch(new WindowChangeLog(), NarrationFor(app), new RasterSampleGate());
        _changeLogs[key] = watch;
      }

      return watch;
    }
  }

  /// <summary>Feeds one capture's element table to the window's change log.</summary>
  private static ChangeEntry? ObserveTree(WindowWatch watch, CaptureAppResult capture)
  {
    List<LedgerElementRef> refs = [.. capture.Elements.Select(static e =>
        new LedgerElementRef(e.Role, e.Title ?? "", e.Bounds, e.Handle))];
    lock (watch.Log)
    {
      return watch.Log.Observe(refs, DateTimeOffset.UtcNow);
    }
  }

  /// <summary>Feeds one raster sample to the window's change log.</summary>
  private static ChangeEntry? ObserveRaster(WindowWatch watch, RasterSample sample)
  {
    lock (watch.Log)
    {
      return watch.Log.ObserveRaster(sample, DateTimeOffset.UtcNow);
    }
  }

  /// <summary>Asks the window's narrator about one recorded change, when a narration seam is
  ///     wired.</summary>
  private static void Narrate(WindowWatch watch, ChangeEntry? change, CancellationToken ct)
  {
    if (change is not null && watch.Narration is not null)
    {
      _ = Task.Run(() => watch.Narration.NarrateAsync(watch.Log, change, ct), CancellationToken.None);
    }
  }

  /// <summary>The window's narrator, or null when no narration seam is wired.</summary>
  private ChangeNarration? NarrationFor(ComputerAppRef app) =>
      _narrator is null ? null : new ChangeNarration(_narrator, ChangeNarration.WindowLabel(app));

  /// <summary>One window's watcher state: the change log the samples feed, the narrator that
  ///     puts the changes it records into words, and the gate that decides when a raster
  ///     sample is worth its cost.</summary>
  private sealed record WindowWatch(WindowChangeLog Log, ChangeNarration? Narration, RasterSampleGate Raster);

  /// <summary>Stops every background watcher.</summary>
  private void StopWatchers()
  {
    lock (_changeGate)
    {
      foreach (CancellationTokenSource cts in _watchers.Values)
      {
        cts.Cancel();
        cts.Dispose();
      }

      _watchers.Clear();
    }
  }

  /// <summary>The observe wire parameters. The paging window travels ONLY when the caller
  ///     named one: a present zero reads at the broker as a page of one element and as a
  ///     paged request, which would both cut every tree to a single row and switch diffing
  ///     off for every observation. Internal so the wire shape is asserted without a
  ///     broker.</summary>
  internal static JsonElement ObserveParameters(ComputerCommand.Observe command)
  {
    ArgumentNullException.ThrowIfNull(command);
    Dictionary<string, object?> map = new()
    {
      ["app_ref"] = AppRef(command.App),
      ["include_screenshot"] = command.IncludeScreenshot,
      ["snapshot_mode"] = command.DisableDiffing ? "force_full" : "auto",
    };
    if (command.Offset > 0)
    {
      map["offset"] = command.Offset;
    }

    if (command.Limit > 0)
    {
      map["limit"] = command.Limit;
    }

    return JsonSerializer.SerializeToElement(map, BrokerWire.Options);
  }

  /// <summary>Reads the host clipboard's text and renders it as one block: the length line and
  ///     the text verbatim. The clipboard is the host's, so a copy made in any app is what this
  ///     returns, and an unreadable clipboard is the broker's typed refusal rather than an empty
  ///     string.</summary>
  private async Task<ComputerOutcome> ReadClipboardAsync(CancellationToken ct)
  {
    BrokerReply reply;
    try
    {
      reply = await _supervisor.RequestEnvelopeAsync("read_clipboard", null, ct).ConfigureAwait(false);
    }
    catch (BrokerEnvelopeException envelope)
    {
      return new ComputerOutcome.Failure(ComputerErrorCodes.HelperUnavailable, envelope.Message);
    }

    if (reply.Error is { } error)
    {
      return BrokerErrorMapper.Map(error.Code, error.Message);
    }

    if (reply.Result is not { } result || result.ValueKind != JsonValueKind.Object
        || !result.TryGetProperty("text", out JsonElement textEl) || textEl.ValueKind != JsonValueKind.String)
    {
      return new ComputerOutcome.Failure(ComputerErrorCodes.Internal, "the broker returned an unrecognized clipboard result shape.");
    }

    string text = textEl.GetString() ?? string.Empty;
    return new ComputerOutcome.Observation(
        string.Create(CultureInfo.InvariantCulture,
            $"clipboard: {text.Length} character(s)\n{(text.Length == 0 ? "(the clipboard holds no text)" : text)}"),
        "s-clipboard", [], null, null, null);
  }
  private async Task<ComputerOutcome> StopAsync(CancellationToken ct)
  {
    if (!HoldsLease)
    {
      // Nothing held: an honest no-op receipt (nothing was dispatched).
      return new ComputerOutcome.Receipt(ActionSent: false, BrokerActionReceipt.Accepted, null, null);
    }

    ComputerOutcome outcome = await RequestAsync("stop_computer_control", null, ct).ConfigureAwait(false);
    if (outcome is ComputerOutcome.Receipt)
    {
      _leaseGeneration = null;
      StopWatchers();
    }

    return outcome;
  }

  /// <summary>The input-path commands: resolve the target BEFORE any wire round trip
  ///     (a stale element, an ambiguous selector, or a dead frame never dispatches input),
  ///     take the lease, then dispatch the method with its parameters.</summary>
  private async Task<ComputerOutcome> ActionAsync(ComputerCommand command, CancellationToken ct)
  {
    if (command is ComputerCommand.Changes changes)
    {
      return await ChangesAsync(changes, ct).ConfigureAwait(false);
    }

    if (command is ComputerCommand.Sequence sequence)
    {
      return await SequenceAsync(sequence, ct).ConfigureAwait(false);
    }

    (ComputerOutcome.Failure? failure, ResolvedTarget primary, ResolvedTarget to) = ResolveTargets(command);
    if (failure is not null)
    {
      return failure;
    }

    ComputerOutcome? leaseFailure = await EnsureLeaseAsync(ct).ConfigureAwait(false);
    if (leaseFailure is not null)
    {
      return leaseFailure;
    }

    JsonElement parameters = ParametersFor(command, primary, to);
    ComputerOutcome outcome = await RequestAsync(MethodFor(command), parameters, ct).ConfigureAwait(false);

    // I9: return_state=compact|full drives a post-action re-observe so the option is
    // never silently dropped. Failures of the re-observe ride the Receipt's TreeText slot.
    if (ReturnStateOf(command) is { } returnState && returnState != "none" && outcome is ComputerOutcome.Receipt receipt)
    {
      ComputerAppRef? app = AppOf(command);
      if (app is not null)
      {
        ComputerOutcome postState = await ObserveAsync(
            new ComputerCommand.Observe(app, IncludeScreenshot: false, DisableDiffing: false), ct).ConfigureAwait(false);
        if (postState is ComputerOutcome.Observation postObservation)
        {
          outcome = receipt with { TreeText = postObservation.TreeText };
        }
      }
    }

    return outcome;
  }

  private static string? ReturnStateOf(ComputerCommand command) =>
    ReturnStateReaders.TryGetValue(command.GetType(), out Func<ComputerCommand, string?>? reader) ? reader(command) : null;

  /// <summary>Per-command primary-target readers, keyed by the sealed case's runtime type:
  ///     the dispatch-table form of the flat switch chain.</summary>
  private static readonly FrozenDictionary<Type, Func<ComputerCommand, ComputerTarget?>> TargetReaders =
    new Dictionary<Type, Func<ComputerCommand, ComputerTarget?>>
    {
      [typeof(ComputerCommand.Click)] = static c => ((ComputerCommand.Click)c).Target,
      [typeof(ComputerCommand.Scroll)] = static c => ((ComputerCommand.Scroll)c).Target,
      [typeof(ComputerCommand.SetValue)] = static c => ((ComputerCommand.SetValue)c).Target,
      [typeof(ComputerCommand.SelectText)] = static c => ((ComputerCommand.SelectText)c).Target,
      [typeof(ComputerCommand.SelectOption)] = static c => ((ComputerCommand.SelectOption)c).Target,
      [typeof(ComputerCommand.PerformAction)] = static c => ((ComputerCommand.PerformAction)c).Target,
      [typeof(ComputerCommand.Drag)] = static c => ((ComputerCommand.Drag)c).From,
      [typeof(ComputerCommand.TypeText)] = static c => ((ComputerCommand.TypeText)c).Target,
      [typeof(ComputerCommand.Paste)] = static c => ((ComputerCommand.Paste)c).Target,
    }.ToFrozenDictionary();

  private static ComputerTarget? TargetOf(ComputerCommand command) =>
    TargetReaders.TryGetValue(command.GetType(), out Func<ComputerCommand, ComputerTarget?>? reader) ? reader(command) : null;

  /// <summary>Resolves every target the command carries (drag: from AND to) in ONE pass;
  ///     the resolved targets travel to ParametersFor so an index or a coordinate resolves
  ///     exactly once (I11). Null failure means every present target resolved.</summary>
  private (ComputerOutcome.Failure? Failure, ResolvedTarget Primary, ResolvedTarget To) ResolveTargets(
      ComputerCommand command)
  {
    ComputerTarget? primary = TargetOf(command);
    ComputerTarget? to = command is ComputerCommand.Drag d ? d.To : null;

    ComputerOutcome.Failure? primaryFailure = ResolvePrimaryTarget(command, primary, out ResolvedTarget primaryResolved);
    if (primaryFailure is not null)
    {
      return (primaryFailure, ResolvedTarget.None, ResolvedTarget.None);
    }

    ComputerOutcome.Failure? toFailure = ResolveDragToTarget(command, to, out ResolvedTarget toResolved);
    return toFailure is not null
      ? (toFailure, ResolvedTarget.None, ResolvedTarget.None)
      : (null, primaryResolved, toResolved);
  }

  /// <summary>One resolved target: the element index the wire carries (either the one the
  ///     caller named or the one a selector resolved to), or the coordinate hit the frame
  ///     registry produced. Exactly one of the two is set for a present target, and neither
  ///     is set when the command carried no target.</summary>
  internal readonly record struct ResolvedTarget(int? ElementIndex, FrameCoordinateResult.Hit? Hit)
  {
    /// <summary>The absent target: a command that names no target at this slot.</summary>
    public static ResolvedTarget None => default;

    /// <summary>The element's box token exactly as an observe row renders it, or null when the
    ///     target is not an element or no observation of the window states one. It travels to
    ///     the broker so a refusal can name the coordinate a caller would fall back to: the
    ///     box is stated in the delivered raster's space, which only the observation knows.
    ///     </summary>
    internal string? Box { get; init; }
  }

  /// <summary>Resolves the primary target: the ledger validates an element index
  ///     (fail-closed ELEMENT_UNAVAILABLE/STALE_STATE) or resolves a role-and-name selector
  ///     against the latest observation, the frame registry resolves a coordinate against
  ///     the newest delivered frame. Neither present is a typed InvalidApp failure. The
  ///     resolved target travels out through <paramref name="resolved"/> so an index or a
  ///     coordinate resolves exactly once (I11).</summary>
  internal ComputerOutcome.Failure? ResolvePrimaryTarget(
      ComputerCommand command, ComputerTarget? target, out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    return target is not { } present ? null : ResolvePresentTarget(command, present, out resolved);
  }

  /// <summary>The element's box token as the latest observation of the command's window renders
  ///     it, or null when the target is not an element or no observation of that window is on
  ///     record. The token is produced by the renderer's own transform over the box space that
  ///     observation stated, so it is the same string the row carries and is usable as a
  ///     coordinate target without conversion.
  ///     <para>Null is the honest answer for a window never observed: the space is a property
  ///     of one observation, and a box computed from a fresh screen rect would be in a
  ///     different space from every row the caller has seen.</para></summary>
  /// <param name="command">The command whose window the box is stated for.</param>
  /// <param name="index">The element index within that observation.</param>
  private string? BoxFor(ComputerCommand command, int index)
  {
    LedgerKey window = LedgerKeyFor(AppOf(command));
    return _ledger.TryGetCurrentRefs(window) is not { } refs
      || !refs.TryGetValue(index, out LedgerElementRef? element)
      || _boxes.For(window) is not { } space
        ? null
        : TreeTextRenderer.BoxToken(element.Bounds, space);
  }

  /// <summary>Resolves a target the command actually carries, by the form it names: an
  ///     index, a role-and-name selector, or a coordinate.</summary>
  private ComputerOutcome.Failure? ResolvePresentTarget(ComputerCommand command, ComputerTarget target,
      out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    return target.ElementIndex is { } index
      ? ResolveElementIndex(command, index, out resolved)
      : SelectOrCoordinate(command, target, out resolved);
  }

  /// <summary>Splits the three non-index forms: a selector or a handle resolves against the
  ///     latest observation, a coordinate against the newest delivered frame.</summary>
  private ComputerOutcome.Failure? SelectOrCoordinate(ComputerCommand command, ComputerTarget target,
      out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    return target switch
    {
      _ when target.Handle is not null => ResolveElementHandle(command, target.Handle, out resolved),
      _ when target.Role is not null || target.Name is not null => ResolveElementSelector(command, target, out resolved),
      _ => ResolveCoordinateOrRefuse(target, out resolved),
    };
  }

  /// <summary>Resolves an element handle against the latest observation of the command's
  ///     window, yielding that element's CURRENT index - which is why a click by handle needs
  ///     no fresh observation even after the tree was renumbered. The broker still receives an
  ///     element index, so the wire protocol is untouched.
  ///     <para>A handle the observation does not carry is ELEMENT_UNAVAILABLE naming it: the
  ///     window may have closed, or the control may have been rebuilt with a new runtime id.
  ///     </para></summary>
  private ComputerOutcome.Failure? ResolveElementHandle(ComputerCommand command, string handle,
      out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    IReadOnlyDictionary<int, LedgerElementRef>? refs = _ledger.TryGetCurrentRefs(LedgerKeyFor(AppOf(command)));
    if (refs is null)
    {
      return new ComputerOutcome.Failure(ComputerErrorCodes.ElementUnavailable,
          "no observation of this window is on record; observe first.");
    }

    Result<int> found = ObservationLedger.ResolveHandle(refs, handle);
    if (found.IsSuccess)
    {
      resolved = new ResolvedTarget(found.Value, null) { Box = BoxFor(command, found.Value) };
      return null;
    }

    return new ComputerOutcome.Failure(found.Error.Code, found.Error.Message);
  }

  /// <summary>A target that is neither indexed nor selected is a coordinate, resolved
  ///     against the newest delivered frame; a target carrying none of the three is the
  ///     construction gate's job, so reaching that arm is a typed failure rather than a
  ///     silent no-op.</summary>
  private ComputerOutcome.Failure? ResolveCoordinateOrRefuse(ComputerTarget target, out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    return target.X is { } px && target.Y is { } py
      ? ResolveCoordinateTarget(_frames, px, py, target.Frame, out resolved, "coordinate target")
      : new ComputerOutcome.Failure(ComputerErrorCodes.InvalidApp, "target carries neither element index, selector, nor coordinates.");
  }

  /// <summary>Validates a named element index against the latest observation of the
  ///     command's window.</summary>
  private ComputerOutcome.Failure? ResolveElementIndex(ComputerCommand command, int index,
      out ResolvedTarget resolved)
  {
    LedgerIndexCheck check = _ledger.ValidateIndex(LedgerKeyFor(AppOf(command)), index);
    resolved = check.Ok ? new ResolvedTarget(index, null) { Box = BoxFor(command, index) } : ResolvedTarget.None;
    return check.Ok
      ? null
      : new ComputerOutcome.Failure(
          check.Error ?? ComputerErrorCodes.ElementUnavailable,
          check.Message ?? "element target does not resolve; observe first.");
  }

  /// <summary>Resolves a role-and-name selector against the latest observation of the
  ///     command's window. The broker still receives an element index, so the wire protocol
  ///     is untouched; the zero-match and ambiguous outcomes are typed here, where the model
  ///     reads them, rather than in the host.
  ///     <para>A selector is deliberately not gated on STALE_STATE: naming a control by role
  ///     and name is the addressing form that survives a renumbered tree, so refusing it
  ///     because the model has not seen the newest tree would remove the reason it exists.
  ///     A window with no observation on record is still ELEMENT_UNAVAILABLE.</para></summary>
  private ComputerOutcome.Failure? ResolveElementSelector(ComputerCommand command, ComputerTarget target,
      out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    IReadOnlyDictionary<int, LedgerElementRef>? refs = _ledger.TryGetCurrentRefs(LedgerKeyFor(AppOf(command)));
    if (refs is null)
    {
      return new ComputerOutcome.Failure(ComputerErrorCodes.ElementUnavailable,
          "no observation of this window is on record; observe first.");
    }

    Result<int> found = ObservationLedger.ResolveSelector(refs, target.Role, target.Name);
    if (found.IsSuccess)
    {
      resolved = new ResolvedTarget(found.Value, null) { Box = BoxFor(command, found.Value) };
      return null;
    }

    return new ComputerOutcome.Failure(found.Error.Code, found.Error.Message);
  }

  /// <summary>Resolves the drag 'to' target by the same fail-closed rules as the
  ///     primary target (ledger for element indexes and selectors, frame registry for
  ///     coordinates); the per-side failure messages name the drag 'to' slot.</summary>
  internal ComputerOutcome.Failure? ResolveDragToTarget(
      ComputerCommand command, ComputerTarget? target, out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    return target is not { } present ? null : ResolveDragPresent(command, present, out resolved);
  }

  /// <summary>Resolves a drag 'to' target the command actually carries.</summary>
  private ComputerOutcome.Failure? ResolveDragPresent(ComputerCommand command, ComputerTarget target,
      out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    return target.ElementIndex is { } toIndex
      ? ResolveDragToIndex(command, toIndex, out resolved)
      : DragSelectOrCoordinate(command, target, out resolved);
  }

  /// <summary>Splits the three non-index drag 'to' forms.</summary>
  private ComputerOutcome.Failure? DragSelectOrCoordinate(ComputerCommand command, ComputerTarget target,
      out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    return target switch
    {
      _ when target.Handle is not null => ResolveElementHandle(command, target.Handle, out resolved),
      _ when target.Role is not null || target.Name is not null => ResolveElementSelector(command, target, out resolved),
      _ => ResolveDragToCoordinate(target, out resolved),
    };
  }

  /// <summary>Resolves the drag 'to' coordinate; a target carrying none of the three forms
  ///     is a typed failure naming the slot.</summary>
  private ComputerOutcome.Failure? ResolveDragToCoordinate(ComputerTarget target, out ResolvedTarget resolved)
  {
    resolved = ResolvedTarget.None;
    return target.X is { } tx && target.Y is { } ty
      ? ResolveCoordinateTarget(_frames, tx, ty, target.Frame, out resolved, "drag 'to' coordinate")
      : new ComputerOutcome.Failure(ComputerErrorCodes.InvalidApp, "drag 'to' carries neither element index, selector, nor coordinates.");
  }

  /// <summary>Validates the drag 'to' element index; the failure message names the slot.
  ///     </summary>
  private ComputerOutcome.Failure? ResolveDragToIndex(ComputerCommand command, int index,
      out ResolvedTarget resolved)
  {
    LedgerIndexCheck check = _ledger.ValidateIndex(LedgerKeyFor(AppOf(command)), index);
    resolved = check.Ok ? new ResolvedTarget(index, null) { Box = BoxFor(command, index) } : ResolvedTarget.None;
    return check.Ok
      ? null
      : new ComputerOutcome.Failure(
          check.Error ?? ComputerErrorCodes.ElementUnavailable,
          check.Message ?? "drag 'to' element target does not resolve; observe first.");
  }

  /// <summary>Resolves one coordinate pair against the delivered frame the target names, or the
  ///     newest delivered image when it names none; a hit travels out through
  ///     <paramref name="resolved"/>. The miss reason chooses the failure: a pixel outside the
  ///     raster is COORDINATE_OUT_OF_RASTER naming the raster, the range it accepts and the
  ///     zoom region it shows, and an unknown or non-actionable frame is STALE_STATE naming
  ///     which frame and why.</summary>
  /// <param name="frames">The registry of delivered frames.</param>
  /// <param name="x">The coordinate's x in the named frame's pixels.</param>
  /// <param name="y">The coordinate's y in the named frame's pixels.</param>
  /// <param name="frameId">The frame the coordinate was read from, or null for the newest.</param>
  /// <param name="resolved">The hit, when the coordinate resolves.</param>
  /// <param name="slot">What the coordinate names, for the failure text.</param>
  private static ComputerOutcome.Failure? ResolveCoordinateTarget(
      FrameRegistry frames, int x, int y, string? frameId, out ResolvedTarget resolved, string slot)
  {
    resolved = ResolvedTarget.None;
    FrameCoordinateResult result = frames.ResolveForCoordinate(frameId ?? FrameRegistry.LatestToken, x, y);
    switch (result)
    {
      case FrameCoordinateResult.Hit hit:
        resolved = new ResolvedTarget(null, hit);
        return null;
      case FrameCoordinateResult.Miss miss:
        return CoordinateFailure(x, y, miss.Reason, slot);
      default:
        throw new InvalidOperationException("unreachable: the result is a validated record family");
    }
  }

  /// <summary>The typed failure for a coordinate that did not resolve: the reason chooses the
  ///     code and the message, so a pixel outside the raster is told to change the pixel rather
  ///     than to observe again.</summary>
  private static ComputerOutcome.Failure CoordinateFailure(int x, int y, FrameResolutionMiss reason, string slot) =>
    reason switch
    {
      FrameResolutionMiss.PixelOutOfRange outOfRange => new ComputerOutcome.Failure(
          ComputerErrorCodes.CoordinateOutOfRaster,
          string.Create(CultureInfo.InvariantCulture,
              $"the {slot} ({x},{y}) is outside the delivered raster {outOfRange.PixelWidth}x{outOfRange.PixelHeight}: a coordinate target takes pixels of the DELIVERED image, 0..{outOfRange.PixelWidth - 1} across and 0..{outOfRange.PixelHeight - 1} down{RegionClause(outOfRange.Region)}, read off the image as-is and never converted into window or screen coordinates.")),
      FrameResolutionMiss.UnknownFrame unknown => new ComputerOutcome.Failure(
          ComputerErrorCodes.StaleState,
          $"no delivered screenshot frame is on record as '{unknown.FrameId}' (it expired or was evicted); observe again to register a fresh frame, or omit frame to address the newest delivered image."),
      FrameResolutionMiss.UnactionableFrame unactionable => new ComputerOutcome.Failure(
          ComputerErrorCodes.StaleState,
          string.Create(CultureInfo.InvariantCulture,
              $"the delivered raster {unactionable.PixelWidth}x{unactionable.PixelHeight} is not actionable (a uniform capture carries nothing to click); observe again.")),
      _ => throw new InvalidOperationException("unreachable: the miss is a validated record family"),
    };

  /// <summary>The clause naming the zoom region a cropped frame shows, or the empty string for
  ///     a frame that shows the whole surface.</summary>
  private static string RegionClause(VisionRect? region) =>
    region is { } r
      ? string.Create(CultureInfo.InvariantCulture, $" (this image is a zoom of region {r.X},{r.Y} {r.Width}x{r.Height} of the surface raster)")
      : string.Empty;

  private static ComputerAppRef? AppOf(ComputerCommand command) =>
    AppReaders.TryGetValue(command.GetType(), out Func<ComputerCommand, ComputerAppRef?>? reader) ? reader(command) : null;

  private static string MethodFor(ComputerCommand command) =>
    MethodSelectors.TryGetValue(command.GetType(), out Func<ComputerCommand, string>? selector)
      ? selector(command)
      : throw new InvalidOperationException("unreachable: ActionAsync only sees input commands");

  private static string MethodForKey(double? holdSeconds) => holdSeconds is { } hold && hold > 0 ? "hold_key" : "press_key";

  /// <summary>The broker parameters for one input command: its own per-command map plus the
  ///     resolved targets. Internal so the wire shape a selector produces is asserted without
  ///     a broker.</summary>
  internal static JsonElement ParametersFor(ComputerCommand command,
      ResolvedTarget primary, ResolvedTarget to)
  {
    Dictionary<string, object?> map = ParameterBuilders.TryGetValue(command.GetType(),
        out Func<ComputerCommand, Dictionary<string, object?>>? build)
      ? build(command)
      : [];

    // The primary target resolves client-side once (I11): the broker receives the
    // resolved global screen point or the observation element index.
    ApplyPrimaryTarget(command, primary, map);

    // C3: drag carries BOTH endpoints - the 'to' target resolves identically.
    ApplyDragToTarget(command, to, map);

    if (AppOf(command) is { } app)
    {
      map["app_ref"] = AppRef(app);

      // A display has no window to bring forward: the input goes to whatever holds focus,
      // and the observation says which window that is. Asking the broker to focus a
      // display would be asking for something that does not exist.
      if (app.Monitor is not null)
      {
        map["foreground"] = false;
      }
    }

    return JsonSerializer.SerializeToElement(map, BrokerWire.Options);
  }

  /// <summary>Writes the primary target onto the parameter map: the element index (whether
  ///     the caller named it or a selector resolved to it) or the resolved screen point.
  ///     </summary>
  private static void ApplyPrimaryTarget(ComputerCommand command, ResolvedTarget primary,
      Dictionary<string, object?> map)
  {
    if (TargetOf(command) is null)
    {
      return;
    }

    if (primary.ElementIndex is { } index)
    {
      map["element"] = index;
      if (primary.Box is { Length: > 0 } box)
      {
        map["box"] = box;
      }
    }
    else if (primary.Hit is { } hit)
    {
      map["x"] = (int)hit.Resolution.X;
      map["y"] = (int)hit.Resolution.Y;
    }
  }

  /// <summary>Writes the drag 'to' target onto the parameter map, by the same rules as the
  ///     primary target.</summary>
  private static void ApplyDragToTarget(ComputerCommand command, ResolvedTarget to,
      Dictionary<string, object?> map)
  {
    if (command is not ComputerCommand.Drag)
    {
      return;
    }

    if (to.ElementIndex is { } toIndex)
    {
      map["to_element"] = toIndex;
    }
    else if (to.Hit is { } toPoint)
    {
      map["to_x"] = (int)toPoint.Resolution.X;
      map["to_y"] = (int)toPoint.Resolution.Y;
    }
  }

  // Every input parameter map carries focus=true: the broker focuses the named app's
  // window before it dispatches, because injection reaches whatever window holds focus.
  // The caller never states this and cannot forget it.
  private const bool FocusTarget = true;

  private static Dictionary<string, object?> ParameterMapForClick(ComputerCommand.Click c) => new()
  {
    ["mouse_button"] = c.MouseButton,
    ["click_count"] = c.ClickCount,
    ["modifiers"] = c.Modifiers,
    ["strategy"] = c.Strategy,
    ["foreground"] = FocusTarget,
  };

  private static Dictionary<string, object?> ParameterMapForDrag(ComputerCommand.Drag d) =>
    new() { ["modifiers"] = d.Modifiers, ["foreground"] = FocusTarget };

  private static Dictionary<string, object?> ParameterMapForScroll(ComputerCommand.Scroll s) => new()
  {
    ["scroll_direction"] = s.ScrollDirection,
    ["scroll_amount"] = s.ScrollAmount,
    ["strategy"] = s.Strategy,
    ["foreground"] = FocusTarget,
  };

  private static Dictionary<string, object?> ParameterMapForTypeText(ComputerCommand.TypeText t) =>
    new() { ["text"] = t.Text, ["strategy"] = t.Strategy, ["foreground"] = FocusTarget };

  private static Dictionary<string, object?> ParameterMapForSetValue(ComputerCommand.SetValue v) =>
    new() { ["value"] = v.Value, ["strategy"] = v.Strategy };

  private static Dictionary<string, object?> ParameterMapForSelectText(ComputerCommand.SelectText s) => new()
  {
    ["text"] = s.Text,
    ["prefix"] = s.Prefix,
    ["suffix"] = s.Suffix,
    ["selection_type"] = s.SelectionType,
  };

  private static Dictionary<string, object?> ParameterMapForSelectOption(ComputerCommand.SelectOption o) =>
    new() { ["value"] = o.Value };

  private static Dictionary<string, object?> ParameterMapForKey(ComputerCommand.Key k) => new()
  {
    ["key"] = k.Text,
    ["repeat"] = k.Repeat,
    ["hold_seconds"] = k.HoldSeconds,
    ["strategy"] = k.Strategy,
    ["foreground"] = FocusTarget,
  };

  private static Dictionary<string, object?> ParameterMapForKeySequence(ComputerCommand.KeySequence s) =>
      new() { ["text"] = s.Text, ["strategy"] = s.Strategy, ["foreground"] = FocusTarget };

  private static Dictionary<string, object?> ParameterMapForPaste(ComputerCommand.Paste p) =>
    new() { ["text"] = p.Text, ["format"] = p.Format, ["foreground"] = FocusTarget };

  private static Dictionary<string, object?> ParameterMapForPerformAction(ComputerCommand.PerformAction a) =>
    new() { ["action_name"] = a.Action };

  private Task<ComputerOutcome?> EnsureLeaseAsync(CancellationToken ct) =>
    HoldsLease ? Task.FromResult<ComputerOutcome?>(null) : TakeOverAsync(ct);

  /// <summary>True only while the lease this client took is still bound to the connection
  ///     currently serving it. A discarded connection voids the grant.</summary>
  private bool HoldsLease => _leaseGeneration == _supervisor.ConnectionGeneration;

  private async Task<ComputerOutcome?> TakeOverAsync(CancellationToken ct)
  {
    int generation = _supervisor.ConnectionGeneration;
    ComputerOutcome outcome = await RequestAsync("controller_takeover", null, ct).ConfigureAwait(false);
    if (outcome is ComputerOutcome.Failure failure)
    {
      return failure;
    }

    _leaseGeneration = generation;
    return null;
  }

  /// <summary>One broker round trip: errors map through BrokerErrorMapper, action
  ///     receipts survive verbatim, and capture_app results parse into an
  ///     Observation (tree text via TreeTextRenderer, ledger + frame registration,
  ///     screenshot re-encoded through ScreenshotEncoder). List results render as an
  ///     Observation whose tree text IS the JSON rows (they carry no element table).</summary>
  private async Task<ComputerOutcome> RequestAsync(string method, JsonElement? parameters, CancellationToken ct,
      VisionRect? region = null, bool documentText = false)
  {
    BrokerReply reply;
    try
    {
      reply = await _supervisor.RequestEnvelopeAsync(method, parameters, ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
      // Cancellation honesty: the caller stopped waiting, so delivery is UNKNOWN. A typed
      // retryable TIMEOUT names the cancellation - never a silent clean result.
      return new ComputerOutcome.Failure(ComputerErrorCodes.Timeout,
          "the call was cancelled before the broker replied; whether the action landed is unknown.");
    }

    catch (BrokerEnvelopeException envelope)
    {
      // C4: transport failures arrive as typed envelope exceptions. HELPER_UNAVAILABLE carries
      // the retry hint; the budget code maps to TIMEOUT. Exceptions never escape the adapter.
      string code = envelope.Code == ComputerErrorCodes.Timeout
        ? ComputerErrorCodes.Timeout
        : ComputerErrorCodes.HelperUnavailable;
      string hint = code == ComputerErrorCodes.Timeout
        ? "the broker call exceeded its budget; whether the action landed is unknown."
        : "the broker is unavailable; the pipe may be restarting - retry the request.";
      return new ComputerOutcome.Failure(code, envelope.Message + " " + hint);
    }
    if (reply.Error is { } error)
    {
      return BrokerErrorMapper.Map(error.Code, error.Message);
    }

    if (method == "capture_app")
    {
      return CaptureToObservation(reply, region, documentText);
    }

    if (BrokerActionReceipt.From(reply) is { } receipt)
    {
      return new ComputerOutcome.Receipt(receipt.ActionSent, receipt.DispatchStatus, receipt.EffectEvidence, null)
      {
        Reads = receipt.Reads,
        Detail = receipt.Detail,
      };
    }

    if (reply.Result is { } result)
    {
      // list_applications / list_windows / controller results: no element table exists,
      // so the observation's tree text carries the JSON rows verbatim.
      return new ComputerOutcome.Observation(result.GetRawText(), "s-list", [], null, null, null);
    }

    return new ComputerOutcome.Failure(ComputerErrorCodes.Internal, "broker returned an unrecognized result shape.");
  }

  /// <summary>Parses one capture_app reply into the model-facing Observation: tree text
  ///     rendered through the renderer, the state registered in the ledger, a delivered
  ///     actionable raster registered as a coordinate frame, and the screenshot
  ///     re-encoded for the model (withheld when the broker marked it blank).</summary>
  /// <summary>Parses one capture_app reply into the model-facing Observation: tree text
  ///     rendered through the renderer, the state registered in the ledger, a delivered
  ///     actionable raster registered as a coordinate frame, and the screenshot re-encoded
  ///     for the model (withheld when the broker marked it blank). A window capture and a
  ///     display capture travel the same pipeline; only the header and the ledger identity
  ///     differ, because only those depend on what was observed.</summary>
  internal ComputerOutcome CaptureToObservation(BrokerReply reply, VisionRect? region = null, bool documentText = false)
  {
    if (ObservedSurface.From(reply) is not { } surface)
    {
      // I10: an unparseable capture is a typed retryable failure - never an empty success.
      return new ComputerOutcome.Failure(
          ComputerErrorCodes.StaleState,
          "the broker's capture could not be parsed; observe again.");
    }

    return surface switch
    {
      ObservedSurface.AppWindow window => ObservationFor(
          SurfaceView.OfWindow(window.Capture), region, RenderFor(window.Capture, documentText), documentText),
      ObservedSurface.Monitor monitor => ObservationFor(
          SurfaceView.OfMonitor(monitor.Capture), region, RenderFor(monitor.Capture, documentText), documentText),
      _ => throw new InvalidOperationException("unreachable: the surface is a validated record family"),
    };
  }

  /// <summary>The renderer for one window capture: the element rows, or the document text in
  ///     reading order when the caller asked for it.</summary>
  private static Func<Delivery, string> RenderFor(CaptureAppResult capture, bool documentText) =>
    documentText
      ? delivery => TreeTextRenderer.RenderDocumentText(capture, delivery)
      : delivery => TreeTextRenderer.Render(capture, delivery);

  /// <summary>The renderer for one display capture: the element rows, or the document text in
  ///     reading order when the caller asked for it.</summary>
  private static Func<Delivery, string> RenderFor(CaptureMonitorResult capture, bool documentText) =>
    documentText
      ? delivery => TreeTextRenderer.RenderDocumentText(capture, delivery)
      : delivery => TreeTextRenderer.Render(capture, delivery);

  /// <summary>One capture reduced to what the observation pipeline needs, whichever surface
  ///     it observed: the ledger identity, the screen rect its boxes are stated against, and
  ///     the element table with its raster.</summary>
  private sealed record SurfaceView(
      LedgerKey Key, string Title, int[] Bounds, string SnapshotMode,
      IReadOnlyList<CaptureAppElement> Elements, CaptureAppScreenshot? Screenshot,
      CaptureAppPointerBlock? Pointer, int ElementOffset, int ElementTotal, bool ElementTruncated)
  {
    /// <summary>One window of one app, keyed by its pid and the broker's window id.</summary>
    public static SurfaceView OfWindow(CaptureAppResult capture) => new(
        new LedgerKey(capture.App.Pid, capture.Window.WindowId), capture.Window.Title,
        capture.Window.Bounds, capture.SnapshotMode, capture.Elements, capture.Screenshot,
        capture.PointerBlock, capture.ElementOffset, capture.ElementTotal, capture.ElementTruncated);

    /// <summary>One display, keyed by its index: a display belongs to no process, so its
    ///     ledger identity carries no pid.</summary>
    public static SurfaceView OfMonitor(CaptureMonitorResult capture) => new(
        LedgerKey.Display(capture.Monitor.Index), capture.Monitor.Name,
        capture.Monitor.Bounds, capture.SnapshotMode, capture.Elements, capture.Screenshot,
        capture.PointerBlock, capture.ElementOffset, capture.ElementTotal, capture.ElementTruncated);
  }

  /// <summary>Records this capture against the window's ledger row and returns the state id.
  ///     A tree counts as shown to the model only when the rows were rendered: a document-text
  ///     observation shows no rows, so index targets stay gated until a tree observation
  ///     arrives.</summary>
  private string RecordObservation(SurfaceView view, bool documentText)
  {
    _lastObservedPid = view.Key.Pid;
    _lastObservedWindowId = view.Key.WindowId;
    return _ledger.Record(
        view.Key,
        new LedgerWindow(view.Title, view.Bounds[0], view.Bounds[1], view.Bounds[2], view.Bounds[3]),
        view.Elements,
        treeShownToModel: view.SnapshotMode != "no_change" && !documentText,
        screenshotOnly: false);
  }
  /// <summary>The shared observation pipeline: ledger record, raster registration, tree
  ///     text, and the outcome the tool renders.</summary>
  private ComputerOutcome.Observation ObservationFor(SurfaceView view, VisionRect? region,
      Func<Delivery, string> render, bool documentText = false)
  {
    string stateId = RecordObservation(view, documentText);

    (int Width, int Height)? previous = _deliveredSizes.Previous(view.Key);
    RegisteredRaster raster = RegisterScreenshot(view.Screenshot, view.Bounds, view.Pointer, region);

    Delivery delivery = new(raster.Delivered?.Width, raster.Delivered?.Height, region, previous?.Width,
        previous?.Height, raster.Delivered is not null, raster.Frame?.FrameId);
    string treeText = render(delivery);
    _deliveredSizes.Record(view.Key, raster.Delivered);
    _boxes.Record(view.Key, TreeTextRenderer.BoxSpaceFor(view.Bounds,
        delivery.Width ?? view.Screenshot?.Width, delivery.Height ?? view.Screenshot?.Height));
    IReadOnlyList<ComputerElement> elements = ElementsOf(view.Elements);
    return new ComputerOutcome.Observation(treeText, stateId, elements, raster.Frame, raster.Withheld, raster.Screenshot)
    {
      ElementWindow = new ComputerElementWindow(
          view.ElementOffset, view.ElementTotal, view.ElementTruncated)
      {
        Shown = view.Elements.Count,
      },
    };
  }


  /// <summary>The observation's element table, projected from the wire rows: the scroll state
  ///     and the handle travel with each row, because both are addressing facts the caller reads
  ///     off the row it is looking at.</summary>
  private static IReadOnlyList<ComputerElement> ElementsOf(IReadOnlyList<CaptureAppElement> elements) =>
      [.. elements.Select(e => new ComputerElement(
          e.Index, e.Role, e.Kind, e.Title, e.Value, e.Bounds, e.Enabled, e.Editable, e.Actions,
          e.Focused, e.Selected, e.Pressable, e.HasMenu, e.ChildrenTotal, e.ChildrenShown, e.ChildrenOffset)
      {
        Scroll = e.Scroll is { } scroll
          ? new ComputerElementScroll(scroll.VerticalPercent, scroll.ViewPercent,
              scroll.HorizontallyScrollable, scroll.HorizontalPercent)
          : null,
        Handle = e.Handle,
      })];
  /// <summary>Re-encodes a delivered raster as the observation's screenshot frame: a
  ///     blank raster is withheld with its reason, a delivered raster re-encodes through
  ///     ScreenshotEncoder and registers as a coordinate frame over the surface's screen
  ///     rect - the window's, or the display's.
  ///     <para>A region crops the raster before encoding and registers the frame over the
  ///     SCREEN SUB-RECT that crop covers, so a coordinate the model reads off the zoomed
  ///     image still resolves to the right screen point: the delivered raster is the crop,
  ///     and the rect it maps onto is the surface rect scaled by the crop's fraction.</para></summary>
  /// <summary>One registered raster: the image the model receives, the frame a coordinate
  ///     target resolves against, and the reason a blank capture was withheld instead.</summary>
  private sealed record RegisteredRaster(ToolResultImage? Screenshot, string? Withheld,
      ComputerFrameRef? Frame, DeliveredScreenshot? Delivered);

  private RegisteredRaster RegisterScreenshot(CaptureAppScreenshot? shot, int[] bounds,
      CaptureAppPointerBlock? pointer, VisionRect? region)
  {
    if (shot is null)
    {
      return new RegisteredRaster(null, null, null, null);
    }

    if (shot.Blank)
    {
      return new RegisteredRaster(null, "the captured raster is uniform (no actionable content)", null, null);
    }

    byte[] png = Convert.FromBase64String(shot.Data);
    PointerOverlay overlay = OverlayFor(pointer, bounds, shot);
    DeliveredScreenshot encoded = region is { } crop
      ? ScreenshotEncoder.EncodeRegion(png, crop, overlay)
      : ScreenshotEncoder.Encode(png, overlay);
    VisionRect? delivered = region is { } requested
      ? ScreenshotEncoder.DeliveredRegion(requested, shot.Width, shot.Height)
      : null;
    ScreenshotWindowRect rect = FrameRectFor(bounds, shot, region);
    return new RegisteredRaster(new ToolResultImage("image/jpeg", encoded.Base64), null,
        _frames.Add(encoded.Width, encoded.Height, rect, actionable: true, delivered), encoded);
  }

  /// <summary>The pointer markers to draw onto the delivered raster, in the BROKER raster's
  ///     pixels: the cursor and one marker per point the observation's `at` lines name. The
  ///     markers are the same points the tree text states, projected through the same
  ///     transform, so the numbers on the image and the numbers in the text cannot disagree.
  ///     <para>A marker outside the crop is dropped by the overlay rather than clamped: the
  ///     zoomed image only covers the region, and a clamped marker would name a pixel the
  ///     event never landed on.</para></summary>
  private static PointerOverlay OverlayFor(CaptureAppPointerBlock? pointer, int[] bounds,
      CaptureAppScreenshot shot)
  {
    if (pointer is null)
    {
      return PointerOverlay.None;
    }

    BoxSpace rasterSpace = TreeTextRenderer.BoxSpaceFor(bounds, shot.Width, shot.Height);
    List<(int X, int Y, int Label)> markers = [];
    foreach ((int x, int y, int label) in
      TreeTextRenderer.MarkerPoints(pointer, bounds, shot.Width, shot.Height))
    {
      markers.Add((x + rasterSpace.WindowX, y + rasterSpace.WindowY, label));
    }

    return new PointerOverlay(markers);
  }

  /// <summary>The screen rect a delivered raster maps onto: the whole surface for an
  ///     uncropped observation, or the sub-rect the crop covers. The crop's fraction is
  ///     taken against the BROKER raster (the pixels the region was expressed in), then
  ///     applied to the surface bounds - the same pixel-center mapping FrameRegistry
  ///     inverts, so a coordinate read off the zoomed image lands where it was clicked.</summary>
  private static ScreenshotWindowRect FrameRectFor(int[] bounds, CaptureAppScreenshot shot, VisionRect? region)
  {
    int x = bounds[0];
    int y = bounds[1];
    int w = bounds[2];
    int h = bounds[3];
    if (region is not { } crop || shot.Width <= 0 || shot.Height <= 0)
    {
      return new ScreenshotWindowRect(x, y, w, h);
    }

    (Int32Rect clamped, int cropW, int cropH) = ScreenshotEncoder.ClampToRaster(crop, shot.Width, shot.Height);
    double fx = clamped.X / (double)shot.Width;
    double fy = clamped.Y / (double)shot.Height;
    double fw = cropW / (double)shot.Width;
    double fh = cropH / (double)shot.Height;
    return new ScreenshotWindowRect(
        x + (int)Math.Floor(fx * w),
        y + (int)Math.Floor(fy * h),
        Math.Max(1, (int)Math.Floor(fw * w)),
        Math.Max(1, (int)Math.Floor(fh * h)));
  }
  /// <summary>M14: for name/aumid refs the broker resolves the pid; the ledger key derives
  ///     from the pid of the LAST observed capture (fail-closed stays: no observation means
  ///     pid 0, and ValidateIndex answers ELEMENT_UNAVAILABLE). WindowId resolution: the
  ///     ledger records captures under the OBSERVED window id (the broker's window id is
  ///     never 0), so a ref without a WindowId of its own resolves to the last observed
  ///     window of that pid; a pid that was never observed stays (pid, 0) — fail-closed,
  ///     observe first.</summary>
  private LedgerKey LedgerKeyFor(ComputerAppRef? app)
  {
    if (app is { Monitor: { } monitor })
    {
      return LedgerKey.Display(monitor);
    }

    // M14: explicit pid wins; name/aumid refs fall back to the last observed capture pid.
    int pid = app is { } reference && reference.Pid is { } explicitPid
        ? explicitPid
        : _lastObservedPid ?? 0;
    // Named decision (IDE0046): the guard sequence names each resolution step; a
    // conditional-expression nest would hide which branch answers which ref shape.
#pragma warning disable IDE0046
    if (pid == 0)
    {
      return new LedgerKey(0, 0);
    }

    if (app is { } r && r.WindowId is { } windowId)
    {
      return new LedgerKey(pid, windowId);
    }

    return pid == _lastObservedPid && _lastObservedWindowId is { } observed
        ? new LedgerKey(pid, observed)
        : new LedgerKey(pid, 0);
#pragma warning restore IDE0046
  }

  private int? _lastObservedPid;
  private int? _lastObservedWindowId;

  private static object AppRef(ComputerAppRef app) => new
  {
    name = app.Name,
    pid = app.Pid,
    aumid = app.Aumid,
    window_id = app.WindowId,
    monitor = app.Monitor,
  };

  /// <summary>Disposes the owned supervisor when this access owns it. When the caller
  ///     owns the supervisor (composition shares one broker per workspace), disposal is
  ///     the caller's concern and this is a no-op.</summary>
  public async ValueTask DisposeAsync()
  {
    StopWatchers();
    if (_ownsSupervisor)
    {
      await _supervisor.DisposeAsync().ConfigureAwait(false);
    }
  }
}
