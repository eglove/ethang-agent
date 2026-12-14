using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>A FOREGROUND_REQUIRED refusal tells the caller what it is competing with: the
///     foreground process's pid, its executable file name, and its main window title. The
///     wording lives in one pure function so the six refusal sites cannot diverge, and the
///     identity read is a seam so a dead process is an expected case rather than a crash.</summary>
public class ForegroundRefusalTests
{
  private const int TargetPid = 1234;
  private const int Foreground = 58728;
  private const string Exe = "chrome.exe";
  private const string Title = "New Tab - Google Chrome";
  private const string QuotedTitle = "\u0022" + Title + "\u0022";

  [Fact]
  public void Message_NamesTheForegroundPidExeAndWindowTitle()
  {
    string message = ForegroundRefusal.Message(TargetPid, 0, new ForegroundWindow(Foreground, 0, Exe, Title));

    Assert.Equal(
      "the target app (pid 1234) is not the foreground window (foreground: pid 58728, chrome.exe, window " + QuotedTitle + "); nothing was dispatched. "
      + "Keyboard and pointer input reaches whatever window holds focus, so this action would have landed elsewhere. "
      + "Pass foreground=true to bring the target forward first, or focus it yourself. "
      + "If nothing can give this window focus, the actions that need none still work on it: "
      + "observe, set_value, select_option, check and uncheck are window-targeted accessibility operations and need no foreground. "
      + "Only typing, clicking, dragging and scrolling do.",
      message);
  }

  /// <summary>The refusal names the path that needs no foreground, because an unattended run
  ///     cannot apply 'focus it yourself'. Measured on a live desktop: four activation
  ///     mechanisms - plain SetForegroundWindow, AttachThreadInput against the foreground
  ///     thread, against the target thread, and SetWindowPos - all left the foreground
  ///     unchanged, so the tool cannot promise it can move a window it does not own.</summary>
  [Fact]
  public void Message_NamesTheActionsThatNeedNoForeground()
  {
    string message = ForegroundRefusal.Message(TargetPid, 0, new ForegroundWindow(Foreground, 0, Exe, Title));

    Assert.Contains("set_value, select_option, check and uncheck", message, StringComparison.Ordinal);
    Assert.Contains("need no foreground", message, StringComparison.Ordinal);
    Assert.Contains("Only typing, clicking, dragging and scrolling do.", message, StringComparison.Ordinal);
  }

  [Fact]
  public void Message_StatesTheBringForwardAttemptAndWhatItReturned()
  {
    BrokerResponse attempt = BrokerResponse.Fail("action_unavailable", "foreground=true was requested but no bring-forward surface is wired; nothing was dispatched.");

    string message = ForegroundRefusal.Message(TargetPid, 0, new ForegroundWindow(Foreground, 0, Exe, Title), ForegroundRefusal.AttemptOutcome(attempt));

    Assert.Contains("Bringing it forward was attempted and returned action_unavailable: foreground=true was requested but no bring-forward surface is wired; nothing was dispatched", message, StringComparison.Ordinal);
    Assert.DoesNotContain("Pass foreground=true", message, StringComparison.Ordinal);
  }

  [Fact]
  public void Message_WithNoIdentity_DegradesToThePidAndInventsNoExeName()
  {
    string message = ForegroundRefusal.Message(TargetPid, 0, new ForegroundWindow(Foreground, 0, null, null));

    Assert.Contains("foreground: pid 58728, identity unavailable", message, StringComparison.Ordinal);
    Assert.DoesNotContain(".exe", message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void Message_WithOnlyAnExeName_SaysTheTitleWasUnavailable()
  {
    string message = ForegroundRefusal.Message(TargetPid, 0, new ForegroundWindow(Foreground, 0, Exe, null));

    Assert.Contains("foreground: pid 58728, chrome.exe, window title unavailable", message, StringComparison.Ordinal);
  }

  [Fact]
  public void AttemptOutcome_WhenTheAttemptReportedNoRefusal_SaysSo() =>
    Assert.Equal("reported no refusal, yet the target is still not foreground", ForegroundRefusal.AttemptOutcome(null));

  [Fact]
  public void Read_WhenTheLookupThrows_TreatsTheIdentityAsUnavailable()
  {
    ForegroundIdentity identity = ForegroundRefusal.Read(_ => throw new InvalidOperationException("the process exited"), Foreground);

    Assert.True(identity.IsUnavailable);
    Assert.Null(identity.ExeName);
    Assert.Null(identity.WindowTitle);
  }

  [Fact]
  public void Read_WhenTheLookupReturnsNull_TreatsTheIdentityAsUnavailable() =>
    Assert.True(ForegroundRefusal.Read(_ => null, Foreground).IsUnavailable);

  [Fact]
  public void Read_WhenNoPidIsNamed_DoesNotConsultTheLookup()
  {
    bool consulted = false;
    ForegroundIdentity identity = ForegroundRefusal.Read(_ =>
    {
      consulted = true;
      return new ForegroundIdentity(Exe, Title);
    }, 0);

    Assert.False(consulted);
    Assert.True(identity.IsUnavailable);
  }

  [Fact]
  public void Dispatch_WithAThrowingIdentityLookup_StillRefusesForegroundRequired()
  {
    InputDispatch dispatch = Dispatch(_ => throw new InvalidOperationException("the process exited between the read and the lookup"));

    BrokerResponse reply = dispatch.Dispatch("click", ClickParams());

    Assert.Equal("foreground_required", reply.Error?.Code);
    Assert.Equal("action_sent=false", reply.Error?.Details);
    Assert.Contains("foreground: pid 58728, identity unavailable", reply.Error?.Message, StringComparison.Ordinal);
    Assert.Equal(0, dispatch.ClickCalls);
  }

  [Fact]
  public void Dispatch_WithAnIdentity_NamesTheCompetingProcess()
  {
    InputDispatch dispatch = Dispatch(pid => pid == Foreground ? new ForegroundIdentity(Exe, Title) : null);

    BrokerResponse reply = dispatch.Dispatch("click", ClickParams());

    Assert.Equal("foreground_required", reply.Error?.Code);
    Assert.Equal("action_sent=false", reply.Error?.Details);
    Assert.Contains("pid 58728", reply.Error?.Message, StringComparison.Ordinal);
    Assert.Contains(Exe, reply.Error?.Message, StringComparison.Ordinal);
    Assert.Contains(Title, reply.Error?.Message, StringComparison.Ordinal);
    Assert.Equal(0, dispatch.ClickCalls);
  }

  [Fact]
  public void EveryRefusalSite_KeepsTheCodeAndActionSentFalse()
  {
    InputDispatch dispatch = Dispatch(_ => new ForegroundIdentity(Exe, Title), targeted: true);

    BrokerResponse[] refusals =
    [
      dispatch.RequireForeground(new WindowTarget(TargetPid, 0), bringForward: false)!.Value,
      dispatch.Click(ClickParams(strategy: "event"), targetPid: TargetPid),
      dispatch.Scroll(ScrollParams(), targetPid: TargetPid),
      dispatch.Drag(DragParams(), targetPid: TargetPid),
      dispatch.Dispatch("press_key", KeyParams()),
      dispatch.Dispatch("type_text", TypeParams()),
    ];

    Assert.All(refusals, refusal =>
    {
      Assert.Equal("foreground_required", refusal.Error?.Code);
      Assert.Equal("action_sent=false", refusal.Error?.Details);
      Assert.Contains("foreground: pid 58728, chrome.exe, window " + QuotedTitle, refusal.Error?.Message, StringComparison.Ordinal);
    });
  }

  [Fact]
  public void BringForwardAttemptThatFails_StatesTheAttemptAndItsReason()
  {
    InputDispatch dispatch = Dispatch(
      _ => new ForegroundIdentity(Exe, Title),
      bringForward: _ => BrokerResponse.Fail("action_unavailable", "no bring-forward surface is wired", "action_sent=false"));

    BrokerResponse? reply = dispatch.RequireForeground(new WindowTarget(TargetPid, 0), bringForward: true);

    Assert.Equal("foreground_required", reply?.Error?.Code);
    Assert.Equal("action_sent=false", reply?.Error?.Details);
    Assert.Contains("Bringing it forward was attempted and returned action_unavailable: no bring-forward surface is wired", reply?.Error?.Message, StringComparison.Ordinal);
    Assert.Contains(Exe, reply?.Error?.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void BringForwardAttemptThatReportsNoRefusalButLeavesTheTargetBehind_SaysSo()
  {
    InputDispatch dispatch = Dispatch(_ => new ForegroundIdentity(Exe, Title), bringForward: _ => null);

    BrokerResponse? reply = dispatch.RequireForeground(new WindowTarget(TargetPid, 0), bringForward: true);

    Assert.Equal("foreground_required", reply?.Error?.Code);
    Assert.Contains("Bringing it forward was attempted and reported no refusal, yet the target is still not foreground", reply?.Error?.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void BringForwardWithNoWindowForThePid_KeepsTheAppNotFoundRefusal()
  {
    InputDispatch dispatch = Dispatch(
      _ => new ForegroundIdentity(Exe, Title),
      bringForward: _ => BrokerResponse.Fail("app_not_found", "no visible window belongs to pid 1234; nothing was dispatched.", "action_sent=false"));

    BrokerResponse? reply = dispatch.RequireForeground(new WindowTarget(TargetPid, 0), bringForward: true);

    Assert.Equal("app_not_found", reply?.Error?.Code);
  }

  private static InputDispatch Dispatch(
    Func<int, ForegroundIdentity?> identity,
    Func<WindowTarget, BrokerResponse?>? bringForward = null,
    bool targeted = false) =>
    new(new InputDispatchServices(
      () => Foreground,
      FakeConnectionFactory.InertHooks(),
      DoubleBacked: true,
      Targeted: targeted,
      BringForward: bringForward,
      ForegroundIdentity: identity,
      ForegroundWindow: () => 0,
      WindowForPid: _ => 0));

  private static JsonElement ClickParams(string? strategy = null) =>
    JsonSerializer.SerializeToElement(new
    {
      strategy,
      x = 10,
      y = 10,
      app_ref = new { pid = TargetPid },
    });

  private static JsonElement ScrollParams() =>
    JsonSerializer.SerializeToElement(new
    {
      strategy = "event",
      x = 10,
      y = 10,
      scroll_direction = "down",
      app_ref = new { pid = TargetPid },
    });

  private static JsonElement DragParams() =>
    JsonSerializer.SerializeToElement(new
    {
      strategy = "event",
      from_x = 1,
      from_y = 2,
      to_x = 3,
      to_y = 4,
      app_ref = new { pid = TargetPid },
    });

  private static JsonElement KeyParams() =>
    JsonSerializer.SerializeToElement(new
    {
      key = "x",
      strategy = "event",
      app_ref = new { pid = TargetPid },
    });

  private static JsonElement TypeParams() =>
    JsonSerializer.SerializeToElement(new
    {
      text = "hi",
      app_ref = new { pid = TargetPid },
    });
};
