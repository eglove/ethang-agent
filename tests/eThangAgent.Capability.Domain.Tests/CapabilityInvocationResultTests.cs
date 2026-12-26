using eThangAgent.CapabilityDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.Capability.Domain.Tests;

/// <summary>One dispatch's outcome: the text, the error flag, and the images the action
///     attached — never null, so a caller concatenates without a guard.</summary>
public class CapabilityInvocationResultTests
{
  private static readonly ToolResultImage Image = new("image/png", Convert.ToBase64String([1, 2, 3]));

  [Fact]
  public void Ok_CarriesTheContent_AndNoError()
  {
    CapabilityInvocationResult result = CapabilityInvocationResult.Ok("done");

    Assert.Equal("done", result.Content);
    Assert.False(result.IsError);
    Assert.Empty(result.Images);
  }

  [Fact]
  public void Ok_WithImages_CarriesThem()
  {
    CapabilityInvocationResult result = CapabilityInvocationResult.Ok("done", [Image]);

    Assert.False(result.IsError);
    Assert.Equal(Image, Assert.Single(result.Images));
  }

  [Fact]
  public void Fail_CarriesTheContent_AndTheErrorFlag()
  {
    CapabilityInvocationResult result = CapabilityInvocationResult.Fail("boom");

    Assert.Equal("boom", result.Content);
    Assert.True(result.IsError);
    Assert.Empty(result.Images);
  }

  [Fact]
  public void Fail_WithImages_CarriesThem()
  {
    CapabilityInvocationResult result = CapabilityInvocationResult.Fail("boom", [Image]);

    Assert.True(result.IsError);
    Assert.Equal(Image, Assert.Single(result.Images));
  }

  [Fact]
  public void Images_Absent_ReadsAsEmpty_NotNull()
  {
    CapabilityInvocationResult result = new("done", false, Images: null);

    Assert.NotNull(result.Images);
    Assert.Empty(result.Images);
  }
}
