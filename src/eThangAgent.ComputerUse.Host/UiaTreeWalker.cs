using System.Globalization;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Patterns;

namespace eThangAgent.ComputerUse.Host;

/// <summary>One walked element row (task 17): the spec 3.1 wire fields. Index is
///     assigned at walk order; bounds is the screen-rect int[4] {x,y,w,h}; actions are
///     pattern-derived (Invoke => press/invoke); container sampling caps children and
///     records children_total/children_shown/children_offset.</summary>
#pragma warning disable CA1819 // Named decision: bounds is the wire cell int[4] {x,y,w,h} copied verbatim; a copy per row allocates for nothing.
public sealed record UiaElementRow(
  int Index,
  string Role,
  string Kind,
  string? Title,
  string? Value,
  int[] Bounds,
  bool Enabled,
  bool Editable,
  IReadOnlyList<string> Actions,
  bool Focused,
  bool Selected,
  bool Pressable,
  bool HasMenu,
  int? ChildrenTotal,
  int? ChildrenShown,
  int? ChildrenOffset)
{
  /// <summary>The container-sampling cap: above this many children the walker records
  ///     totals and samples evenly instead of walking every child.</summary>
  public const int ContainerChildCap = 100;
#pragma warning restore CA1819

  /// <summary>The element's handle: the UIA runtime id rendered as lowercase hex joined by
  ///     '.', or null when the runtime id could not be read. A handle names the control for
  ///     the life of its owning window, so it survives the tree being renumbered.</summary>
  public string? Handle { get; init; }
}

/// <summary>The scroll state one element's scroll pattern reports: how far down it is
///     scrolled and how much of its content is visible, as percentages, plus the horizontal
///     extent. A value of -1 in either percent is UIA's NoScroll sentinel, which means that
///     axis does not scroll.</summary>
public readonly record struct ScrollReading(
  double VerticalPercent,
  double VerticalViewPercent,
  bool HorizontallyScrollable,
  double HorizontalPercent);

/// <summary>The element rows of one window, in walk order, with the runtime elements
///     the element-op dispatcher resolves model indices against. The cache holds null
///     for a row whose element vanished mid-walk: the row is still reported so indices
///     stay dense, and an operation aimed at it answers element_unavailable.
///     <para>The walk is COMPLETE: every element within the depth cap is collected, and
///     the caller selects the window it shows. Truncating here instead would leave the
///     caller unable to say how much it withheld, and unable to reach what it cut.</para></summary>
public sealed record UiaWalk(IReadOnlyList<object> Rows, IReadOnlyList<AutomationElement?> Cache)
{
  /// <summary>An empty walk: no rows, no cached elements.</summary>
  public static UiaWalk Empty { get; } = new([], []);

  /// <summary>True when the depth cap cut the tree short, so <see cref="Rows"/> is a
  ///     floor on the element count rather than the whole tree.</summary>
  public bool Truncated { get; init; }

  /// <summary>The depth cap: deeper subtrees are not walked, because a tree that deep is
  ///     layout scaffolding rather than content.</summary>
  public const int DepthCap = 12;

  /// <summary>Walks one window's element tree from its root element.</summary>
  public static UiaWalk Of(AutomationElement root)
  {
    List<object> rows = [];
    List<AutomationElement?> cache = [];
    bool truncated = Walk(root, rows, cache, 0);
    return new UiaWalk(rows, cache) { Truncated = truncated };
  }

  /// <summary>Walks several top-level roots as ONE tree: each root is a depth-0 row and its
  ///     subtree follows, so a set of windows shares one index space and a control is
  ///     addressed the same way it is inside a single window.</summary>
  public static UiaWalk OfRoots(IReadOnlyList<AutomationElement> roots)
  {
    ArgumentNullException.ThrowIfNull(roots);
    List<object> rows = [];
    List<AutomationElement?> cache = [];
    bool truncated = false;
    foreach (AutomationElement root in roots)
    {
      try
      {
        truncated |= Walk(root, rows, cache, 0);
      }
      catch (Exception ex) when (ex is ElementNotAvailableException or FlaUIException or COMException)
      {
        // One window that refuses to be walked is skipped: the display's OTHER windows are
        // still what the caller asked to see, and a row already collected stays valid because
        // an index is the cache position it was written at.
      }
    }

    return new UiaWalk(rows, cache) { Truncated = truncated };
  }

  /// <summary>Walks one element and its subtree; true when the depth cap stopped it short
  ///     of the whole subtree, which the caller reports rather than hides.</summary>
  private static bool Walk(AutomationElement element, List<object> rows, List<AutomationElement?> cache, int depth)
  {
    int index = cache.Count;
    cache.Add(element);
    rows.Add(RowFor(index, element, depth));
    if (depth >= DepthCap)
    {
      // A node at the cap may still have children; the tree below it is not collected.
      return ChildrenOf(element).Count > 0;
    }

    bool truncated = false;
    foreach (AutomationElement child in InWalkOrder(ChildrenOf(element)))
    {
      truncated |= Walk(child, rows, cache, depth + 1);
    }

    return truncated;
  }

  /// <summary>The walk rank of a control type: lower ranks are walked first. A browser
  ///     window's control-view children lead with the tab strip, toolbar and omnibox, so an
  ///     unranked walk spends a page-sized slice on chrome while the document - the thing
  ///     the caller came for - sits far past it. Content-bearing roles therefore rank ahead
  ///     of window chrome, and an unrecognised role ranks with content because burying it
  ///     late is the failure that costs the caller the thing it asked for.</summary>
  internal static int RankFor(ControlType type) =>
    Ranks.TryGetValue(type, out int rank) ? rank : DefaultRank;

  /// <summary>The rank every role that no table entry names falls into: the container
  ///     rank, because an unrecognised role is more likely to hold content than to be
  ///     window chrome.</summary>
  private const int DefaultRank = 1;

  /// <summary>Role to walk rank. Content first, then containers, then interactive
  ///     leaves, then navigation chrome, then window chrome.</summary>
  private static readonly Dictionary<ControlType, int> Ranks = new()
  {
    [ControlType.Document] = 0,
    [ControlType.Custom] = 0,
    [ControlType.Edit] = 0,
    [ControlType.Text] = 0,
    [ControlType.Pane] = 1,
    [ControlType.Group] = 1,
    [ControlType.List] = 1,
    [ControlType.ListItem] = 1,
    [ControlType.Button] = 2,
    [ControlType.Hyperlink] = 2,
    [ControlType.CheckBox] = 2,
    [ControlType.RadioButton] = 2,
    [ControlType.Tab] = 3,
    [ControlType.TabItem] = 3,
    [ControlType.Tree] = 3,
    [ControlType.TreeItem] = 3,
    [ControlType.MenuBar] = 3,
    [ControlType.Menu] = 3,
    [ControlType.MenuItem] = 3,
    [ControlType.ToolBar] = 5,
    [ControlType.StatusBar] = 5,
    [ControlType.TitleBar] = 5,
    [ControlType.ScrollBar] = 5,
  };

  /// <summary>Orders sibling control types by <see cref="RankFor"/>, keeping the walk's
  ///     own order within a rank (a stable sort: siblings of equal rank stay as the
  ///     automation tree presented them).</summary>
  internal static IReadOnlyList<ControlType> OrderChildren(IReadOnlyList<ControlType> children) =>
    [.. children.Select((type, position) => (type, position))
      .OrderBy(entry => RankFor(entry.type))
      .ThenBy(entry => entry.position)
      .Select(entry => entry.type)];

  /// <summary>The children in walk order: content-bearing subtrees first, so a page-sized
  ///     slice of the walk carries what the caller asked for rather than window chrome.
  ///     Siblings of equal rank keep the automation tree's own order.</summary>
  private static List<AutomationElement> InWalkOrder(List<AutomationElement> children) =>
    children.Count < 2
      ? children
      : [.. children
      .Select((element, position) => (element, position, rank: RankFor(RoleOf(element))))
      .OrderBy(entry => entry.rank)
      .ThenBy(entry => entry.position)
      .Select(entry => entry.element)];

  /// <summary>An element's control type, or Custom when it vanished mid-walk.</summary>
  private static ControlType RoleOf(AutomationElement element)
  {
    try
    {
      return element.ControlType;
    }
    catch (ElementNotAvailableException)
    {
      return ControlType.Custom;
    }
  }

  /// <summary>The children to descend into. The control view stops at a frame's document
  ///     node, so a cross-origin iframe - an application form embedded in a host page, the
  ///     common shape of a job-application portal - contributes one opaque Document row and
  ///     nothing inside it is reachable, addressable, or scrollable. A frame or document
  ///     node is therefore descended through the raw view, which is where the hosted content
  ///     lives; every other element keeps the control view so the tree stays free of the raw
  ///     view's layout noise.</summary>
  private static List<AutomationElement> ChildrenOf(AutomationElement element) =>
    IsFrameNode(element) ? RawChildren(element) : ControlChildren(element);

  /// <summary>The control-view children: what an ordinary element exposes to a screen
  ///     reader.</summary>
  private static List<AutomationElement> ControlChildren(AutomationElement element)
  {
    try
    {
      return [.. element.FindAllChildren()];
    }
    catch (ElementNotAvailableException)
    {
      return [];
    }
  }

  /// <summary>The raw-view children of a frame node. A frame's hosted document is reachable
  ///     only through the raw view, and the raw view also carries the frame's own chrome, so
  ///     the walk keeps only the nodes that can hold content. A frame whose raw view yields
  ///     nothing falls back to its control children rather than contributing no subtree.</summary>
  private static List<AutomationElement> RawChildren(AutomationElement element)
  {
    List<AutomationElement> children = [];
    try
    {
      ITreeWalker walker = element.Automation.TreeWalkerFactory.GetRawViewWalker();
      for (AutomationElement? child = walker.GetFirstChild(element); child is not null; child = walker.GetNextSibling(child))
      {
        children.Add(child);
      }
    }
    catch (ElementNotAvailableException)
    {
      return ControlChildren(element);
    }

    return children.Count > 0 ? children : ControlChildren(element);
  }

  /// <summary>True when the element hosts a separate document whose content the control
  ///     view does not expose: a frame pane or a document node.</summary>
  private static bool IsFrameNode(AutomationElement element)
  {
    try
    {
      return element.ControlType is ControlType.Pane or ControlType.Document;
    }
    catch (ElementNotAvailableException)
    {
      return false;
    }
  }

  private static object RowFor(int index, AutomationElement element, int depth)
  {
    try
    {
      return RowFromLiveElement(index, element, depth);
    }
    catch (ElementNotAvailableException)
    {
      return RowForUnavailableElement(index);
    }
  }

  private static object RowFromLiveElement(int index, AutomationElement element, int depth)
  {
    Rectangle bounds = element.BoundingRectangle;
    string role = element.ControlType.ToString();
    string name = element.Name ?? string.Empty;
    bool pressable = element.Patterns.Invoke.IsSupported;
    bool toggleable = element.Patterns.Toggle.IsSupported;
    string[] actions = ActionsFor(pressable, toggleable);
    bool valueBacked = element.Patterns.Value.IsSupported;
    string? value = ElementValue(element, valueBacked);
    bool selected = element.Patterns.SelectionItem.IsSupported;
    bool hasMenu = element.ControlType == ControlType.Menu;
    object? scroll = ScrollObject(element);
    return new
    {
      index,
      role,
      kind = depth == 0 ? "window" : "control",
      title = name,
      value,
      bounds = new[] { bounds.X, bounds.Y, bounds.Width, bounds.Height },
      enabled = element.IsEnabled,
      editable = valueBacked,
      actions,
      focused = element.Properties.HasKeyboardFocus.ValueOrDefault,
      selected,
      pressable = pressable || toggleable,
      has_menu = hasMenu,
      children_total = (int?)null,
      children_shown = (int?)null,
      children_offset = (int?)null,
      scroll,
      handle = HandleFor(element.Properties.RuntimeId.ValueOrDefault),
    };
  }

  /// <summary>The handle for one runtime id: its elements as lowercase hex, joined by '.'.
  ///     Null for a null or empty runtime id, which is what an element whose runtime id
  ///     cannot be read reports - such a row carries no handle and no handle target can
  ///     name it.</summary>
  internal static string? HandleFor(int[]? runtimeId) =>
    runtimeId is not { Length: > 0 }
      ? null
      : string.Join('.', runtimeId.Select(static part => part.ToString("x", CultureInfo.InvariantCulture)));

  /// <summary>The element's scroll state on the wire, or null when it does not scroll.
  ///     The pattern is read here, during the walk, so a scroll position costs no second
  ///     round trip per element.</summary>
  private static object? ScrollObject(AutomationElement element) =>
    ScrollReadingOf(element) is { } reading
      ? new
      {
        vertical_percent = reading.VerticalPercent,
        view_percent = reading.VerticalViewPercent,
        horizontally_scrollable = reading.HorizontallyScrollable,
        horizontal_percent = reading.HorizontalPercent,
      }
      : null;

  /// <summary>Reads the element's scroll pattern into a <see cref="ScrollReading"/>; null
  ///     when the element supports no scroll pattern or reports no vertical scroll.</summary>
  private static ScrollReading? ScrollReadingOf(AutomationElement element)
  {
    IScrollPattern? pattern = element.Patterns.Scroll.PatternOrDefault;
    if (pattern is null)
    {
      return null;
    }

    try
    {
      return ScrollReadingFor(
        supported: true,
        verticalPercent: Read(pattern.VerticalScrollPercent),
        verticalViewPercent: Read(pattern.VerticalViewSize),
        horizontallyScrollable: pattern.HorizontallyScrollable.ValueOrDefault,
        horizontalPercent: Read(pattern.HorizontalScrollPercent));
    }
    catch (ElementNotAvailableException)
    {
      return null;
    }

    static double Read(AutomationProperty<double> property) =>
      property.TryGetValue(out double value) ? value : ScrollPatternConstants.NoScroll;
  }

  /// <summary>The scroll decision over the pattern's numbers, with no element involved: a
  ///     reading exists only when the pattern is supported and the vertical axis actually
  ///     scrolls. An unsupported property reads as UIA's NoScroll sentinel, so a control
  ///     that cannot scroll is never reported at 0%.</summary>
  /// <param name="supported">True when the element advertises the scroll pattern.</param>
  /// <param name="verticalPercent">How far down the element is scrolled, or NoScroll.</param>
  /// <param name="verticalViewPercent">How much of the content is visible, or NoScroll.</param>
  /// <param name="horizontallyScrollable">True when the horizontal axis scrolls.</param>
  /// <param name="horizontalPercent">How far across the element is scrolled, or NoScroll.</param>
  internal static ScrollReading? ScrollReadingFor(bool supported, double verticalPercent,
      double verticalViewPercent, bool horizontallyScrollable, double horizontalPercent) =>
    !supported || verticalPercent < 0
      ? null
      : new ScrollReading(verticalPercent, verticalViewPercent, horizontallyScrollable, horizontalPercent);

  /// <summary>The action list from the pressable/toggleable pattern flags.</summary>
  private static string[] ActionsFor(bool pressable, bool toggleable)
  {
    return (pressable, toggleable) switch
    {
      (true, true) => ["press", "toggle"],
      (true, false) => ["press"],
      (false, true) => ["toggle"],
      _ => [],
    };
  }

  /// <summary>Reads the Value pattern's current value; a value that vanishes
  ///     mid-read (the element died between the pattern check and the read) is null.</summary>
  private static string? ElementValue(AutomationElement element, bool valueBacked)
  {
    if (!valueBacked || !element.Patterns.Value.TryGetPattern(out IValuePattern? pattern))
    {
      return null;
    }

    try
    {
      return pattern.Value.ValueOrDefault;
    }
    catch (ElementNotAvailableException)
    {
      return null;
    }
  }

  private static object RowForUnavailableElement(int index)
  {
    return new
    {
      index,
      role = "unknown",
      kind = "control",
      title = string.Empty,
      value = (string?)null,
      bounds = new[] { 0, 0, 0, 0 },
      enabled = false,
      editable = false,
      actions = Array.Empty<string>(),
      focused = false,
      selected = false,
      pressable = false,
      has_menu = false,
      children_total = (int?)null,
      children_shown = (int?)null,
      children_offset = (int?)null,
      scroll = (object?)null,
      handle = (string?)null,
    };
  }
}
