namespace eThangAgent.ModelDomain.Tests;

/// <summary>A model server the user runs on their own machine is a vendor like any other: it
///     serves models, it is selected per entry, and every surface that names a vendor must name
///     it. Its id is the vocabulary's own, so a selection entry written today still resolves
///     after a restart.</summary>
public class ModelVendorsLocalTests
{
  [Fact]
  public void Local_IsAVendorThisBuildKnows()
  {
    Assert.Contains(ModelVendors.Local, ModelVendors.All);
    Assert.True(ModelVendors.IsKnown(ModelVendors.Local));
  }

  [Fact]
  public void Local_RendersAsItsOwnName_NotItsRawId()
      => Assert.Equal("Local server", ModelVendors.DisplayName(ModelVendors.Local));

  [Fact]
  public void TheVendorList_OffersEachVendorOnce()
      => Assert.Equal(ModelVendors.All.Count, ModelVendors.All.Distinct(StringComparer.Ordinal).Count());
}
