using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Conversation.Domain.Tests;

public class TrimSelectionTests
{
  [Fact]
  public void Empty_MeansTheDefault()
  {
    TrimSelection selection = TrimSelection.Parse(null).Value!;
    Assert.Null(selection.LastCount);
    Assert.Null(selection.Ordinals);
  }

  [Fact]
  public void SingleOrdinal_Parses() =>
      Assert.Equal([3], TrimSelection.Parse("r3").Value!.Ordinals);

  [Fact]
  public void CommaList_ParsesAscendingDistinct() =>
      Assert.Equal([3, 7, 12], TrimSelection.Parse("r7,r3,r12,r3").Value!.Ordinals);

  [Fact]
  public void Range_ExpandsInclusive() =>
      Assert.Equal([3, 4, 5], TrimSelection.Parse("r3-r5").Value!.Ordinals);

  [Fact]
  public void LastN_Parses()
  {
    TrimSelection selection = TrimSelection.Parse("last 4").Value!;
    Assert.Equal(4, selection.LastCount);
    Assert.Null(selection.Ordinals);
  }

  [Fact]
  public void BareNumber_IsRejected_SoAMessagePositionCanNeverTrimTheWrongResult()
  {
    Result<TrimSelection> parsed = TrimSelection.Parse("3");
    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidSelection", parsed.Error.Code);
  }

  [Fact]
  public void PositionRangeSyntax_IsRejected() =>
      Assert.False(TrimSelection.Parse("3..7").IsSuccess);

  [Fact]
  public void ReversedRange_IsRejected() =>
      Assert.False(TrimSelection.Parse("r7-r3").IsSuccess);

  [Fact]
  public void ZeroOrdinal_IsRejected() =>
      Assert.False(TrimSelection.Parse("r0").IsSuccess);

  [Fact]
  public void LastZero_IsRejected() =>
      Assert.False(TrimSelection.Parse("last 0").IsSuccess);

  [Fact]
  public void Render_RoundTripsEachForm()
  {
    Assert.Equal("last 2", TrimSelection.Parse("last 2").Value!.Render());
    Assert.Equal("r3,r7", TrimSelection.Parse("r3,r7").Value!.Render());
    Assert.Equal("above 500", TrimSelection.Parse("above 500").Value!.Render());
    Assert.Equal("every trimmable result outside the recent tail", TrimSelection.Parse("all").Value!.Render());
  }

  [Fact]
  public void AboveN_ParsesItsThreshold_AndNamesNoOtherForm()
  {
    TrimSelection selection = TrimSelection.Parse("above 500").Value!;
    Assert.Equal(500, selection.Threshold);
    Assert.Null(selection.Ordinals);
    Assert.Null(selection.LastCount);
    Assert.False(selection.All);
  }

  [Fact]
  public void AboveZero_IsAccepted_SoAnEmptyThresholdMeansEveryResult()
  {
    TrimSelection selection = TrimSelection.Parse("above 0").Value!;
    Assert.Equal(0, selection.Threshold);
  }

  [Fact]
  public void All_ParsesAsTheDefaultSet_WithNoThreshold()
  {
    TrimSelection selection = TrimSelection.Parse("all").Value!;
    Assert.True(selection.All);
    Assert.Null(selection.Threshold);
    Assert.Null(selection.Ordinals);
    Assert.Null(selection.LastCount);
  }

  [Theory]
  [InlineData("above")]
  [InlineData("above ")]
  [InlineData("above x")]
  [InlineData("above -1")]
  [InlineData("above 1.5")]
  [InlineData("all of them")]
  [InlineData("last 0")]
  [InlineData("last x")]
  public void MalformedNewForms_AreRejected_NamingEveryAcceptedForm(string text)
  {
    Result<TrimSelection> parsed = TrimSelection.Parse(text);
    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidSelection", parsed.Error.Code);
    AssertNamedForms(parsed.Error.Message);
  }

  [Theory]
  [InlineData("3")]
  [InlineData("r0")]
  [InlineData("r7-r3")]
  [InlineData("x9")]
  public void EveryRefusal_NamesTheWholeGrammar_SoAnErrorNeverTeachesAStaleOne(string text)
  {
    Result<TrimSelection> parsed = TrimSelection.Parse(text);
    Assert.False(parsed.IsSuccess);
    AssertNamedForms(parsed.Error.Message);
  }

  private static void AssertNamedForms(string message)
  {
    Assert.Contains("'rN'", message, StringComparison.Ordinal);
    Assert.Contains("'last N'", message, StringComparison.Ordinal);
    Assert.Contains("'above N'", message, StringComparison.Ordinal);
    Assert.Contains("'all'", message, StringComparison.Ordinal);
  }

  [Fact]
  public void OrdinalsKeepTheirMeaning_AfterTheNewFormsAreAdded()
  {
    // The new forms are additions, not a renumbering: 'r1' still names the first tool
    // result over ALL results, and a range still expands over that same numbering.
    Assert.Equal([1], TrimSelection.Parse("r1").Value!.Ordinals);
    Assert.Equal([2, 3, 4], TrimSelection.Parse("r2-r4").Value!.Ordinals);
    Assert.Equal(3, TrimSelection.Parse("last 3").Value!.LastCount);
    Assert.Null(TrimSelection.Parse("r1").Value!.Threshold);
    Assert.False(TrimSelection.Parse("r1").Value!.All);
  }
}
