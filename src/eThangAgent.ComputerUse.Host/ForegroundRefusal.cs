namespace eThangAgent.ComputerUse.Host;

/// <summary>The identity of the process that holds the foreground: its executable file
///     name and its main window title. Both are nullable because a process that exited
///     between the foreground read and this lookup has neither - the refusal degrades to
///     the pid rather than inventing a name.</summary>
public sealed record ForegroundIdentity(string? ExeName, string? WindowTitle)
{
  /// <summary>True when neither fact could be read, so the refusal states the identity
  ///     was unavailable instead of naming an empty process.</summary>
  public bool IsUnavailable =>
    string.IsNullOrWhiteSpace(ExeName) && string.IsNullOrWhiteSpace(WindowTitle);

  /// <summary>The identity a failed lookup yields: no name, no title.</summary>
  public static ForegroundIdentity Unavailable { get; } = new(null, null);
};

/// <summary>The window that holds the foreground, as a refusal names it: its process, its
///     window handle, and the process identity when it could be read. The handle is what tells
///     two windows of one process apart, which is the case a pid-only comparison cannot see.</summary>
public sealed record ForegroundWindow(int Pid, nint Handle, string? ExeName, string? WindowTitle);

/// <summary>The foreground_required refusal text: one pure function every refusal site
///     routes through, so the wording cannot diverge between the precondition, the
///     targeted-delivery gate and the strategy=event gates.</summary>
internal static class ForegroundRefusal
{
  /// <summary>The whole model-facing message: the window the action aimed at, and the window
  ///     that holds the foreground. <paramref name="targetWindow"/> is 0 when the caller named
  ///     no window, and <paramref name="bringForwardOutcome"/> is null when no bring-forward
  ///     was attempted and otherwise carries what the attempt returned.</summary>
  internal static string Message(
    int targetPid,
    nint targetWindow,
    ForegroundWindow foreground,
    string? bringForwardOutcome = null) =>
    $"{TargetClause(targetPid, targetWindow)} is not the foreground window ({ForegroundClause(foreground)}); nothing was dispatched. "
    + (bringForwardOutcome is null
      ? ""
      : $"Bringing it forward was attempted and {bringForwardOutcome}. ")
    + "Keyboard and pointer input reaches whatever window holds focus, so this action would have landed elsewhere. "
    + (bringForwardOutcome is null
      ? "Pass foreground=true to bring the target forward first, or focus it yourself."
      : "Focus the window yourself, or close or minimize whatever holds the foreground.")
    + " If nothing can give this window focus, the actions that need none still work on it: "
    + "observe, set_value, select_option, check and uncheck are window-targeted accessibility operations and need no foreground. "
    + "Only typing, clicking, dragging and scrolling do.";

  /// <summary>What a bring-forward attempt returned, as a sentence fragment: the
  ///     refusal's own code and reason, or the fact that it reported no refusal yet the
  ///     target is still not foreground.</summary>
  internal static string AttemptOutcome(BrokerResponse? refusal) =>
    refusal?.Error is { } error
      ? $"returned {error.Code}: {Trim(error.Message)}"
      : "reported no refusal, yet the target is still not foreground";

  /// <summary>The identity read, with the failure modes of a dead process folded into
  ///     <see cref="ForegroundIdentity.Unavailable"/>: a lookup that throws must never
  ///     replace the refusal the caller was about to make.</summary>
  internal static ForegroundIdentity Read(Func<int, ForegroundIdentity?>? read, int pid)
  {
    if (read is null || pid <= 0)
    {
      return ForegroundIdentity.Unavailable;
    }

    try
    {
      return read(pid) ?? ForegroundIdentity.Unavailable;
    }
#pragma warning disable CA1031 // Do not catch general exception types
    // A process that exited between the foreground read and this lookup is an expected
    // case, and the refusal it feeds must still be produced.
    catch (Exception)
    {
      return ForegroundIdentity.Unavailable;
    }
#pragma warning restore CA1031
  }

  /// <summary>The target clause: the window when one was resolved, the process alone when
  ///     the caller named no window.</summary>
  private static string TargetClause(int pid, nint window) =>
    window != 0
      ? $"the target window (pid {pid}, id {window})"
      : $"the target app (pid {pid})";

  /// <summary>The competing window: its process, its window handle when one is known, and the
  ///     process identity when it could be read.</summary>
  private static string ForegroundClause(ForegroundWindow foreground)
  {
    bool hasExe = !string.IsNullOrWhiteSpace(foreground.ExeName);
    bool hasTitle = !string.IsNullOrWhiteSpace(foreground.WindowTitle);
    string id = foreground.Handle != 0 ? $", id {foreground.Handle}" : string.Empty;
    return (hasExe, hasTitle) switch
    {
      (true, true) => $"foreground: pid {foreground.Pid}{id}, {foreground.ExeName}, window \"{foreground.WindowTitle}\"",
      (true, false) => $"foreground: pid {foreground.Pid}{id}, {foreground.ExeName}, window title unavailable",
      (false, true) => $"foreground: pid {foreground.Pid}{id}, window \"{foreground.WindowTitle}\"",
      _ => $"foreground: pid {foreground.Pid}{id}, identity unavailable",
    };
  }

  private static string Trim(string message) =>
    message.TrimEnd(' ', '.');
};
