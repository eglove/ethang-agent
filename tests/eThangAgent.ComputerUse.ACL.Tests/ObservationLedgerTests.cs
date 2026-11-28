using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>Observation ledger contract (the batch brief, task 14): per-window
///     monotonic state ids, model-visible diff baselines that only tree-shown
///     observations update and that screenshot-only observations reset, index
///     validation that distinguishes ELEMENT_UNAVAILABLE from STALE_STATE, and
///     role-and-name selector resolution against the latest observation.</summary>
public class ObservationLedgerTests
{
  private static readonly LedgerKey Window = new(1234, 77);

  private static readonly LedgerWindow MainWin = new("Untitled - Notepad", 10, 20, 800, 600);

  private static CaptureAppElement El(int index, string role, string? title = null) =>
      new(index, role, "control", title, null, [0, 0, 10, 10], true, false, [], false, false, false, false, null, null, null);

  /// <summary>One element at a known screen rect, so an ambiguity message's boxes are
  ///     asserted against numbers rather than against whatever the fixture happened to use.</summary>
  private static CaptureAppElement Boxed(int index, string role, string title, int x, int y, int w, int h) =>
      new(index, role, "control", title, null, [x, y, w, h], true, false, [], false, false, false, false, null, null, null);

  /// <summary>The refs one observation produces, keyed by sparse index - the input a
  ///     selector is resolved against.</summary>
  private static Dictionary<int, LedgerElementRef> Refs(params CaptureAppElement[] elements) =>
      elements.ToDictionary(
          static e => e.Index, static e => new LedgerElementRef(e.Role, e.Title ?? "", e.Bounds));

  [Fact]
  public void StateIds_AreMonotonicPerWindow_NotGlobal()
  {
    ObservationLedger ledger = new();
    LedgerKey other = new(1234, 78);

    string first = ledger.Record(Window, MainWin, [El(0, "window", "Doc")], treeShownToModel: true, screenshotOnly: false);
    string otherFirst = ledger.Record(other, new LedgerWindow("Other", 0, 0, 100, 100), [El(0, "window", "Other")], treeShownToModel: true, screenshotOnly: false);
    string second = ledger.Record(Window, MainWin, [El(0, "window", "Doc")], treeShownToModel: true, screenshotOnly: false);

    Assert.Equal("s-1", first);
    Assert.Equal("s-1", otherFirst);
    Assert.Equal("s-2", second);
  }

  [Fact]
  public void ValidateIndex_FailsElementUnavailable_AfterRenumber()
  {
    ObservationLedger ledger = new();
    _ = ledger.Record(Window, MainWin, [El(0, "window", "Doc"), El(1, "button", "OK"), El(2, "edit", "Name")],
        treeShownToModel: true, screenshotOnly: false);

    Assert.True(ledger.ValidateIndex(Window, 2).Ok);

    _ = ledger.Record(Window, MainWin, [El(0, "window", "Doc"), El(1, "button", "OK")],
        treeShownToModel: true, screenshotOnly: false);

    LedgerIndexCheck renumbered = ledger.ValidateIndex(Window, 2);
    Assert.False(renumbered.Ok);
    Assert.Equal(ComputerErrorCodes.ElementUnavailable, renumbered.Error);
    Assert.True(ledger.ValidateIndex(Window, 1).Ok);
  }

  [Fact]
  public void ValidateIndex_FailsStaleState_WhenWindowWasReplacedUnseen()
  {
    ObservationLedger ledger = new();
    _ = ledger.Record(Window, MainWin, [El(0, "window", "Doc"), El(1, "button", "OK")],
        treeShownToModel: true, screenshotOnly: false);

    // A capture the model never saw (a post-action receipt tree) replaced the window.
    LedgerWindow replaced = new("Save As", 40, 50, 500, 300);
    _ = ledger.Record(Window, replaced, [El(0, "window", "Save As"), El(1, "button", "OK")],
        treeShownToModel: false, screenshotOnly: false);

    LedgerIndexCheck stale = ledger.ValidateIndex(Window, 1);
    Assert.False(stale.Ok);
    Assert.Equal(ComputerErrorCodes.StaleState, stale.Error);

    // Once the model SEES the new window, its indices are current again.
    _ = ledger.Record(Window, replaced, [El(0, "window", "Save As"), El(1, "button", "OK")],
        treeShownToModel: true, screenshotOnly: false);
    Assert.True(ledger.ValidateIndex(Window, 1).Ok);
  }

  [Fact]
  public void DiffBaseline_UpdatesOnlyOnModelVisibleTrees_AndResetsOnScreenshotOnly()
  {
    ObservationLedger ledger = new();
    _ = ledger.Record(Window, MainWin, [El(0, "window", "Doc"), El(1, "button", "OK")],
        treeShownToModel: true, screenshotOnly: false);

    LedgerDiffBase? baseline = ledger.TryGetDiffBase(Window);
    Assert.NotNull(baseline);
    Assert.Equal("s-1", baseline.StateId);
    Assert.Equal([("window", "Doc"), ("button", "OK")],
        baseline.Elements.Select(static e => (e.Role, e.Title)));

    // A full observation the model never saw leaves the baseline alone.
    _ = ledger.Record(Window, MainWin, [El(0, "window", "Doc"), El(1, "button", "Save")],
        treeShownToModel: false, screenshotOnly: false);
    Assert.Equal("s-1", ledger.TryGetDiffBase(Window)!.StateId);

    // A screenshot-only observation resets the baseline.
    _ = ledger.Record(Window, MainWin, [], treeShownToModel: false, screenshotOnly: true);
    Assert.Null(ledger.TryGetDiffBase(Window));
  }

  [Fact]
  public void ValidateIndex_KeysRefsBySparseIndex_NotByListPosition()
  {
    ObservationLedger ledger = new();
    // A sparse table: indexes 0 and 5 only (delta/partial captures).
    _ = ledger.Record(Window, MainWin, [El(0, "window", "Doc"), El(5, "button", "OK")],
        treeShownToModel: true, screenshotOnly: false);

    // Index 5 exists even though the list has only two positions.
    Assert.True(ledger.ValidateIndex(Window, 5).Ok);
    // Position 1 is NOT an element - the sparse index space decides.
    LedgerIndexCheck gap = ledger.ValidateIndex(Window, 1);
    Assert.False(gap.Ok);
    Assert.Equal(ComputerErrorCodes.ElementUnavailable, gap.Error);
  }

  [Fact]
  public void Record_DuplicateSparseIndexes_FailLoudly()
  {
    ObservationLedger ledger = new();
    _ = Assert.Throws<ArgumentException>(() => ledger.Record(Window, MainWin,
        [El(3, "button", "A"), El(3, "button", "B")], treeShownToModel: true, screenshotOnly: false));
  }

  // ---- role-and-name selector resolution: the brief's four examples ----

  /// <summary>Example 1: exactly one button reads 'Open', so the selector resolves to that
  ///     element's index and the click proceeds against it.</summary>
  [Fact]
  public void ResolveSelector_OneMatchingButton_ResolvesToItsIndex()
  {
    IReadOnlyDictionary<int, LedgerElementRef> refs = Refs(
        Boxed(0, "window", "Doc", 10, 20, 800, 600),
        Boxed(4, "button", "Open", 100, 100, 80, 24),
        Boxed(5, "button", "Cancel", 190, 100, 80, 24));

    Result<int> found = ObservationLedger.ResolveSelector(refs, "Button", "Open");

    Assert.True(found.IsSuccess);
    Assert.Equal(4, found.Value);
  }

  /// <summary>Example 2: two buttons read 'Open', so the caller is told which ones rather
  ///     than having one picked for it - every candidate's index, role, name, and box.</summary>
  [Fact]
  public void ResolveSelector_TwoMatchingButtons_IsAmbiguousAndListsBothCandidates()
  {
    IReadOnlyDictionary<int, LedgerElementRef> refs = Refs(
        Boxed(2, "button", "Open", 100, 100, 80, 24),
        Boxed(7, "button", "Open", 400, 300, 90, 30));

    Result<int> found = ObservationLedger.ResolveSelector(refs, "Button", "Open");

    Assert.False(found.IsSuccess);
    Assert.Equal(ComputerErrorCodes.AmbiguousElement, found.Error.Code);
    Assert.Contains("index 2 role 'button' name 'Open' box=[100,100,80,24] (screen)",
        found.Error.Message, StringComparison.Ordinal);
    Assert.Contains("index 7 role 'button' name 'Open' box=[400,300,90,30] (screen)",
        found.Error.Message, StringComparison.Ordinal);
  }

  /// <summary>Example 3: no such button, so the failure names the role and the name that
  ///     were searched rather than a bare 'not found'.</summary>
  [Fact]
  public void ResolveSelector_NoMatch_NamesTheRoleAndNameSearched()
  {
    IReadOnlyDictionary<int, LedgerElementRef> refs = Refs(
        Boxed(1, "button", "Open", 100, 100, 80, 24));

    Result<int> found = ObservationLedger.ResolveSelector(refs, "Button", "Save");

    Assert.False(found.IsSuccess);
    Assert.Equal(ComputerErrorCodes.ElementUnavailable, found.Error.Code);
    Assert.Contains("role 'Button' and name 'Save'", found.Error.Message, StringComparison.Ordinal);
  }

  /// <summary>An exact name match beats a case-insensitive one: a page holding both 'Open'
  ///     and 'open' resolves 'open' to the element that reads 'open', never to the first
  ///     case-insensitive hit. Case-insensitive comparison is the fallback, not the rule.
  ///     </summary>
  [Fact]
  public void ResolveSelector_ExactNameMatch_BeatsACaseInsensitiveOne()
  {
    IReadOnlyDictionary<int, LedgerElementRef> refs = Refs(
        Boxed(3, "button", "Open", 100, 100, 80, 24),
        Boxed(8, "button", "open", 400, 300, 80, 24));

    Result<int> found = ObservationLedger.ResolveSelector(refs, "button", "open");

    Assert.True(found.IsSuccess);
    Assert.Equal(8, found.Value);
  }

  /// <summary>Role matching is case-insensitive and reads the rendered role string the
  ///     observe rows carry, so a role copied straight off a row resolves.</summary>
  [Theory]
  [InlineData("button")]
  [InlineData("Button")]
  [InlineData("BUTTON")]
  public void ResolveSelector_RoleMatching_IsCaseInsensitive(string role)
  {
    IReadOnlyDictionary<int, LedgerElementRef> refs = Refs(Boxed(6, "button", "Open", 10, 10, 20, 20));

    Assert.Equal(6, ObservationLedger.ResolveSelector(refs, role, "Open").Value);
  }

  /// <summary>A selector naming only a role matches every element of that role, so a window
  ///     with one button resolves and a window with two is ambiguous rather than arbitrary.
  ///     </summary>
  [Fact]
  public void ResolveSelector_RoleAlone_ResolvesWhenExactlyOneElementCarriesIt()
  {
    IReadOnlyDictionary<int, LedgerElementRef> refs = Refs(
        Boxed(0, "window", "Doc", 0, 0, 800, 600),
        Boxed(9, "edit", "Name", 10, 40, 200, 24));

    Assert.Equal(9, ObservationLedger.ResolveSelector(refs, "edit", null).Value);
  }

  /// <summary>A selector naming only a name resolves against every role.</summary>
  [Fact]
  public void ResolveSelector_NameAlone_MatchesWhateverRoleCarriesIt()
  {
    IReadOnlyDictionary<int, LedgerElementRef> refs = Refs(
        Boxed(1, "button", "OK", 10, 10, 20, 20),
        Boxed(2, "menuitem", "Save", 30, 30, 20, 20));

    Assert.Equal(2, ObservationLedger.ResolveSelector(refs, null, "Save").Value);
  }

  /// <summary>A selector with neither member is refused rather than matching everything, and
  ///     an empty observation reports zero matches rather than an index.</summary>
  [Fact]
  public void ResolveSelector_WithNoSelectorMembers_IsRefused()
  {
    Result<int> found = ObservationLedger.ResolveSelector(Refs(El(0, "button", "OK")), null, null);

    Assert.False(found.IsSuccess);
    Assert.Equal(ComputerErrorCodes.ElementUnavailable, found.Error.Code);
  }

  /// <summary>The ledger's current refs are what a selector resolves against, and a window
  ///     never observed has none - the caller is told to observe first rather than being
  ///     handed an empty match set.</summary>
  [Fact]
  public void TryGetCurrentRefs_IsNullBeforeAnyObservation_AndCarriesTheLatestTreeAfter()
  {
    ObservationLedger ledger = new();
    Assert.Null(ledger.TryGetCurrentRefs(Window));

    _ = ledger.Record(Window, MainWin, [Boxed(2, "button", "Open", 100, 100, 80, 24)],
        treeShownToModel: true, screenshotOnly: false);

    IReadOnlyDictionary<int, LedgerElementRef>? refs = ledger.TryGetCurrentRefs(Window);
    Assert.NotNull(refs);
    Assert.Equal(new LedgerElementRef("button", "Open", [100, 100, 80, 24]), refs[2]);
  }
}
