namespace eThangAgent.AgentDomain;

/// <summary>The two fragment kinds a stream-liveness stamp names, so a watchdog can tell a long
///     reasoning pass from a long answer without reading either.</summary>
public static class StreamFragmentKinds
{
  /// <summary>A text fragment reached an observer.</summary>
  public const string Content = "content";

  /// <summary>A reasoning fragment reached an observer.</summary>
  public const string Reasoning = "reasoning";
}
