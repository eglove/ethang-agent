using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Input contract of the web_search tool: query mandatory and non-blank, optional
///     maxResults bounded, unknown parameters rejected, timeoutSeconds required at dispatch.
///     </summary>
public class WebSearchInputTests
{
  private static Result<WebSearchInput> Parse(string json) => WebSearchInput.Create(json);

  [Fact]
  public void ValidInput_TrimsQueryAndDefaultsMaxResults()
  {
    Result<WebSearchInput> result = Parse(/*lang=json,strict*/ "{\"query\":\"  RPwD Act 2016  \",\"timeoutSeconds\":30}");
    Assert.True(result.IsSuccess);
    Assert.Equal("RPwD Act 2016", result.Value.Query);
    Assert.Equal(WebSearchInput.DefaultMaxResults, result.Value.MaxResults);
  }

  [Fact]
  public void ExplicitMaxResults_IsHonored()
  {
    Result<WebSearchInput> result = Parse(/*lang=json,strict*/ "{\"query\":\"x\",\"maxResults\":5,\"timeoutSeconds\":30}");
    Assert.True(result.IsSuccess);
    Assert.Equal(5, result.Value.MaxResults);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-1)]
  [InlineData(21)]
  public void MaxResultsOutOfBounds_IsRejected(int count)
  {
    Result<WebSearchInput> result = Parse("{\"query\":\"x\",\"maxResults\":" + count + ",\"timeoutSeconds\":30}");
    Assert.False(result.IsSuccess);
    Assert.Equal(ToolErrorCodes.InvalidParameterValue, result.Error.Code);
  }

  [Fact]
  public void BlankQuery_IsRejected()
  {
    Result<WebSearchInput> result = Parse(/*lang=json,strict*/ "{\"query\":\"   \",\"timeoutSeconds\":30}");
    Assert.False(result.IsSuccess);
    Assert.Equal(ToolErrorCodes.InvalidParameterValue, result.Error.Code);
  }

  [Fact]
  public void MissingQuery_IsRejected()
  {
    Result<WebSearchInput> result = Parse(/*lang=json,strict*/ "{\"timeoutSeconds\":30}");
    Assert.False(result.IsSuccess);
    Assert.Equal(ToolErrorCodes.MissingParameter, result.Error.Code);
  }

  [Fact]
  public void UnknownParameter_IsRejected()
  {
    Result<WebSearchInput> result = Parse(/*lang=json,strict*/ "{\"query\":\"x\",\"engine\":\"bing\",\"timeoutSeconds\":30}");
    Assert.False(result.IsSuccess);
    Assert.Contains("Unknown parameter", result.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void NonStringQuery_IsRejected()
  {
    Result<WebSearchInput> result = Parse(/*lang=json,strict*/ "{\"query\":5,\"timeoutSeconds\":30}");
    Assert.False(result.IsSuccess);
    Assert.Equal(ToolErrorCodes.InvalidParameterType, result.Error.Code);
  }
}
