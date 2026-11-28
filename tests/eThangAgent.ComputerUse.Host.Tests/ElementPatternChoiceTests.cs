namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>Which pattern a named perform_action runs: the decision is a pure function over
///     the action name and the patterns the element advertises, so it is asserted here
///     without an AutomationElement.</summary>
public class ElementPatternChoiceTests
{
  [Theory]
  [InlineData("press", ElementPatterns.Invoke, ElementPattern.Invoke)]
  [InlineData("invoke", ElementPatterns.Invoke, ElementPattern.Invoke)]
  [InlineData("click", ElementPatterns.Invoke, ElementPattern.Invoke)]
  [InlineData("toggle", ElementPatterns.Toggle, ElementPattern.Toggle)]
  [InlineData("expand", ElementPatterns.ExpandCollapse, ElementPattern.ExpandCollapse)]
  [InlineData("collapse", ElementPatterns.ExpandCollapse, ElementPattern.ExpandCollapse)]
  [InlineData("open", ElementPatterns.ExpandCollapse, ElementPattern.ExpandCollapse)]
  [InlineData("select", ElementPatterns.SelectionItem, ElementPattern.Select)]
  public void PatternFor_RunsThePatternTheActionNames(string action, ElementPatterns advertised, ElementPattern expected) =>
    Assert.Equal(expected, UiaElementOps.PatternFor(action, advertised));

  /// <summary>press and click fall back to Toggle, which is the other honest way to press a
  ///     control; the fallback must not extend to an action that names a different pattern.</summary>
  [Fact]
  public void PatternFor_PressFallsBackToToggle() =>
    Assert.Equal(ElementPattern.Toggle, UiaElementOps.PatternFor("press", ElementPatterns.Toggle));

  [Fact]
  public void PatternFor_ClickFallsBackToToggle() =>
    Assert.Equal(ElementPattern.Toggle, UiaElementOps.PatternFor("click", ElementPatterns.Toggle));

  [Fact]
  public void PatternFor_SelectDoesNotFallBackToToggle() =>
    Assert.Equal(ElementPattern.None, UiaElementOps.PatternFor("select", ElementPatterns.Toggle));

  /// <summary>An action the element cannot carry out is the typed refusal, never a
  ///     substituted pattern that would report a receipt for something else.</summary>
  [Theory]
  [InlineData("select", ElementPatterns.None)]
  [InlineData("select", ElementPatterns.Invoke | ElementPatterns.Toggle)]
  [InlineData("expand", ElementPatterns.SelectionItem)]
  [InlineData("toggle", ElementPatterns.Invoke)]
  [InlineData("press", ElementPatterns.None)]
  [InlineData("nonsense", ElementPatterns.Invoke | ElementPatterns.Toggle | ElementPatterns.SelectionItem)]
  public void PatternFor_AnswersNoneWhenTheElementCannotCarryTheActionOut(string action, ElementPatterns advertised) =>
    Assert.Equal(ElementPattern.None, UiaElementOps.PatternFor(action, advertised));

  /// <summary>A list item advertising SelectionItem is exactly the case behaviour 6 names:
  ///     perform_action 'select' selects it.</summary>
  [Fact]
  public void PatternFor_SelectOnAListItem_SelectsThroughSelectionItem() =>
    Assert.Equal(ElementPattern.Select,
        UiaElementOps.PatternFor("select", ElementPatterns.SelectionItem | ElementPatterns.Invoke));
}
