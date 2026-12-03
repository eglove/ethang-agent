namespace eThangAgent.WorkflowDomain.Tests;

public class WorkflowSessionRequestTests
{
  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void ABlankPrompt_IsRefusedNamingTheField(string? prompt)
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowSessionRequest.New(prompt, "label", null, null));
    Assert.Contains("prompt", refusal.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public void ABlankLabel_IsRefusedNamingTheField()
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowSessionRequest.New("do it", "  ", null, null));
    Assert.Contains("label", refusal.Message, StringComparison.OrdinalIgnoreCase);
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-2)]
  public void AConcurrencyBelowOne_IsRefusedNamingTheValue(int maxConcurrency)
  {
    WorkflowInputException refusal = Assert.Throws<WorkflowInputException>(
        () => WorkflowSessionRequest.New("do it", "label", null, maxConcurrency));
    Assert.Contains(maxConcurrency.ToString(System.Globalization.CultureInfo.InvariantCulture),
        refusal.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void AConcurrencyOfOne_IsOneSessionAtATime()
  {
    WorkflowSessionRequest request = WorkflowSessionRequest.New("do it", "label", null, 1);
    Assert.Equal(1, request.MaxConcurrency);
  }

  [Fact]
  public void AnUnsetConcurrency_TakesTheDocumentedDefault()
  {
    WorkflowSessionRequest request = WorkflowSessionRequest.New("do it", "label", null, null);
    Assert.Equal(WorkflowDefinition.DefaultMaxConcurrency, request.MaxConcurrency);
  }

  [Fact]
  public void ARequest_CarriesThePredecessorSession()
  {
    WorkflowSessionRequest request = WorkflowSessionRequest.New("do it", "label", "s0", 2);
    Assert.Equal("s0", request.PredecessorSessionId);
    Assert.Equal(2, request.MaxConcurrency);
  }
}
