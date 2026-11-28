namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>An element that advertises neither Invoke nor Toggle cannot be clicked, and the
///     refusal has to leave the caller with one followable alternative. The alternative is
///     decided from the patterns the element advertises and the box its observe row carries, so
///     both are supplied as plain values: no AutomationElement is constructed, and the message
///     is asserted verbatim.</summary>
public class ClickRefusalTests
{
  private const string ComboBoxBox = "box=[100,100,80,24]";
  private const string LabelBox = "box=[20,300,120,18]";

  /// <summary>A combo box advertises SelectionItem or ExpandCollapse, so a click is the wrong
  ///     action for it: the refusal names select_option, which addresses the control through
  ///     that pattern and needs no coordinate.</summary>
  [Fact]
  public void Refusal_ForAnElementWithASelectionPattern_NamesSelectOption()
  {
    BrokerResponse refusal = UiaElementOps.ClickRefusal(12, ComboBoxBox, hasSelectionPattern: true);

    Assert.Equal("action_unavailable", refusal.Error?.Code);
    Assert.Equal(
        "element 12 advertises no invoke/toggle pattern, so it cannot be clicked; nothing ran. "
        + "It does advertise a selection pattern, so select_option is the action that addresses it: "
        + "select_option selects the named option through that pattern and needs no coordinate.",
        refusal.Error?.Message);
  }

  /// <summary>A plain label advertises neither pattern, so the coordinate click is the way in -
  ///     and the refusal states the box that coordinate is read from, because advice naming a
  ///     coordinate the caller was never shown is advice it cannot follow.</summary>
  [Fact]
  public void Refusal_ForAnElementWithNoSelectionPattern_NamesTheCoordinateAndItsBox()
  {
    BrokerResponse refusal = UiaElementOps.ClickRefusal(5, LabelBox, hasSelectionPattern: false);

    Assert.Equal("action_unavailable", refusal.Error?.Code);
    Assert.Equal(
        "element 5 advertises no invoke/toggle pattern, so it cannot be clicked; nothing ran. "
        + "It advertises no selection pattern either, so a coordinate click is the way in: click a coordinate inside its box=[20,300,120,18], "
        + "read off the observation that box came from - the box is in the same space a coordinate target accepts, so no conversion is needed.",
        refusal.Error?.Message);
  }

  /// <summary>select_option is named only where it applies: a label carries no option, and
  ///     telling the caller to select one from it sends it after an action that cannot work.
  ///     </summary>
  [Fact]
  public void Refusal_NamesSelectOptionOnlyWhenTheElementAdvertisesASelectionPattern()
  {
    string withSelection = UiaElementOps.ClickRefusal(1, ComboBoxBox, hasSelectionPattern: true).Error?.Message ?? "";
    string withoutSelection = UiaElementOps.ClickRefusal(1, LabelBox, hasSelectionPattern: false).Error?.Message ?? "";

    Assert.Contains("select_option", withSelection, StringComparison.Ordinal);
    Assert.DoesNotContain("select_option", withoutSelection, StringComparison.Ordinal);
  }

  /// <summary>The box the refusal names is the box string it was handed, so the advice is
  ///     followable before any observe: the caller repeats the token it already has.
  ///     </summary>
  [Fact]
  public void Refusal_ForAnElementWithNoSelectionPattern_ContainsTheBoxItWasGiven()
  {
    string message = UiaElementOps.ClickRefusal(9, "box=[7,8,9,10]", hasSelectionPattern: false).Error?.Message ?? "";

    Assert.Contains("[7,8,9,10]", message, StringComparison.Ordinal);
  }

  /// <summary>A caller that holds no box is told to observe rather than handed a coordinate it
  ///     was never shown: the refusal states what is missing, and names no box.
  ///     </summary>
  [Fact]
  public void Refusal_WithNoBox_SaysToObserveRatherThanNamingACoordinate()
  {
    string message = UiaElementOps.ClickRefusal(3, box: null, hasSelectionPattern: false).Error?.Message ?? "";

    Assert.Contains("observe the window first", message, StringComparison.Ordinal);
    Assert.DoesNotContain("box=[", message, StringComparison.Ordinal);
  }

  /// <summary>Every refusal states that nothing ran, so a caller never reads the failure as a
  ///     dispatch whose effect is unknown.</summary>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void Refusal_AlwaysStatesThatNothingRan(bool hasSelectionPattern)
  {
    string message = UiaElementOps.ClickRefusal(4, LabelBox, hasSelectionPattern).Error?.Message ?? "";

    Assert.Contains("nothing ran", message, StringComparison.Ordinal);
  }
}
