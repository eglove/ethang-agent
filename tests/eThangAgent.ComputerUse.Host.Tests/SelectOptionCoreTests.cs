using System.Globalization;
using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>select_option's resolution order and every message, driven through the
///     <see cref="ISelectableSurface"/> seam: the target-itself path, the expand-select-
///     collapse path with its call order, the two refusals, and the read-back that decides
///     whether a selection is reported as a success.</summary>
public class SelectOptionCoreTests
{
  /// <summary>A fake selection surface: records the calls it received in order and answers
  ///     the read-back with whatever the control was left reading.</summary>
  private sealed class FakeSurface : ISelectableSurface
  {
    private readonly List<string> _calls = [];
    private readonly List<(string Name, Action Select)> _options = [];

    public bool SupportsSelectionItem { get; init; }

    public bool SupportsExpandCollapse { get; init; }

    public IReadOnlyList<string> SupportedPatterns { get; init; } = [];

    /// <summary>What the control reads back; null models a control with no readable value.</summary>
    public string? Reads { get; set; }

    /// <summary>The calls this surface received, in the order it received them.</summary>
    public IReadOnlyList<string> Calls => _calls;

    public void Select() => _calls.Add("select");

    public void Expand() => _calls.Add("expand");

    public void Collapse() => _calls.Add("collapse");

    public IReadOnlyList<(string Name, Action Select)> NamedOptions() => _options;

    public string? ReadValue() => Reads;

    /// <summary>Adds one selectable option whose selection records itself by name.</summary>
    public FakeSurface WithOption(string name)
    {
      _options.Add((name, () => _calls.Add("select:" + name)));
      return this;
    }
  }

  private static BrokerWireErrorView ErrorOf(BrokerResponse response)
  {
    _ = Assert.NotNull(response.Error);
    return response.Error.Value;
  }

  private static JsonElement ResultOf(BrokerResponse response)
  {
    _ = Assert.NotNull(response.Result);
    return response.Result.Value;
  }

  // ---- the target itself is the selectable item ----

  [Fact]
  public void Select_OnASelectableTarget_SelectsItAndReportsTheReadBack()
  {
    FakeSurface surface = new() { SupportsSelectionItem = true, Reads = "Yes" };

    BrokerResponse response = SelectOptionCore.Select(7, "Yes", surface);

    Assert.Null(response.Error);
    Assert.Equal(["select"], surface.Calls);
    Assert.Equal("Yes", ResultOf(response).GetProperty("reads").GetString());
    Assert.True(ResultOf(response).GetProperty("action_sent").GetBoolean());
  }

  /// <summary>A control that exposes no readable value is still a success - the selection
  ///     was made - but the receipt says so rather than inventing a value it never read.</summary>
  [Fact]
  public void Select_OnAControlWithNoReadableValue_SaysSoRatherThanInventingOne()
  {
    FakeSurface surface = new() { SupportsSelectionItem = true, Reads = null };

    BrokerResponse response = SelectOptionCore.Select(7, "Yes", surface);

    Assert.Null(response.Error);
    Assert.Equal(SelectOptionCore.NoReadableValue,
        ResultOf(response).GetProperty("reads").GetString());
  }

  // ---- the popup path: expand, select, collapse ----

  /// <summary>Behaviour 2's order is the whole point of the popup path: the option is
  ///     selected while the popup is open and the popup is closed AFTER the selection.
  ///     Asserting only the outcome would pass a version that collapses first.</summary>
  [Fact]
  public void Select_OnAnExpandCollapseTarget_SelectsTheNamedChildThenCollapses()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, Reads = "Yes" };
    _ = surface.WithOption("No").WithOption("Yes");

    BrokerResponse response = SelectOptionCore.Select(12, "Yes", surface);

    Assert.Null(response.Error);
    Assert.Equal(["expand", "select:Yes", "collapse"], surface.Calls);
    Assert.Equal("Yes", ResultOf(response).GetProperty("reads").GetString());
  }

  [Fact]
  public void Select_OnAnExpandCollapseTarget_DoesNotSelectADifferentOption()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, Reads = "Yes" };
    _ = surface.WithOption("No").WithOption("Yes");

    _ = SelectOptionCore.Select(12, "Yes", surface);

    Assert.DoesNotContain("select:No", surface.Calls);
  }

  /// <summary>An exact name wins outright, so a popup holding both 'Open' and 'open'
  ///     selects the one the caller spelled rather than the first case-insensitive hit.</summary>
  [Fact]
  public void Select_PrefersAnExactNameOverACaseInsensitiveMatch()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, Reads = "open" };
    _ = surface.WithOption("Open").WithOption("open");

    _ = SelectOptionCore.Select(12, "open", surface);

    Assert.Contains("select:open", surface.Calls);
    Assert.DoesNotContain("select:Open", surface.Calls);
  }

  [Fact]
  public void Select_FallsBackToACaseInsensitiveMatchWhenNoExactNameExists()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, Reads = "YES" };
    _ = surface.WithOption("YES");

    BrokerResponse response = SelectOptionCore.Select(12, "yes", surface);

    Assert.Null(response.Error);
    Assert.Contains("select:YES", surface.Calls);
    // The control reads the option's own name, which is what the receipt reports.
    Assert.Equal("YES", ResultOf(response).GetProperty("reads").GetString());
  }

  // ---- the unknown-option refusal ----

  [Fact]
  public void Select_WithAnUnknownOption_ListsTheOptionsThatExistAndCollapsesThePopup()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, Reads = "Choose..." };
    _ = surface.WithOption("No").WithOption("Yes");

    BrokerResponse response = SelectOptionCore.Select(12, "Yess", surface);

    BrokerWireErrorView error = ErrorOf(response);
    Assert.Equal("not_selectable", error.Code);
    Assert.Contains("'No'", error.Message, StringComparison.Ordinal);
    Assert.Contains("'Yes'", error.Message, StringComparison.Ordinal);
    Assert.Contains("element 12", error.Message, StringComparison.Ordinal);
    Assert.Contains("Nothing was selected", error.Message, StringComparison.Ordinal);
    // The popup was opened to look, so it is closed again rather than left hanging over the app.
    Assert.Equal(["expand", "collapse"], surface.Calls);
  }

  /// <summary>A refusal that listed every option of a 25-item popup would be a wall of
  ///     text the model pays for on every miss, so the list is bounded and the remainder
  ///     is counted rather than dropped silently.</summary>
  [Fact]
  public void Select_WithManyOptions_ListsAtMostTwentyAndCountsTheRest()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, Reads = "Choose..." };
    for (int i = 1; i <= 25; i++)
    {
      _ = surface.WithOption("Option" + i.ToString(CultureInfo.InvariantCulture));
    }

    string message = ErrorOf(SelectOptionCore.Select(12, "Nope", surface)).Message;

    Assert.Equal(SelectOptionCore.OptionNameLimit, message.Split("'Option").Length - 1);
    Assert.Contains("'Option1'", message, StringComparison.Ordinal);
    Assert.Contains("'Option20'", message, StringComparison.Ordinal);
    Assert.DoesNotContain("'Option21'", message, StringComparison.Ordinal);
    Assert.Contains("(and 5 more)", message, StringComparison.Ordinal);
  }

  [Fact]
  public void Select_OnAPopupWithNoSelectableOptions_SaysSoWithoutListingNothing()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, Reads = "Choose..." };

    string message = ErrorOf(SelectOptionCore.Select(12, "Yes", surface)).Message;

    Assert.Contains("exposes no option this tool can select", message, StringComparison.Ordinal);
  }

  // ---- the no-pattern refusal ----

  /// <summary>A plain text edit supports neither pattern, so the refusal has to say what
  ///     it DOES support - otherwise the model retries the same call or guesses.</summary>
  [Fact]
  public void Select_OnATargetWithNeitherPattern_NamesThePatternsItDoesSupport()
  {
    FakeSurface surface = new() { SupportedPatterns = ["Value", "Text"], Reads = "some text" };

    BrokerWireErrorView error = ErrorOf(SelectOptionCore.Select(4, "Yes", surface));

    Assert.Equal("not_selectable", error.Code);
    Assert.Contains("neither the SelectionItem nor the ExpandCollapse pattern", error.Message, StringComparison.Ordinal);
    Assert.Contains("Value, Text", error.Message, StringComparison.Ordinal);
    Assert.Empty(surface.Calls);
  }

  [Fact]
  public void Select_OnATargetWithNoPatternsAtAll_SaysItAdvertisesNone()
  {
    FakeSurface surface = new() { Reads = "some text" };

    string message = ErrorOf(SelectOptionCore.Select(4, "Yes", surface)).Message;

    Assert.Contains("it advertises no pattern this tool can use", message, StringComparison.Ordinal);
  }

  // ---- the read-back mismatch ----

  /// <summary>Behaviour 5: a control that does not reflect the selection is a failure
  ///     carrying BOTH values. Reporting it as a success is the lie this action exists to
  ///     remove, and naming only one value leaves the model unable to tell what happened.</summary>
  [Fact]
  public void Select_WhenTheReadBackDoesNotReflectTheSelection_QuotesBothValues()
  {
    FakeSurface surface = new() { SupportsSelectionItem = true, Reads = "Choose..." };

    BrokerWireErrorView error = ErrorOf(SelectOptionCore.Select(7, "Yes", surface));

    Assert.Equal("not_selectable", error.Code);
    Assert.Contains("'Yes'", error.Message, StringComparison.Ordinal);
    Assert.Contains("'Choose...'", error.Message, StringComparison.Ordinal);
    Assert.Contains("this is not a success", error.Message, StringComparison.Ordinal);
  }

  /// <summary>A case-only difference is still a mismatch: the control reads something other
  ///     than the option the caller named, and the read-back is compared ordinally.</summary>
  [Fact]
  public void Select_ComparesTheReadBackOrdinally()
  {
    FakeSurface surface = new() { SupportsSelectionItem = true, Reads = "yes" };

    BrokerResponse response = SelectOptionCore.Select(7, "Yes", surface);

    Assert.Equal("not_selectable", ErrorOf(response).Code);
  }
}
