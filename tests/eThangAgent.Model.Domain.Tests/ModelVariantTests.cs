namespace eThangAgent.ModelDomain.Tests;

/// <summary>The four routing variants the model domain offers (Standard, Nitro, Floor,
///     Cheapest): the one model-selection decision the picker still asks. Two travel as
///     MODEL-ID SUFFIXES the provider itself routes on; Cheapest has no suffix and rides the
///     request body instead.
///     <para>WHY THE ID AND NOT A ROUTING OBJECT: OpenRouter documents <c>:nitro</c> and
///     <c>:floor</c> as suffixes on the model id - "Append :nitro to any model ID" - and the
///     suffix is what sorts the endpoint pool by throughput (admitting priority-tier
///     endpoints) or by price (admitting flex-tier endpoints). Standard appends nothing, which
///     is exactly the provider's own routing and therefore the pre-existing behaviour.
///     </para></summary>
public class ModelVariantTests
{
  [Fact]
  public void Standard_LeavesTheModelIdAlone()
      => Assert.Equal("alpha/model", ModelVariants.ApplyTo(ModelVariant.Standard, "alpha/model"));

  [Fact]
  public void Nitro_AppendsTheDocumentedSuffix()
      => Assert.Equal("alpha/model:nitro", ModelVariants.ApplyTo(ModelVariant.Nitro, "alpha/model"));

  [Fact]
  public void Floor_AppendsTheDocumentedSuffix()
      => Assert.Equal("alpha/model:floor", ModelVariants.ApplyTo(ModelVariant.Floor, "alpha/model"));

  [Fact]
  public void ApplyTo_IsIdempotent_SoAReappliedVariantCannotDoubleTheSuffix()
      => Assert.Equal("alpha/model:nitro", ModelVariants.ApplyTo(ModelVariant.Nitro, "alpha/model:nitro"));

  [Fact]
  public void SwitchingVariant_ReplacesThePreviousSuffixRatherThanStacking()
      => Assert.Equal("alpha/model:floor", ModelVariants.ApplyTo(ModelVariant.Floor, "alpha/model:nitro"));

  [Fact]
  public void BaseOf_StripsTheVariant_SoTheCatalogIsKeyedOnTheRealModel()
  {
    Assert.Equal("alpha/model", ModelVariants.BaseOf("alpha/model:nitro"));
    Assert.Equal("alpha/model", ModelVariants.BaseOf("alpha/model:floor"));
    Assert.Equal("alpha/model", ModelVariants.BaseOf("alpha/model"));
  }

  [Fact]
  public void FromModelId_ReadsTheVariantBackOut()
  {
    Assert.Equal(ModelVariant.Nitro, ModelVariants.FromModelId("alpha/model:nitro"));
    Assert.Equal(ModelVariant.Floor, ModelVariants.FromModelId("alpha/model:floor"));
    Assert.Equal(ModelVariant.Standard, ModelVariants.FromModelId("alpha/model"));
  }

  [Fact]
  public void AColonThatIsNotAVariant_IsPartOfTheModelId_NotAVariantSuffix()
  {
    // Real catalog ids carry colons of their own - pricing suffixes like ':free' are not
    // routing variants. Only the two documented routing suffixes may be consumed, and only as
    // the trailing segment.
    Assert.Equal("vendor/model:free", ModelVariants.BaseOf("vendor/model:free"));
    Assert.Equal(ModelVariant.Standard, ModelVariants.FromModelId("vendor/model:free"));
  }

  [Fact]
  public void EveryVariant_HasADistinctDisplayLabel()
  {
    string[] labels = [.. ModelVariants.All.Select(ModelVariants.Describe)];
    Assert.Equal(ModelVariants.All.Count, labels.Length);
    Assert.All(labels, label => Assert.False(string.IsNullOrWhiteSpace(label)));
    Assert.Equal(labels.Length, labels.Distinct(StringComparer.Ordinal).Count());
  }

  [Fact]
  public void Describe_IsTheBareName_TheCaptionCarriesTheTradeoff()
  {
    // The label is the variant's NAME, not a sentence: the control that offers the three choices
    // states the tradeoff in the caption underneath it, so repeating it in every row and in the
    // status bar only lengthened the decision. Pinned exactly so a longer label cannot creep back.
    Assert.Equal("Standard", ModelVariants.Describe(ModelVariant.Standard));
    Assert.Equal("Nitro", ModelVariants.Describe(ModelVariant.Nitro));
    Assert.Equal("Floor", ModelVariants.Describe(ModelVariant.Floor));
  }

  [Fact]
  public void All_OffersCheapestLast()
      => Assert.Equal(
          [ModelVariant.Standard, ModelVariant.Nitro, ModelVariant.Floor, ModelVariant.Cheapest],
          ModelVariants.All);

  [Fact]
  public void TryParseName_ReadsADefinedMember_CaseInsensitively()
  {
    Assert.True(ModelVariants.TryParseName("nitro", out ModelVariant nitro));
    Assert.Equal(ModelVariant.Nitro, nitro);
    Assert.True(ModelVariants.TryParseName("Cheapest", out ModelVariant cheapest));
    Assert.Equal(ModelVariant.Cheapest, cheapest);
  }

  [Fact]
  public void TryParseName_RestoresTheRetiredCacheFloorNameAsCheapest()
  {
    Assert.True(ModelVariants.TryParseName("CacheFloor", out ModelVariant variant));
    Assert.Equal(ModelVariant.Cheapest, variant);
  }

  [Theory]
  [InlineData("Bogus")]
  [InlineData("")]
  public void TryParseName_RefusesANameThisBuildDoesNotDefine(string stated)
      => Assert.False(ModelVariants.TryParseName(stated, out _));

  [Fact]
  public void Cheapest_HasNoWireSuffix_BecauseTheProviderDocumentsNone()
      => Assert.Equal(string.Empty, ModelVariants.Suffix(ModelVariant.Cheapest));

  [Fact]
  public void Cheapest_ApplyTo_LeavesTheModelIdBare()
      => Assert.Equal("alpha/model", ModelVariants.ApplyTo(ModelVariant.Cheapest, "alpha/model"));

  [Fact]
  public void Cheapest_ApplyTo_StripsAPreviousVariantRatherThanStacking()
      => Assert.Equal("alpha/model", ModelVariants.ApplyTo(ModelVariant.Cheapest, "alpha/model:nitro"));

  [Fact]
  public void Cheapest_IsDescribedAsCheapest()
      => Assert.Equal("Cheapest", ModelVariants.Describe(ModelVariant.Cheapest));

  [Fact]
  public void FromModelId_NeverReadsCheapest_ItHasNoSuffix()
      => Assert.Equal(ModelVariant.Standard, ModelVariants.FromModelId("alpha/model"));

  [Fact]
  public void Cheapest_IsNamedOnTheStatusLineByItsBareName()
  {
    // The status line and the transcript notice both render Describe(served), so a Cheapest
    // session reads 'with Cheapest' with no new string. This pins that the name the bar shows is
    // the same one the dropdown offers - a variant whose two surfaces disagreed would leave the
    // user unable to tell which tradeoff the turn actually carries.
    string described = ModelVariants.Describe(ModelVariant.Cheapest);

    Assert.Equal("Cheapest", described);
    Assert.Equal(ModelVariants.Describe(ModelVariant.Cheapest), described);
    Assert.Contains(described, ModelVariants.All.Select(ModelVariants.Describe));
  }

  [Fact]
  public void TheVariantList_CoversEveryEnumMember_SoNoVariantIsUnreachableFromThePicker()
  {
    Assert.Equal(Enum.GetValues<ModelVariant>().Length, ModelVariants.All.Count);
    Assert.Equal(ModelVariant.Standard, ModelVariants.All[0]);
  }

  [Fact]
  public void Describe_RefusesAMemberThisBuildDoesNotKnow()
  {
    ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(
        () => ModelVariants.Describe((ModelVariant)99));

    Assert.Contains("Every variant must state its own wire suffix and label", thrown.Message,
        StringComparison.Ordinal);
    Assert.Contains("routing intent the user did not choose", thrown.Message,
        StringComparison.Ordinal);
  }

  [Fact]
  public void Suffix_RefusesAMemberThisBuildDoesNotKnow()
      => Assert.Throws<ArgumentOutOfRangeException>(() => ModelVariants.Suffix((ModelVariant)99));

  [Theory]
  [InlineData(null)]
  [InlineData("  ")]
  public void TryParseName_RefusesAMissingName(string? stated)
      => Assert.False(ModelVariants.TryParseName(stated, out _));

  [Fact]
  public void ApplyTo_RefusesAnEmptyModelId()
      => Assert.Throws<ArgumentException>(() => ModelVariants.ApplyTo(ModelVariant.Standard, "  "));

  [Fact]
  public void BaseOf_RefusesAnEmptyModelId()
      => Assert.Throws<ArgumentException>(() => ModelVariants.BaseOf(" "));

  [Fact]
  public void FromModelId_RefusesAnEmptyModelId()
      => Assert.Throws<ArgumentException>(() => ModelVariants.FromModelId(""));
}
