namespace eThangAgent.HookDomain;

/// <summary>The outcome of running the hooks for one hook point: the messages the hooks
///     posted, in posting order, and the notice lines that describe hooks the runner could
///     not run (an unknown hook point name, a script that failed to compile or threw).</summary>
public sealed record HookRunOutcome(IReadOnlyList<HookMessage> Posted, IReadOnlyList<string> Notices)
{
  /// <summary>An outcome with nothing posted and nothing to report.</summary>
  public static HookRunOutcome Empty { get; } = new([], []);
}
