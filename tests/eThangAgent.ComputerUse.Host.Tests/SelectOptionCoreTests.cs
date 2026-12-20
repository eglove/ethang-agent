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

    public IReadOnlyList<string> Patterns { get; init; } = [];

    public IReadOnlyList<string> SupportedPatterns() => Patterns;

    /// <summary>What the control reads back; null models a control with no readable value.</summary>
    public string? Reads { get; set; }

    /// <summary>The calls this surface received, in the order it received them.</summary>
    public IReadOnlyList<string> Calls => _calls;

    /// <summary>When true the control advertises ExpandCollapse and then refuses to open,
    ///     which is what a browser's select does when it is not the focused control.</summary>
    public bool RefusesToExpand { get; init; }

    public void Select() => _calls.Add("select");

    public bool Expand()
    {
      _calls.Add("expand");
      return !RefusesToExpand;
    }

    public bool Collapse()
    {
      _calls.Add("collapse");
      return true;
    }

    /// <summary>True when the control accepts a write through its Value pattern. False by
    ///     default: a control with no Value pattern is the common case, and a fake that
    ///     accepted writes would hide the popup path behind the fallback.</summary>
    public bool Writable { get; set; }

    /// <summary>True when the control ignores a selection made through its popup, which is
    ///     what a Win32 combo box does.</summary>
    public bool IgnoresPopupSelection { get; set; }

    public IReadOnlyList<(string Name, Action Select)> NamedOptions() => _options;

    public string? ReadValue() => Reads;

    public bool TryWriteValue(string value)
    {
      _calls.Add("write:" + value);
      if (!Writable)
      {
        return false;
      }

      Reads = value;
      return true;
    }

    /// <summary>Adds one selectable option whose selection records itself by name. A surface
    ///     that ignores popup selection records the call and leaves the read-back alone, which
    ///     is exactly what a real combo box does.</summary>
    public FakeSurface WithOption(string name)
    {
      _options.Add((name, () =>
      {
        _calls.Add("select:" + name);
        if (!IgnoresPopupSelection)
        {
          Reads = name;
        }
      }
      ));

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

  /// <summary>A control that advertises ExpandCollapse and then refuses to open is a typed
  ///     refusal, never an exception escaping the broker's dispatch boundary. Proven on a live
  ///     desktop: a plain Chrome select answered
  ///     `Error [INTERNAL]: the broker handler failed: Operation is not valid due to the current
  ///     state of the object`, which is the fault boundary catching an InvalidOperationException
  ///     and turning a refusal into a crash report. Every ATS dropdown - state, veteran status,
  ///     degree, yes/no - was unreachable that way.</summary>
  [Fact]
  public void Select_OnAControlThatRefusesToExpand_IsATypedRefusalNamingWhatToDoInstead()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, RefusesToExpand = true };
    _ = surface.WithOption("Missouri");

    BrokerResponse response = SelectOptionCore.Select(125, "Missouri", surface);

    BrokerWireErrorView error = ErrorOf(response);
    Assert.Equal("not_selectable", error.Code);
    Assert.Contains("element 125", error.Message, StringComparison.Ordinal);
    Assert.Contains("'Missouri'", error.Message, StringComparison.Ordinal);
    Assert.Contains("refused to open the popup", error.Message, StringComparison.Ordinal);
    Assert.Contains("nothing was selected", error.Message, StringComparison.Ordinal);
    // The refusal is followable: it names the sequence that does work.
    Assert.Contains("click the control to open it", error.Message, StringComparison.Ordinal);
    Assert.DoesNotContain("select:Missouri", surface.Calls);
  }

  /// <summary>A control that advertises SelectionItem on its options and then ignores the
  ///     selection is moved through its own Value pattern instead, and the receipt reports the
  ///     value the control actually reads.
  ///     <para>Proven on a live desktop: a Win32 combo box lists its options in a ComboLBox
  ///     window of its own, and selecting an item there reports success while the control keeps
  ///     its old value - so a receipt built on the pattern call alone claimed a selection that
  ///     never happened. Every ATS dropdown of the plain-&lt;select&gt; kind behaves this way.
  ///     </para></summary>
  [Fact]
  public void Select_OnAControlThatIgnoresThePopupSelection_FallsBackToTheValueWrite()
  {
    FakeSurface surface = new()
    {
      SupportsExpandCollapse = true,
      IgnoresPopupSelection = true,
      Writable = true,
      Reads = "-- Select --",
    };
    _ = surface.WithOption("-- Select --").WithOption("Missouri");

    BrokerResponse response = SelectOptionCore.Select(125, "Missouri", surface);

    Assert.Null(response.Error);
    Assert.Equal(["expand", "select:Missouri", "collapse", "write:Missouri"], surface.Calls);
    Assert.Equal("Missouri", ResultOf(response).GetProperty("reads").GetString());
  }

  /// <summary>When the control refuses the write as well, the refusal is the honest one: the
  ///     selection did not take and the receipt says so rather than reporting a success.
  ///     </summary>
  [Fact]
  public void Select_WhenNeitherThePopupNorTheValueWriteMovesTheControl_IsTheTypedRefusal()
  {
    FakeSurface surface = new()
    {
      SupportsExpandCollapse = true,
      IgnoresPopupSelection = true,
      Writable = false,
      Reads = "-- Select --",
    };
    _ = surface.WithOption("Missouri");

    BrokerResponse response = SelectOptionCore.Select(125, "Missouri", surface);

    BrokerWireErrorView error = ErrorOf(response);
    Assert.Equal("not_selectable", error.Code);
    Assert.Contains("did not take", error.Message, StringComparison.Ordinal);
  }

  /// <summary>An option name the popup does not carry is written through the control's Value
  ///     pattern when it has one, because a popup whose names could not be read says nothing
  ///     about whether the control can be moved. The read-back decides.</summary>
  [Fact]
  public void Select_WithAnUnreadableOptionList_WritesTheNameThroughTheValuePattern()
  {
    FakeSurface surface = new() { SupportsExpandCollapse = true, Writable = true, Reads = "-- Select --" };

    BrokerResponse response = SelectOptionCore.Select(125, "Missouri", surface);

    Assert.Null(response.Error);
    Assert.Equal(["expand", "collapse", "write:Missouri"], surface.Calls);
    Assert.Equal("Missouri", ResultOf(response).GetProperty("reads").GetString());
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
    // The popup was opened to look, so it is closed again rather than left hanging over the
    // app. The write is attempted because a control with a Value pattern can still be moved
    // when its option list could not be read; this fake has none, so the refusal stands.
    Assert.Equal(["expand", "collapse", "write:Yess"], surface.Calls);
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
    FakeSurface surface = new() { Patterns = ["Value", "Text"], Reads = "some text" };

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
