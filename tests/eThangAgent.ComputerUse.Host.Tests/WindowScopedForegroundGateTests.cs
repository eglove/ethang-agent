using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>The foreground gate compares the WINDOW the action aims at, not only the process it
///     belongs to: an app with several windows can hold the foreground with one of them while
///     the action is aimed at another, and a pid-only comparison lets that click through. The
///     refusal names both windows, so the caller can see it aimed at the wrong one.</summary>
public class WindowScopedForegroundGateTests
{
  private const int Pid = 20356;
  private const int TargetWindow = 0xBBB;
  private const int ForegroundWindow = 0xAAA;

  private static JsonElement ClickParams(bool foreground = false) =>
      JsonSerializer.SerializeToElement(new
      {
        x = 500,
        y = 600,
        foreground,
        app_ref = new { pid = Pid, window_id = TargetWindow },
      });

  private static InputDispatch Dispatch(List<KeyChord> sent, WindowTarget? target,
      nint foregroundWindow, Func<WindowTarget, BrokerResponse?>? bringForward = null) =>
      new(new InputDispatchServices(
          () => Pid,
          new InputHooks(SendChord: chord =>
          {
            sent.Add(chord);
            return true;
          }, SendMouseButtonAt: (_, _, _) => true),
          DoubleBacked: true,
          BringForward: bringForward,
          ForegroundIdentity: _ => new ForegroundIdentity("chrome.exe", "Lab Guide - Google Chrome"),
          ForegroundWindow: () => foregroundWindow,
          WindowForPid: _ => TargetWindow,
          TargetWindow: _ => target));

  /// <summary>A click aimed at one window of an app whose OTHER window holds the foreground is
  ///     refused, and the refusal names both windows: the one the action aimed at and the one
  ///     that actually holds the foreground.</summary>
  [Fact]
  public void Click_OnASecondWindowOfTheForegroundProcess_IsRefused_NamingBothWindows()
  {
    List<KeyChord> sent = [];
    InputDispatch dispatch = Dispatch(sent, new WindowTarget(Pid, TargetWindow), ForegroundWindow);

    BrokerResponse reply = dispatch.Dispatch("click", ClickParams());

    Assert.Equal("foreground_required", reply.Error?.Code);
    Assert.Equal("action_sent=false", reply.Error?.Details);
    Assert.Equal(0, dispatch.ClickCalls);
    string message = reply.Error?.Message ?? string.Empty;
    Assert.Contains($"the target window (pid {Pid}, id {TargetWindow})", message, StringComparison.Ordinal);
    Assert.Contains($"foreground: pid {Pid}, id {ForegroundWindow}", message, StringComparison.Ordinal);
    Assert.Contains("Lab Guide - Google Chrome", message, StringComparison.Ordinal);
  }

  /// <summary>The same click aimed at the window that DOES hold the foreground passes the gate,
  ///     so the fix refuses only the case that was landing in the wrong place.</summary>
  [Fact]
  public void Click_OnTheWindowThatHoldsTheForeground_PassesTheGate()
  {
    List<KeyChord> sent = [];
    InputDispatch dispatch = Dispatch(sent, new WindowTarget(Pid, TargetWindow), TargetWindow);

    BrokerResponse reply = dispatch.Dispatch("click", ClickParams());

    Assert.Null(reply.Error);
    Assert.Equal(1, dispatch.ClickCalls);
  }

  /// <summary>Bring-forward receives the window the caller named, not the app's first visible
  ///     window: the activation has to surface the window the action is aimed at.</summary>
  [Fact]
  public void BringForward_IsAskedForTheNamedWindow_NotTheAppsFirstWindow()
  {
    List<KeyChord> sent = [];
    List<WindowTarget> asked = [];
    InputDispatch dispatch = Dispatch(sent, new WindowTarget(Pid, TargetWindow), 0,
        target =>
        {
          asked.Add(target);
          return BrokerResponse.Fail("foreground_required", "would not come to the foreground", "action_sent=false");
        });

    BrokerResponse reply = dispatch.Dispatch("click", ClickParams(foreground: true));

    Assert.Equal("foreground_required", reply.Error?.Code);
    WindowTarget only = Assert.Single(asked);
    Assert.Equal(TargetWindow, only.Handle);
    Assert.Equal(Pid, only.Pid);
  }

  /// <summary>A target named only by its pid resolves to the app's first visible window, and
  ///     the gate compares THAT window's handle: the pid alone no longer stands for the app.
  ///     </summary>
  [Fact]
  public void Click_OnAPidOnlyTarget_ComparesTheResolvedWindowsHandle()
  {
    List<KeyChord> sent = [];
    InputDispatch dispatch = Dispatch(sent, new WindowTarget(Pid, 0), ForegroundWindow);

    BrokerResponse reply = dispatch.Dispatch("click", ClickParams());

    Assert.Equal("foreground_required", reply.Error?.Code);
    Assert.Contains($"the target window (pid {Pid}, id {TargetWindow})", reply.Error?.Message ?? string.Empty,
        StringComparison.Ordinal);
  }
}
