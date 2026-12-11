#pragma warning disable CA1819 // Named decision: Bounds is a wire row cell (int[4] x,y,w,h), copied verbatim from the capture; a defensive copy per read would allocate per recorded element.
using System.Globalization;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL;

/// <summary>The observation ledger (spec 3.1/3.2): per app+window state ids that
///     only ever grow, the last MODEL-VISIBLE tree fingerprint per window (the
///     diff baseline - updated only when tree_shown_to_model was true, RESET by
///     screenshot-only observations), and index validation that separates a
///     renumbered tree (ELEMENT_UNAVAILABLE) from a replaced window the model
///     has not seen (STALE_STATE). Not thread-safe: one per access instance.
///     </summary>
public sealed class ObservationLedger
{
  private readonly Dictionary<LedgerKey, LedgerEntry> _entries = [];

  /// <summary>Records one capture against the window's ledger row. Returns the
  ///     newly minted, monotonically increasing state id for that window. The
  ///     element table is stored KEYED BY EACH ELEMENT'S sparse Index (never by
  ///     list position), so delta-mode or sparse tables validate correctly;
  ///     duplicate indexes are a caller contract violation and throw.</summary>
  public string Record(LedgerKey window, LedgerWindow fingerprint, IReadOnlyList<CaptureAppElement> elements,
      bool treeShownToModel, bool screenshotOnly)
  {
    ArgumentNullException.ThrowIfNull(window);
    ArgumentNullException.ThrowIfNull(fingerprint);
    ArgumentNullException.ThrowIfNull(elements);
    EnsureUniqueElementIndexes(elements);
    int next = NextStateNumber(window);

    SortedDictionary<int, LedgerElementRef> currentRefs = [with(elements
        .OrderBy(static e => e.Index)
        .ToDictionary(static e => e.Index,
            static e => new LedgerElementRef(e.Role, e.Title ?? "", e.Bounds, e.Handle)))];

    (int? modelVisibleState, SortedDictionary<int, LedgerElementRef>? modelVisibleRefs, LedgerWindow? baseline) =
      ResolveBaseline(window, next, currentRefs, fingerprint, treeShownToModel, screenshotOnly);

    LedgerWindow? currentFingerprint = screenshotOnly ? null : fingerprint;
    _entries[window] = new LedgerEntry(next, currentRefs, currentFingerprint, baseline,
        modelVisibleState, modelVisibleRefs);
    return LedgerStateId(next);
  }

  /// <summary>The row's next state number: 1 before any observation, one past the
  ///     previous row's number after.</summary>
  private int NextStateNumber(LedgerKey window) =>
    _entries.TryGetValue(window, out LedgerEntry? existing) && existing is not null
      ? existing.NextStateNumber + 1
      : 1;

  /// <summary>The element table is keyed by each element's sparse Index, so duplicate
  ///     indexes are a caller contract violation.</summary>
  private static void EnsureUniqueElementIndexes(IReadOnlyList<CaptureAppElement> elements)
  {
    int duplicate = elements.GroupBy(static e => e.Index).FirstOrDefault(static g => g.Count() > 1)?.Key ?? -1;
    if (duplicate >= 0)
    {
      throw new ArgumentException(
        $"duplicate element index {duplicate} in the capture table; the ledger keys refs by sparse index and requires them unique.", nameof(elements));
    }
  }

  /// <summary>Carries the diff baseline across one observation. A screenshot-only
  ///     observation RESETS the diff baseline: the model has no tree to diff against
  ///     until the next model-visible tree arrives. A model-visible tree becomes the
  ///     new baseline; otherwise the prior row's baseline is inherited.</summary>
  private (int? State, SortedDictionary<int, LedgerElementRef>? Refs, LedgerWindow? Baseline) ResolveBaseline(
      LedgerKey window, int next, SortedDictionary<int, LedgerElementRef> currentRefs,
      LedgerWindow fingerprint, bool treeShownToModel, bool screenshotOnly)
  {
    if (treeShownToModel && !screenshotOnly)
    {
      return (next, currentRefs, fingerprint);
    }

    return screenshotOnly
      ? (null, null, null)
      : InheritedBaseline(window);
  }

  private (int? State, SortedDictionary<int, LedgerElementRef>? Refs, LedgerWindow? Baseline) InheritedBaseline(
      LedgerKey window)
  {
    if (_entries.TryGetValue(window, out LedgerEntry? prior) && prior is not null)
    {
      return (prior.ModelVisibleState, prior.ModelVisibleRefs, prior.BaselineFingerprint);
    }

    return (null, null, null);
  }

  /// <summary>Validates an element index against the model's visible state:
  ///     ok when the index exists in the CURRENT element set; ELEMENT_UNAVAILABLE
  ///     when the window is current but the index is absent (renumbered tree);
  ///     STALE_STATE when the window was replaced since the model last looked.</summary>
  public LedgerIndexCheck ValidateIndex(LedgerKey window, int index)
  {
    _ = _entries.TryGetValue(window, out LedgerEntry? found);
    return Validate(found, index);
  }

  private static LedgerIndexCheck Validate(LedgerEntry? entry, int index) => entry switch
  {
    null => new LedgerIndexCheck(false, ComputerErrorCodes.ElementUnavailable,
        "no observation of this window is on record; observe first."),
    _ when entry.ModelVisibleState is not int => new LedgerIndexCheck(false, ComputerErrorCodes.StaleState,
        "the model has not seen this window's current element tree; observe first."),
    _ when ReplacedSinceLastLook(entry) => new LedgerIndexCheck(false, ComputerErrorCodes.StaleState,
        $"the window changed since the model's last look (state s-{entry.ModelVisibleState}); observe first."),
    _ when !entry.CurrentRefs.ContainsKey(index) => new LedgerIndexCheck(false,
        ComputerErrorCodes.ElementUnavailable,
        $"element index {index} does not exist in the latest observation of this window (present: {string.Join(", ", entry.CurrentRefs.Keys)})."),
    _ => new LedgerIndexCheck(true, null, null),
  };

  /// <summary>True when the window's current fingerprint differs from the one
  ///     backing the model's last visible look.</summary>
  private static bool ReplacedSinceLastLook(LedgerEntry entry) => entry.BaselineFingerprint is LedgerWindow baseline
    && !baseline.Equals(entry.CurrentFingerprint);

  /// <summary>The element refs of the window's LATEST observation, keyed by sparse index;
  ///     null when no observation of the window is on record. A selector resolves against
  ///     these rather than against the model-visible baseline, because a control named by
  ///     role and name is addressable whatever the model has already seen.</summary>
  public IReadOnlyDictionary<int, LedgerElementRef>? TryGetCurrentRefs(LedgerKey window)
  {
    ArgumentNullException.ThrowIfNull(window);
    return _entries.TryGetValue(window, out LedgerEntry? entry) ? entry.CurrentRefs : null;
  }

  /// <summary>Resolves a role-and-name selector against one observation's element refs.
  ///     <para>An EXACT name match wins outright; only when no element carries the exact
  ///     name does a case-insensitive comparison apply. The order is what stops a page
  ///     holding both 'Open' and 'open' from resolving 'open' to the wrong control.</para>
  ///     <para>Role matching is case-insensitive and compares the rendered role string the
  ///     observe rows carry, so the model can copy a role straight off a row.</para>
  ///     <para>Zero matches is ELEMENT_UNAVAILABLE naming what was searched; more than one
  ///     match is AMBIGUOUS_ELEMENT listing every candidate's index, role, name and box, so
  ///     the caller can address one by index instead of observing again.</para></summary>
  /// <param name="refs">The observation's element refs, keyed by sparse index.</param>
  /// <param name="role">The role to match, or null to match on name alone.</param>
  /// <param name="name">The name to match, or null to match on role alone.</param>
  internal static Result<int> ResolveSelector(IReadOnlyDictionary<int, LedgerElementRef> refs,
      string? role, string? name)
  {
    ArgumentNullException.ThrowIfNull(refs);
    if (role is null && name is null)
    {
      return Result.Failure<int>(new DomainError(ComputerErrorCodes.ElementUnavailable,
          "an element selector needs a role, a name, or both; observe first to see the roles and names the window carries."));
    }

    List<KeyValuePair<int, LedgerElementRef>> byRole = [.. refs.Where(r => RoleMatches(r.Value, role))];
    List<KeyValuePair<int, LedgerElementRef>> matches = NarrowByName(byRole, name);
    return matches.Count switch
    {
      0 => Result.Failure<int>(new DomainError(ComputerErrorCodes.ElementUnavailable,
          $"no element matches {SelectorText(role, name)} in the latest observation of this window ({refs.Count} element(s) present); observe first to see what it carries.")),
      1 => Result.Success(matches[0].Key),
      _ => Result.Failure<int>(new DomainError(ComputerErrorCodes.AmbiguousElement,
          $"{matches.Count} elements match {SelectorText(role, name)}: {Candidates(matches)}. Address one by index instead of by selector.")),
    };
  }

  /// <summary>Resolves an element handle against one observation's element refs. A handle is
  ///     the element's runtime id, which holds for the life of the owning window, so this is
  ///     the addressing form that survives the tree being renumbered: the answer is the
  ///     element's CURRENT index in that observation.
  ///     <para>A handle the observation does not carry is ELEMENT_UNAVAILABLE naming the
  ///     handle and telling the caller to observe again. A row whose runtime id could not be
  ///     read carries no handle, so no handle can ever resolve to it.</para></summary>
  /// <param name="refs">The observation's element refs, keyed by sparse index.</param>
  /// <param name="handle">The handle to resolve, as an observe row renders it.</param>
  internal static Result<int> ResolveHandle(IReadOnlyDictionary<int, LedgerElementRef> refs, string handle)
  {
    ArgumentNullException.ThrowIfNull(refs);
    ArgumentException.ThrowIfNullOrEmpty(handle);
    foreach ((int index, LedgerElementRef element) in refs)
    {
      if (string.Equals(element.Handle, handle, StringComparison.Ordinal))
      {
        return Result.Success(index);
      }
    }

    return Result.Failure<int>(new DomainError(ComputerErrorCodes.ElementUnavailable,
        $"no element in the latest observation of this window carries handle '{handle}' ({refs.Count} element(s) present); observe again to see the handles the window carries now."));
  }

  /// <summary>True when the ref's role matches the selector's role; a null role matches
  ///     every element, because the caller is then matching on name alone.</summary>
  private static bool RoleMatches(LedgerElementRef element, string? role) =>
    role is null || string.Equals(element.Role, role, StringComparison.OrdinalIgnoreCase);

  /// <summary>Narrows the role matches by name: an exact match wins outright, and only
  ///     when nothing matches exactly does a case-insensitive comparison apply.</summary>
  private static List<KeyValuePair<int, LedgerElementRef>> NarrowByName(
      List<KeyValuePair<int, LedgerElementRef>> byRole, string? name)
  {
    if (name is null)
    {
      return byRole;
    }

    List<KeyValuePair<int, LedgerElementRef>> exact =
        [.. byRole.Where(r => string.Equals(r.Value.Title, name, StringComparison.Ordinal))];
    return exact.Count > 0
      ? exact
      : [.. byRole.Where(r => string.Equals(r.Value.Title, name, StringComparison.OrdinalIgnoreCase))];
  }

  /// <summary>The selector as the failure messages name it, so the caller reads back what
  ///     it searched for rather than a paraphrase.</summary>
  private static string SelectorText(string? role, string? name) => (role, name) switch
  {
    (null, { } onlyName) => $"name '{onlyName}'",
    ({ } onlyRole, null) => $"role '{onlyRole}'",
    ({ } withRole, { } withName) => $"role '{withRole}' and name '{withName}'",
    _ => "no selector",
  };

  /// <summary>One line per ambiguous candidate: its index, role, name, and box, which is
  ///     everything the caller needs to address one of them by index.</summary>
  private static string Candidates(List<KeyValuePair<int, LedgerElementRef>> matches) =>
    string.Join("; ", matches.Select(static m => CandidateText(m.Key, m.Value)));

  /// <summary>One candidate as the ambiguity message names it: its index, role, name, and
  ///     box, which is everything needed to address it by index instead.</summary>
  private static string CandidateText(int index, LedgerElementRef element) =>
    string.Create(CultureInfo.InvariantCulture,
        $"index {index} role '{element.Role}' name '{element.Title}' box={BoxText(element.Bounds)}");

  /// <summary>The candidate's screen rect as [x,y,w,h]. The ledger records the capture's own
  ///     bounds, which are screen pixels rather than the delivered raster's, so the message
  ///     labels them as such rather than implying the row's box space.</summary>
  private static string BoxText(int[] bounds) => bounds.Length < 4
    ? "[unknown]"
    : string.Create(CultureInfo.InvariantCulture, $"[{bounds[0]},{bounds[1]},{bounds[2]},{bounds[3]}]") + " (screen)";

  /// <summary>The diff baseline for the window: the state id and per-element
  ///     role+title pairs of the last tree the model saw; null after a reset
  ///     (screenshot-only observation) or before any model-visible tree.</summary>
  public LedgerDiffBase? TryGetDiffBase(LedgerKey window)
  {
    _ = _entries.TryGetValue(window, out LedgerEntry? found);
    return DiffBase(found);
  }

  private static LedgerDiffBase? DiffBase(LedgerEntry? entry) => entry switch
  {
    null => null,
    _ when entry.ModelVisibleState is int visible && entry.ModelVisibleRefs is SortedDictionary<int, LedgerElementRef> refs
        => new LedgerDiffBase(LedgerStateId(visible), [.. refs.Values]),
    _ => null,
  };

  /// <summary>The canonical s-&lt;n&gt; state id form.</summary>
  internal static string LedgerStateId(int number) => "s-" + number.ToString(CultureInfo.InvariantCulture);

  private sealed record LedgerEntry(
      int NextStateNumber,
      SortedDictionary<int, LedgerElementRef> CurrentRefs,
      LedgerWindow? CurrentFingerprint,
      LedgerWindow? BaselineFingerprint,
      int? ModelVisibleState,
      SortedDictionary<int, LedgerElementRef>? ModelVisibleRefs);
}

/// <summary>Surface ledger key: pid plus the broker's window id for one window of one app,
///     or <see cref="Display"/> for one display.</summary>
public sealed record LedgerKey(int Pid, int WindowId)
{
  /// <summary>One display, keyed by its index. A display belongs to no process, so its key
  ///     carries pid 0 - a pid no window ever has, which keeps a display's element table from
  ///     ever being read as a window's.</summary>
  public static LedgerKey Display(int monitorIndex) => new(0, monitorIndex);
}

/// <summary>Window fingerprint for staleness: title and global rect. Two
///     captures of the same window id with different fingerprints mean the
///     window was replaced.</summary>
public sealed record LedgerWindow(string Title, int X, int Y, int Width, int Height);

/// <summary>One element identity row of a tree fingerprint: role, title, the element's
///     screen bounds as {x,y,w,h}, and its handle. The bounds are carried so an ambiguous
///     selector can name where each candidate is, which is what lets the caller pick an
///     index instead of observing again. The handle is carried because it is the element's
///     identity across observations, so handle-to-index resolution happens here.
///     <para>Equality is structural over the bounds: two rows naming the same element are
///     equal whatever array instance each was built from.</para>
///     </summary>
public sealed record LedgerElementRef(string Role, string Title, int[] Bounds, string? Handle)
{
  /// <summary>True when every member matches, with the bounds compared element by element.
  ///     </summary>
  public bool Equals(LedgerElementRef? other) => other is not null
    && string.Equals(Role, other.Role, StringComparison.Ordinal)
    && string.Equals(Title, other.Title, StringComparison.Ordinal)
    && string.Equals(Handle, other.Handle, StringComparison.Ordinal)
    && Bounds.AsSpan().SequenceEqual(other.Bounds);

  /// <inheritdoc />
  public override int GetHashCode() => HashCode.Combine(
    StringComparer.Ordinal.GetHashCode(Role),
    StringComparer.Ordinal.GetHashCode(Title),
    Bounds.Length);
}

/// <summary>Result of ValidateIndex: ok, or the surface code naming the failure
///     (ELEMENT_UNAVAILABLE or STALE_STATE) plus a human message.</summary>
public sealed record LedgerIndexCheck(bool Ok, string? Error, string? Message);

/// <summary>The model-visible tree fingerprint: state id and role+title pairs.
///     </summary>
public sealed record LedgerDiffBase(string StateId, IReadOnlyList<LedgerElementRef> Elements);
