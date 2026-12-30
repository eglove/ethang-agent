namespace eThangAgent.ModelDomain.Tests;

/// <summary>How a session's ordered model list is walked across turns: Priority starts every
///     turn at the head, Round Robin continues the rotation from the entry the previous turn
///     finished on. The enum's presentation and stored-name reading live beside it so the
///     picker, the store, and the API agree on one vocabulary.</summary>
public class ModelListModeTests
{
  [Fact]
  public void All_OffersPriorityThenRoundRobin()
      => Assert.Equal([ModelListMode.Priority, ModelListMode.RoundRobin], ModelListModes.All);

  [Fact]
  public void All_CoversEveryEnumMember()
      => Assert.Equal(Enum.GetValues<ModelListMode>().Length, ModelListModes.All.Count);

  [Fact]
  public void Describe_NamesEachModeAsThePickerShowsIt()
  {
    Assert.Equal("Priority", ModelListModes.Describe(ModelListMode.Priority));
    Assert.Equal("Round Robin", ModelListModes.Describe(ModelListMode.RoundRobin));
  }

  [Fact]
  public void Describe_RefusesAMemberThisBuildDoesNotKnow()
  {
    ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(
        () => ModelListModes.Describe((ModelListMode)99));

    Assert.Contains("Every model list mode must state its own name", thrown.Message,
        StringComparison.Ordinal);
  }

  [Theory]
  [InlineData("Priority", ModelListMode.Priority)]
  [InlineData("RoundRobin", ModelListMode.RoundRobin)]
  [InlineData("roundrobin", ModelListMode.RoundRobin)]
  [InlineData("  priority  ", ModelListMode.Priority)]
  public void TryParseName_ReadsAStoredModeName_CaseInsensitively(string stated,
      ModelListMode expected)
  {
    Assert.True(ModelListModes.TryParseName(stated, out ModelListMode mode));
    Assert.Equal(expected, mode);
  }

  [Theory]
  [InlineData("Round Robin")]
  [InlineData("Random")]
  [InlineData("2")]
  [InlineData("")]
  [InlineData("   ")]
  [InlineData(null)]
  public void TryParseName_RefusesAnythingElse(string? stated)
      => Assert.False(ModelListModes.TryParseName(stated, out _));
}
