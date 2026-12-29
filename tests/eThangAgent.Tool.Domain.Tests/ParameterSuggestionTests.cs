using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Unknown-parameter errors teach the right name: a near-miss parameter gets a
///     did-you-mean naming the closest allowed parameter, an unrelated one stays bare.</summary>
public class ParameterSuggestionTests
{
  [Theory]
  [InlineData("timeout", "timeoutSeconds")]
  [InlineData("timeoutSecond", "timeoutSeconds")]
  [InlineData("pathh", "path")]
  [InlineData("overwrit", "overwrite")]
  public void Suggest_NamesTheClosestAllowedParameter(string unknown, string expected)
      => Assert.Equal(expected, ToolArguments.Suggest(unknown, ["timeoutSeconds", "path", "overwrite", "startLine", "endLine", "force"]));

  [Fact]
  public void Suggest_UnrelatedName_ReturnsNull()
      => Assert.Null(ToolArguments.Suggest("zebra", ["path", "timeoutSeconds", "overwrite"]));

  [Fact]
  public void DescribeUnknown_SuggestsPerUnknown()
  {
    string text = ToolArguments.DescribeUnknown(["timeout"], ["path", "timeoutSeconds"]);

    Assert.Equal("timeout (did you mean 'timeoutSeconds'?)", text);
  }

  [Fact]
  public void ExecToolInput_TimeoutParameter_SuggestsTimeoutSeconds()
  {
    Result<ExecToolInput> result = ExecToolInput.Create(/*lang=json,strict*/ "{\"timeout\":30,\"title\":\"t\",\"program\":\"return 1;\"}");

    Assert.False(result.IsSuccess);
    Assert.Equal("UnknownParameter", result.Error.Code);
    Assert.Contains("did you mean 'timeoutSeconds'?", result.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void ReadToolInput_UnknownParameter_SuggestsClosestAllowed()
  {
    Result<ReadToolInput> result = ReadToolInput.Create(/*lang=json,strict*/ "{\"path\":\"a.txt\",\"timeout\":30}");

    Assert.False(result.IsSuccess);
    Assert.Contains("did you mean 'timeoutSeconds'?", result.Error.Message, StringComparison.Ordinal);
  }
}
