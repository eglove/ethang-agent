namespace eThangAgent.Workflow.ACL;

/// <summary>Raised at a call boundary when the run has been asked to pause, so the script unwinds
///     without the call it had not yet begun being recorded.
///     <para>IT IS AN EXCEPTION BECAUSE THE SCRIPT IS SYNCHRONOUS. A pause that blocked the call
///     boundary would hold a pool thread for as long as the pause lasted, and a script blocked
///     inside its own frame cannot be resumed by re-running it - which is exactly what a resume
///     does. Unwinding leaves the journal exactly as the last settled call left it, so the
///     resume replays from there.</para>
///     <para>IT IS NEVER A STEP FAILURE. The replay engine raises it before it records anything,
///     so a paused run has no failed row for the call it never ran.</para></summary>
public sealed class WorkflowPausedException : Exception
{
  /// <summary>The message every pause carries.</summary>
  public const string PausedMessage =
      "the run was paused at a call boundary; resume it to continue.";

  /// <summary>A pause with the standard message.</summary>
  public WorkflowPausedException() : base(PausedMessage)
  {
  }

  /// <summary>A pause with a caller's message.</summary>
  /// <param name="message">What to say instead.</param>
  public WorkflowPausedException(string message) : base(message)
  {
  }

  /// <summary>A pause carrying a cause.</summary>
  /// <param name="message">What to say.</param>
  /// <param name="innerException">What caused it.</param>
  public WorkflowPausedException(string message, Exception innerException)
      : base(message, innerException)
  {
  }
}
