using eThangAgent.ModelDomain;

namespace eThangAgent.Local.ACL;

/// <summary>Translates the chat-completions wire's finish vocabulary to the harness's.
///     <para>AN UNRECOGNISED VALUE IS <see cref="FinishReason.Unknown"/>, never a guess: a
///     server that invents a reason has told us nothing about why the response ended, and
///     reporting it as a normal stop would hide a truncation.</para></summary>
internal static class LocalFinishReason
{
  /// <summary>The harness's reason for one wire value, or
  ///     <see cref="FinishReason.Unknown"/> when the wire named none this build knows.</summary>
  /// <param name="wire">The wire value, or null.</param>
  public static FinishReason Of(string? wire) => wire switch
  {
    "stop" => FinishReason.Stop,
    "length" => FinishReason.Length,
    "tool_calls" => FinishReason.ToolCalls,
    "content_filter" => FinishReason.ContentFilter,
    _ => FinishReason.Unknown,
  };
}
