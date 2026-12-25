using CsCheck;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>Property tests for the experiment tool's strict argument parser: arbitrary text in,
///     never an exception, and a success always carries the fields the action requires.</summary>
[Trait("Category", "Property")]
public class ExperimentInputPropertyTests
{
  [Fact]
  public void Create_ArbitraryText_NeverThrows()
  {
    Gen.String.Sample(json =>
    {
      Result<ExperimentInput> result = ExperimentInput.Create(json);
      Assert.True(result.IsSuccess || result.Error is not null);
    });
  }

  [Fact]
  public void Create_Success_AlwaysCarriesASlugAndADefinedAction()
  {
    Gen.String.Sample(json =>
    {
      Result<ExperimentInput> result = ExperimentInput.Create(json);
      Assert.True(!result.IsSuccess
          || (!string.IsNullOrWhiteSpace(result.Value.Slug) && Enum.IsDefined(result.Value.Action)));
    });
  }
}
