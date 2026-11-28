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

/// <summary>The foreground_required refusal text: one pure function every refusal site
///     routes through, so the wording cannot diverge between the precondition, the
///     targeted-delivery gate and the strategy=event gates.</summary>
internal static class ForegroundRefusal
{
  /// <summary>The whole model-facing message. <paramref name="bringForwardOutcome"/> is
  ///     null when no bring-forward was attempted, and otherwise carries what the attempt
  ///     returned; <paramref name="exeName"/> and <paramref name="windowTitle"/> are null
  ///     when the foreground process's identity could not be read.</summary>
  internal static string Message(
    int targetPid,
    int foregroundPid,
    string? exeName,
    string? windowTitle,
    string? bringForwardOutcome = null) =>
    $"the target app (pid {targetPid}) is not the foreground window ({ForegroundClause(foregroundPid, exeName, windowTitle)}); nothing was dispatched. "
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

  private static string ForegroundClause(int pid, string? exeName, string? windowTitle)
  {
    bool hasExe = !string.IsNullOrWhiteSpace(exeName);
    bool hasTitle = !string.IsNullOrWhiteSpace(windowTitle);
    return (hasExe, hasTitle) switch
    {
      (true, true) => $"foreground: pid {pid}, {exeName}, window \"{windowTitle}\"",
      (true, false) => $"foreground: pid {pid}, {exeName}, window title unavailable",
      (false, true) => $"foreground: pid {pid}, window \"{windowTitle}\"",
      _ => $"foreground: pid {pid}, identity unavailable",
    };
  }

  private static string Trim(string message) =>
    message.TrimEnd(' ', '.');
};
