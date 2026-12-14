using System.Text.Json;

namespace eThangAgent.ComputerUse.Host;

/// <summary>Broker launch configuration: the pipe to serve and the auth token.
///     Immutable once resolved by the launcher.</summary>
public sealed record BrokerConfig(string PipeName, string Token)
{
  /// <summary>The NDJSON frame ceiling, mirroring the client's BrokerProtocolConstants:
  ///     frames above it are refused and the connection is closed.</summary>
  public const int MaxFrameBytes = 64 * 1024 * 1024;

  /// <summary>The protocol version this broker speaks and checks at hello.</summary>
  public const int ProtocolVersion = 2;

  /// <summary>The platform string this broker reports and checks at hello.</summary>
  public const string Platform = "windows";
};

/// <summary>The error triple of a failed reply: a lowercase snake wire code, a
///     model-facing message, and optional details (e.g. controller_busy's owner,
///     input_busy's action_sent=false).</summary>
public readonly record struct BrokerWireErrorView(string Code, string Message, string? Details);

/// <summary>One reply the broker produces: exactly one of Result or Error. Errors carry
///     a lowercase snake wire code, a model-facing message, and optional details.</summary>
public readonly record struct BrokerResponse(JsonElement? Result, BrokerWireErrorView? Error)
{
  public static BrokerResponse Ok(JsonElement? result) => new(result, null);

  public static BrokerResponse Fail(string code, string message, string? details = null) => new(null, new BrokerWireErrorView(code, message, details));

  /// <summary>The accepted receipt for a REAL dispatch that completed.</summary>
  public static BrokerResponse Accepted() => Ok(JsonSerializer.SerializeToElement(new { action_sent = true, dispatch_status = BrokerReceipt.Accepted }));

  /// <summary>The accepted receipt for a dispatch whose effect was READ BACK: the same
  ///     acceptance plus what the control reads now, so the receipt states an observation
  ///     rather than only that something was sent.</summary>
  public static BrokerResponse Selected(string reads) => Ok(JsonSerializer.SerializeToElement(
    new { action_sent = true, dispatch_status = BrokerReceipt.Accepted, reads }));
};

/// <summary>The observation surface of the broker (capture side). Task 16 ships the seam;
///     task 17 fills it with the UIA walk, window capture, and app identity.</summary>
public interface IBrokerObserver
{
  JsonElement? ListApplications();

  JsonElement? ListWindows(JsonElement? parameters);

  JsonElement? ListMonitors();

  JsonElement? CaptureApp(JsonElement? parameters);

  /// <summary>A3: the lease owner was lost; observation-side bookkeeping resets here in
  ///     task 17's implementation (frame registry, surface lifecycle).</summary>
  void OnOwnerLost(int ownerConnectionId);
}

/// <summary>The pointer trail an observation reports and the input path feeds: the cursor's
///     position and the events dispatched since the previous observation. An observer that
///     does not implement it reports no pointer block, and the dispatch path records
///     nothing - a broker without a trail never fabricates one.</summary>
public interface IBrokerPointerTrail
{
  /// <summary>Records one dispatched pointer event with its resolved screen point.</summary>
  void RecordPointer(PointerEventRecord pointerEvent);
};

/// <summary>The broker's request dispatcher and per-connection bookkeeping (task 16).
///     Strict handshake: authenticate (fixed id 0) then hello (protocol/platform check;
///     version_mismatch or not_authorized on failure). ONE controller lease per broker:
///     first takeover wins, everyone else gets controller_busy with details.owner;
///     controller_stop/stop_computer_control releases; the lease auto-expires when the
///     owning connection drops (DropConnection from the serve loop). Physical input
///     methods serialize through InputSerializer: a second input call while one is in
///     flight is rejected BEFORE dispatch with input_busy and action_sent=false in
///     details - nothing queued, nothing dispatched (the client maps it to TIMEOUT
///     retryable per the controller ruling). Unknown methods answer method_not_found;
///     malformed frames answer invalid_request. Reply ids echo request ids verbatim.</summary>
/// <summary>One dispatched raw frame: the reply plus the request id it answers
///     (the serve loop echoes the id verbatim into the reply frame).</summary>
public readonly record struct DispatchedReply(BrokerResponse Response, int RequestId);

public sealed class PipeServer
{
  /// <summary>Methods that drive physical input (task 17 dispatch): they require the
  ///     controller lease and serialize through the InputSerializer gate.</summary>
  private static readonly HashSet<string> InputMethods = [with(comparer: StringComparer.Ordinal),
    "click", "scroll", "drag", "type_text", "press_key", "hold_key", "key_sequence", "paste",
    "element_focus", "element_set_value", "element_perform_action", "element_select_text", "element_press",
    "element_select_option",
  ];

  private readonly BrokerConfig _config;
  private readonly Action<string>? _log;
  private readonly Lock _gate = new();
  private readonly HashSet<int> _authenticated = [];
  private readonly bool _targetedInput;

  public PipeServer(BrokerConfig config, IBrokerObserver? observer = null, Func<int>? foregroundPid = null, InputHooks? hooks = null, bool targetedInput = false, Action<string>? log = null, Func<WindowTarget, BrokerResponse?>? bringForward = null)
  {
    _config = config ?? throw new ArgumentNullException(nameof(config));
    _targetedInput = targetedInput;
    _log = log;
    InputSerializer = new InputSerializer();
    Lease = new ControllerLease();
    // Re-review resolution contract: ZERO hooks => the REAL NativeInput surface on
    // all five (the Program.cs production path). ANY hook => ALL FIVE are required -
    // a partial set throws ArgumentException naming the missing hooks (programmer
    // error: partial injection is what let wire tests live-fire). No honest-false
    // defaults exist in the resolution path.
    bool anyHook = RequireCompleteHookSet(hooks);
    Action<PointerEventRecord>? pointerTrail = observer is IBrokerPointerTrail trail ? trail.RecordPointer : null;

    // The DEFAULT foreground read is the REAL one: production (Program.cs) wires no
    // explicit read, and the strategy=event / paste / targeted gates must consult the
    // actual foreground window. The -1 fake was the test factory's default and leaked
    // into the production path, refusing every gated dispatch forever.
    InputDispatch = new InputDispatch(new InputDispatchServices(
        foregroundPid ?? InputDispatch.ReadForegroundPid,
        hooks ?? InputDispatch.RealHooks(),
        DoubleBacked: anyHook,
        Targeted: targetedInput,
        BringForward: bringForward ?? InputDispatch.BringWindowForward,
        PointerTrail: pointerTrail));
    Observer = observer ?? new SkeletonObserver();

    Lease.OwnerLost += Observer.OnOwnerLost;
    Lease.OwnerLost += _ => InputDispatch.CancelActiveInput();
  }

  /// <summary>The physical-input serializer: tests poke it directly; Dispatch checks it
  ///     around every input method.</summary>
  internal InputSerializer InputSerializer { get; }

  /// <summary>The real dispatcher (fix round C1/I2): every wired input method flows
  ///     through this instance, so receipts always follow a real dispatch and the
  ///     strategy=event gate reads the real foreground window.</summary>
  public InputDispatch InputDispatch { get; }

  /// <summary>The observation seam behind list_applications/list_windows/capture_app.</summary>
  internal IBrokerObserver Observer { get; }

  private int _nextConnectionId;

  /// <summary>Mints the next connection id (serve loop calls this once per accepted
  ///     connection); ids are broker-process-lifetime unique.</summary>
  internal int NextConnectionId()
  {
    _gate.Enter();
    try
    {
      return ++_nextConnectionId;
    }
    finally
    {
      _gate.Exit();
    }
  }

  /// <summary>The lease, exposed for tests asserting ownership across connections.</summary>
  internal ControllerLease Lease { get; }

  /// <summary>Handles one decoded request frame. connectionId distinguishes concurrent
  ///     pipe connections; the serve loop assigns one per connection and calls
  ///     <see cref="DropConnection"/> when it ends.</summary>
  public BrokerResponse Dispatch(int id, string method, JsonElement? parameters, int connectionId)
  {
    try
    {
      BrokerResponse? handshake = TryHandshake(id, method, parameters, connectionId);
      return handshake ?? DispatchWhenAuthenticated(id, method, parameters, connectionId);
    }
#pragma warning disable CA1031 // The dispatch boundary: a handler fault answers a typed error, never escapes into the serve loop.
    catch (Exception ex)
    {
      // An exception out of a connection task disposes that connection's pipe; the client
      // reads EOF as transport loss and the supervisor answers by killing and respawning the
      // broker. One faulty handler would become a dropped connection and a wasted restart.
      // The fault answers on the wire instead, so the caller can act on it.
      _log?.Invoke("dispatch fault: " + method + ": " + ex.GetType().Name + ": " + ex.Message);
      return BrokerResponse.Fail("internal", "the broker handler failed: " + ex.Message, "action_sent=false");
    }
#pragma warning restore CA1031
  }

  /// <summary>The handshake routers: authenticate (id 0) and hello (fixed id 1, M8).
  ///     Null means "not a handshake method" - fall through to the authenticated path.</summary>
  private BrokerResponse? TryHandshake(int id, string method, JsonElement? parameters, int connectionId) => (method, id) switch
  {
    ("authenticate", 0) => HandleAuthenticate(parameters, connectionId),
    ("authenticate", _) => BrokerResponse.Fail("invalid_request", "authenticate must carry the fixed handshake id 0."),
    ("hello", 1) => null, // hello with the right id: not an error - fall through to the routed path
    ("hello", _) => BrokerResponse.Fail("invalid_request", "hello must carry the fixed handshake id 1."),
    _ => null,
  };


  /// <summary>The non-handshake path: it requires this connection to be authenticated.</summary>
  private BrokerResponse DispatchWhenAuthenticated(int id, string method, JsonElement? parameters, int connectionId) =>
    _authenticated.Contains(connectionId)
      ? DispatchAuthenticated(id, method, parameters, connectionId)
      : BrokerResponse.Fail("not_authorized", $"{method} before authenticate on this connection.");


  /// <summary>The authenticated dispatch path: routing for hello, controller, observation,
  ///     and input methods once the connection has passed authenticate.</summary>
  private BrokerResponse DispatchAuthenticated(int id, string method, JsonElement? parameters, int connectionId)
  {
    return TryDispatchControllerOrObservation(method, parameters, connectionId)
      ?? TryDispatchInput(id, method, parameters, connectionId)
      ?? BrokerResponse.Fail("method_not_found", $"unknown method: {method}.");
  }

  /// <summary>The controller routes; observation falls through; null when the method
  ///     is neither.</summary>
  private BrokerResponse? TryDispatchControllerOrObservation(string method, JsonElement? parameters, int connectionId)
  {
    return method switch
    {
      "hello" => HandleHello(parameters),
      "controller_status" => HandleControllerStatus(connectionId),
      "controller_takeover" => HandleControllerTakeover(connectionId),
      "controller_stop" => HandleControllerStop(connectionId),
      "stop_computer_control" => HandleStopComputerControl(connectionId),
      _ => TryDispatchObservation(method, parameters),
    };
  }

  /// <summary>The observation routes; null when the method is not observational.</summary>
  private BrokerResponse? TryDispatchObservation(string method, JsonElement? parameters)
  {
    return method switch
    {
      "list_applications" => BrokerResponse.Ok(Observer.ListApplications() ?? JsonSerializer.SerializeToElement(Array.Empty<object>())),
      "list_windows" => BrokerResponse.Ok(Observer.ListWindows(parameters)),
      "list_monitors" => BrokerResponse.Ok(Observer.ListMonitors() ?? JsonSerializer.SerializeToElement(Array.Empty<object>())),
      "capture_app" => CaptureApp(parameters),
      "read_clipboard" => ReadClipboard(),
      _ => null,
    };
  }


  /// <summary>The host clipboard's text: what a copy in any app left there. A clipboard another
  ///     process holds open is an expected transient failure and answers a typed refusal rather
  ///     than an empty string, because empty is a different fact from unreadable.</summary>
  private static BrokerResponse ReadClipboard()
  {
    try
    {
      string text = StaClipboard.GetText();
      return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new { text, length = text.Length }));
    }
#pragma warning disable CA1031 // Named decision: a clipboard held open by another process is an expected failure, not a crash.
    catch (Exception)
    {
      return BrokerResponse.Fail("internal", "the clipboard could not be read: another process may hold it open; retry.");
    }
#pragma warning restore CA1031
  }
  /// <summary>The input-method routes; null when the method drives no physical input.</summary>
  private BrokerResponse? TryDispatchInput(int id, string method, JsonElement? parameters, int connectionId) =>
    InputMethods.Contains(method) ? HandleInputMethod(id, method, parameters, connectionId) : null;


  /// <summary>Handles one RAW frame line: parsing strictness (invalid JSON, missing or
  ///     non-integer id, missing method, non-object frame) answers invalid_request and
  ///     the connection stays - the client decides whether to continue.</summary>
  public DispatchedReply DispatchRaw(string frame, int connectionId)
  {
    JsonElement root;
    try
    {
      using JsonDocument doc = JsonDocument.Parse(frame);
      root = doc.RootElement.Clone();
    }
    catch (JsonException)
    {
      return new DispatchedReply(BrokerResponse.Fail("invalid_request", "frame is not valid JSON."), -1);
    }

    if (root.ValueKind != JsonValueKind.Object)
    {
      return new DispatchedReply(BrokerResponse.Fail("invalid_request", "frame must be a JSON object."), -1);
    }

    if (!root.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt32(out int id))
    {
      return new DispatchedReply(BrokerResponse.Fail("invalid_request", "frame is missing an integer id."), -1);
    }

    if (!root.TryGetProperty("method", out JsonElement methodEl) || methodEl.ValueKind != JsonValueKind.String)
    {
      return new DispatchedReply(BrokerResponse.Fail("invalid_request", "frame is missing the method name."), id);
    }

    JsonElement? parameters = root.TryGetProperty("params", out JsonElement paramsEl) && paramsEl.ValueKind == JsonValueKind.Object
      ? paramsEl
      : null;
    return new DispatchedReply(Dispatch(id, methodEl.GetString()!, parameters, connectionId), id);
  }

  /// <summary>The owning connection dropped: the lease auto-expires (raising OwnerLost
  ///     to the input layer and observer) and the connection's authenticated mark clears.</summary>
  public void DropConnection(int connectionId)
  {
    _gate.Enter();
    try
    {
      _ = _authenticated.Remove(connectionId);
    }
    finally
    {
      _gate.Exit();
    }

    _ = Lease.Release(connectionId);
  }

  private BrokerResponse HandleAuthenticate(JsonElement? parameters, int connectionId)
  {
    if (parameters is not { } p || !p.TryGetProperty("token", out JsonElement tokenEl) || tokenEl.ValueKind != JsonValueKind.String)
    {
      return BrokerResponse.Fail("invalid_request", "authenticate requires params.token (string).");
    }

    if (!string.Equals(tokenEl.GetString(), _config.Token, StringComparison.Ordinal))
    {
      return BrokerResponse.Fail("not_authorized", "authenticate failed: token rejected.");
    }

    _gate.Enter();
    try
    {
      _ = _authenticated.Add(connectionId);
    }
    finally
    {
      _gate.Exit();
    }

    return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new { ok = true }));
  }

  private static BrokerResponse HandleHello(JsonElement? parameters)
  {
    if (parameters is not { } p
        || !p.TryGetProperty("protocolVersion", out JsonElement protoEl) || protoEl.ValueKind != JsonValueKind.Number || !protoEl.TryGetInt32(out int protocol)
        || !p.TryGetProperty("platform", out JsonElement platformEl) || platformEl.ValueKind != JsonValueKind.String)
    {
      return BrokerResponse.Fail("invalid_request", "hello requires params.protocolVersion (integer) and params.platform (string).");
    }

    if (protocol != BrokerConfig.ProtocolVersion)
    {
      return BrokerResponse.Fail("version_mismatch", $"protocol version mismatch: client {protocol}, broker {BrokerConfig.ProtocolVersion}.");
    }

    string platform = platformEl.GetString()!;
    return string.Equals(platform, BrokerConfig.Platform, StringComparison.OrdinalIgnoreCase)
      ? BrokerResponse.Ok(JsonSerializer.SerializeToElement(new { protocol = BrokerConfig.ProtocolVersion, platform = BrokerConfig.Platform }))
      : BrokerResponse.Fail("version_mismatch", $"platform mismatch: client {platform}, broker {BrokerConfig.Platform}.");
  }

  private BrokerResponse HandleControllerStatus(int connectionId)
  {
    int? owner = Lease.Owner;
    JsonElement result = JsonSerializer.SerializeToElement(new
    {
      owned = owner == connectionId,
      owner,
    });
    return BrokerResponse.Ok(result);
  }

  private BrokerResponse HandleControllerTakeover(int connectionId)
  {
    LeaseAcquireResult result = Lease.TryAcquire(connectionId);
    if (result.Acquired)
    {
      LogLease("lease taken", connectionId);
      return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new { owned = true }));
    }

    LogLease("lease refused", result.Owner, "requester=" + OwnerText(connectionId));
    return BrokerResponse.Fail("controller_busy", $"another connection holds the controller lease (owner={result.Owner.GetValueOrDefault()}).", $"owner={result.Owner.GetValueOrDefault()}");
  }

  /// <summary>One lease line for the broker log: the transition, the owner it names, and
  ///     any extra context. A failing sink never throws into the serve path.</summary>
  private void LogLease(string transition, int? owner, string? extra = null)
  {
    if (_log is null)
    {
      return;
    }

    string line = transition + ": owner=" + OwnerText(owner) + (extra is null ? string.Empty : " " + extra);
    try
    {
      _log(line);
    }
#pragma warning disable CA1031 // Named decision: a failing log sink must never break dispatch; the boundary is the log call.
    catch (Exception)
    {
      // Swallowed by contract: diagnostics, not dispatch.
    }
#pragma warning restore CA1031
  }

  /// <summary>The owner id as the wire and the log spell it: the connection id, or
  ///     "none" when the lease is free. Every refusal and every log line uses this one
  ///     rendering, so the log and the errors can never disagree.</summary>
  private static string OwnerText(int? owner) =>
    owner?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";

  private BrokerResponse HandleControllerStop(int connectionId)
  {
    if (!Lease.Release(connectionId))
    {
      LogLease("lease release refused", Lease.Owner, "requester=" + OwnerText(connectionId));
      return BrokerResponse.Fail("controller_busy", "this connection does not hold the controller lease.");
    }

    LogLease("lease released", connectionId);
    return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new { owned = false }));
  }

  /// <summary>stop_computer_control by a non-owner is an honest refusal naming the lease
  ///     state with action_sent=false (fix round M11): controller_busy stays reserved for
  ///     the takeover race, not for a stop that cannot apply.</summary>
  private BrokerResponse HandleStopComputerControl(int connectionId)
  {
    int? owner = Lease.Owner;
    if (owner != connectionId)
    {
      LogLease("lease release refused", owner, "requester=" + OwnerText(connectionId));
      return BrokerResponse.Fail(
        "invalid_request",
        $"stop_computer_control ignored: this connection does not hold the controller lease (owner=" + OwnerText(owner) + "); nothing was dispatched.",
        "action_sent=false");
    }

    // F5b (fix round 5): the owner's stop answers a REAL receipt so the ACL's
    // StopAsync recognizes it and clears the lease flag - {owned:false} parsed as a
    // success result but never a receipt, leaving the flag stuck on.
    _ = Lease.Release(connectionId);
    LogLease("lease released", connectionId);
    return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new
    {
      action_sent = true,
      dispatch_status = BrokerReceipt.Accepted,
    }));
  }

  /// <summary>capture_app routing (fix round 5, F5a): an error-shaped observer result
  ///     travels as a PROPER error envelope (app_not_found / ambiguous_app / timeout)
  ///     so the client's BrokerErrorMapper translates it - never error-inside-a-200,
  ///     which the ACL would misreport as STALE_STATE.</summary>
  private BrokerResponse CaptureApp(JsonElement? parameters)
  {
    if (Observer.CaptureApp(parameters) is not { } capture)
    {
      return BrokerResponse.Fail("unimplemented", "capture_app arrives with the task 17 native surface.");
    }

    JsonElement captureValue = capture;
    if (captureValue.ValueKind == JsonValueKind.Object
      && captureValue.TryGetProperty("error", out JsonElement errorEl) && errorEl.ValueKind == JsonValueKind.Object
      && errorEl.TryGetProperty("code", out JsonElement codeEl) && codeEl.ValueKind == JsonValueKind.String)
    {
      string code = codeEl.GetString()!;
      string message = errorEl.TryGetProperty("message", out JsonElement messageEl) && messageEl.ValueKind == JsonValueKind.String
        ? messageEl.GetString() ?? string.Empty
        : string.Empty;
      return BrokerResponse.Fail(code, message);
    }

    return BrokerResponse.Ok(capture);
  }

  /// <summary>Re-review resolution contract: ZERO hooks => the REAL NativeInput surface on
  ///     all five (the Program.cs production path). ANY hook => ALL FIVE are required -
  ///     a partial set throws ArgumentException naming the missing hooks (programmer
  ///     error: partial injection is what let wire tests live-fire). No honest-false
  ///     defaults exist in the resolution path. Returns true when any hook was supplied.</summary>
  private static bool RequireCompleteHookSet(InputHooks? hooks)
  {
    bool anyHook = hooks is not null;
    if (!anyHook)
    {
      return false;
    }

    List<string> missing = MissingHooks(hooks!);
    ThrowIfPartialInjection(missing);
    return true;
  }

  /// <summary>A partial set is a programmer error (it silently live-fired wire tests):
  ///     the exception names every missing hook.</summary>
  private static void ThrowIfPartialInjection(List<string> missing)
  {
    if (missing.Count > 0)
    {
      throw new ArgumentException(
        "partial input-hook injection is a programmer error (it silently live-fired wire tests); inject ALL input hooks or none. missing: " + string.Join(", ", missing),
        nameof(missing));
    }
  }

  /// <summary>The names of the hooks absent from an injected set (a full set yields none).</summary>
  private static List<string> MissingHooks(InputHooks hooks)
  {
    // Local aliases keep the resolution contract's ORIGINAL lowercase hook names
    // (nameof output) - the partial-injection message is asserted Ordinal by tests.
    Func<KeyChord, bool>? sendChord = hooks.SendChord;
    Func<string, bool>? sendText = hooks.SendText;
    Func<string, int, int, int, int, bool>? sendDrag = hooks.SendDrag;
    Func<string, int, int, bool>? sendMouseButtonAt = hooks.SendMouseButtonAt;
    Func<string, int, int, int, bool>? sendWheelAt = hooks.SendWheelAt;
    List<string> missing = [];
    if (sendChord is null)
    {
      missing.Add(nameof(sendChord));
    }

    if (sendText is null)
    {
      missing.Add(nameof(sendText));
    }

    if (sendDrag is null)
    {
      missing.Add(nameof(sendDrag));
    }

    if (sendMouseButtonAt is null)
    {
      missing.Add(nameof(sendMouseButtonAt));
    }

    if (sendWheelAt is null)
    {
      missing.Add(nameof(sendWheelAt));
    }

    return missing;
  }

  /// <summary>The input-method envelope (task 16 skeleton): the lease gate, then the
  ///     serialization gate, then task 17's dispatcher performs the physical action.
  ///     On the skeleton every input method answers unimplemented AFTER the gates -
  ///     the gates are the task-16 deliverable; the dispatch is task 17's.</summary>
  private BrokerResponse HandleInputMethod(int id, string method, JsonElement? parameters, int connectionId)
  {
    _ = id;
    if (EnsureLeaseForInput(connectionId) is { } leaseRefusal)
    {
      return leaseRefusal;
    }

    using InputOperation? operation = InputSerializer.TryBegin(method);
    return operation is null
      ? InputBusy(operationOwner: InputSerializer.CurrentMethod)
      : RouteStartedInput(method, operation, parameters);
  }

  /// <summary>The input path's lease gate: an unowned lease is taken by the connection
  ///     driving input; a lease held by another connection is refused with controller_busy
  ///     naming that owner in the same rendering stop uses.</summary>
  private BrokerResponse? EnsureLeaseForInput(int connectionId)
  {
    int? owner = Lease.Owner;
    if (owner == connectionId)
    {
      return null;
    }

    if (owner is null)
    {
      LeaseAcquireResult acquired = Lease.TryAcquire(connectionId);
      if (acquired.Acquired)
      {
        LogLease("lease taken", connectionId, "via=input");
        return null;
      }

      owner = acquired.Owner;
    }

    // M7 contract (spec 4): controller_busy names the owner in BOTH the message and the
    // details string - same format as HandleControllerTakeover's takeover race.
    LogLease("lease refused", owner, "requester=" + OwnerText(connectionId) + " via=input");
    return BrokerResponse.Fail(
      "controller_busy",
      $"another connection holds the controller lease (owner={OwnerText(owner)}); nothing was dispatched.",
      $"owner={OwnerText(owner)}");
  }

  /// <summary>The serialization gate passed: paste routes through its own gate chain;
  ///     every other input method dispatches directly.</summary>
  private BrokerResponse RouteStartedInput(string method, InputOperation operation, JsonElement? parameters) =>
    method == "paste" ? HandlePaste(operation, parameters) : DispatchNonPaste(method, parameters);

  /// <summary>The paste routing (F6/F8 gate closure): paste gates like click for EVERY
  ///     target - the foreground window must already be the target app BEFORE the
  ///     clipboard is touched. The old element-targeted exemption was unenforceable
  ///     (the element op never focused its window), so an ungated paste typed into
  ///     whatever window had focus. A refused paste writes NOTHING to the clipboard
  ///     and dispatches no chord.</summary>
  private BrokerResponse HandlePaste(InputOperation operation, JsonElement? parameters)
  {
    if (InputDispatch.RequireForeground(TargetWindowResolver.Of(parameters), InputDispatch.WantsForeground(parameters)) is { } foregroundRefusal)
    {
      return foregroundRefusal;
    }

    // An element-targeted paste focuses the element first (the type_text F7 pattern)
    // so the delivered text lands in the target field; a focus failure is the honest
    // refusal - nothing dispatched.
    int element = InputRouter.ElementIndex(parameters);
    if (element >= 0)
    {
      BrokerResponse focused = InputDispatch.FocusElement(element);
      if (focused.Error is not null)
      {
        return focused;
      }
    }

    // Targeted delivery (integration opt-in): the text goes to the focused window as
    // messages - the clipboard is never touched and no global chord is injected.
    if (_targetedInput)
    {
      string? text = parameters is { } tp && tp.TryGetProperty("text", out JsonElement textEl)
        && textEl.ValueKind == JsonValueKind.String ? textEl.GetString() : null;
      return text is null
        ? InputRouter.PasteFailure()
        : InputDispatch.PasteTargeted(text);
    }

    return InputRouter.Paste(operation, parameters);
  }

  /// <summary>Every non-paste input method: the element_perform_action action-name
  ///     requirement, then the dispatcher.</summary>
  private BrokerResponse DispatchNonPaste(string method, JsonElement? parameters)
  {
    return method == "element_perform_action" && InputRouter.RequiresActionName(parameters)
      ? BrokerResponse.Fail("invalid_request", "element_perform_action requires params.action_name (string).")
      : InputDispatch.Dispatch(method, parameters);
  }


  /// <summary>The input_busy refusal: nothing dispatched, nothing queued (M7 keeps
  ///     action_sent=false flat in details).</summary>
  private static BrokerResponse InputBusy(string? operationOwner) => BrokerResponse.Fail(
    "input_busy",
    $"another input operation ({operationOwner}) is in flight; nothing was dispatched.",
    "action_sent=false");
}


/// <summary>The default observer: capture methods answer unimplemented until task 17
///     supplies the real walk/capture implementation at composition.</summary>
internal sealed class SkeletonObserver : IBrokerObserver
{
  public JsonElement? ListApplications() => null;

  public JsonElement? ListWindows(JsonElement? parameters) => null;

  public JsonElement? ListMonitors() => null;

  public JsonElement? CaptureApp(JsonElement? parameters) => null;

  public void OnOwnerLost(int ownerConnectionId) { }
}
