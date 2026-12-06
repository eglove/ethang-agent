using eThangAgent.ModelDomain;

namespace eThangAgent.Local.ACL.Tests;

/// <summary>The wire's finish vocabulary translated to the harness's. An unrecognised value is
///     <see cref="FinishReason.Unknown"/> rather than a guess: a server that invents a reason
///     has told us nothing about why the response ended.</summary>
public class LocalFinishReasonTests
{
  [Theory]
  [InlineData("stop", FinishReason.Stop)]
  [InlineData("length", FinishReason.Length)]
  [InlineData("tool_calls", FinishReason.ToolCalls)]
  [InlineData("content_filter", FinishReason.ContentFilter)]
  [InlineData("something_new", FinishReason.Unknown)]
  [InlineData(null, FinishReason.Unknown)]
  public void TheWireValue_IsTranslatedOrReportedUnknown(string? wire, FinishReason expected)
      => Assert.Equal(expected, LocalFinishReason.Of(wire));
}
