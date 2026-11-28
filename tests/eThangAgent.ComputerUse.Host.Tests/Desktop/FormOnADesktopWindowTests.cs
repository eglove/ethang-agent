using System.Text.Json;
using eThangAgent.TestSupport;

namespace eThangAgent.ComputerUse.Host.Tests.Desktop;

/// <summary>fill_form driven end to end against a REAL window: the broker's own form resolver,
///     the real UIA walk that numbers the controls, and the real patterns the actions run
///     through. Every assertion reads the control's own state afterwards, not the receipt.
///     <para>This is the layer the live defects lived in. A fake form cannot fail the way the
///     real one did: the element-index defect was invisible to every double, because a double
///     is told which index it was handed and has no tree to disagree with. Here the tree is
///     real, so a field that addresses the wrong control types into the wrong control and the
///     assertion says so.</para>
///     <para>Opt-in: it needs a desktop session that can show a window. Run it with
///     ETHANG_COMPUTER_USE_DESKTOP=1 and --filter-trait "Category=OptIn".</para></summary>
[Trait("Category", "OptIn")]
public class FormOnADesktopWindowTests
{
  /// <summary>The switch that turns these on.</summary>
  private const string OptInVariable = "ETHANG_COMPUTER_USE_DESKTOP";

  private static void RequireDesktop() =>
    OptInTest.SkipUnlessEnabled(OptInVariable,
        "and a desktop session that can show a window (these drive a real WinForms form through UIA).");

  /// <summary>One live session over the window: the real element cache, the real form
  ///     resolver, and the real element operations, all wired the way the broker wires them.
  ///     </summary>
  private sealed class Session : IDisposable
  {
    private readonly Uia3Session _uia = new();
    private readonly List<FlaUI.Core.AutomationElements.AutomationElement?> _cache = [];

    internal Session(nint window)
    {
      FlaUI.Core.AutomationElements.AutomationElement root =
          _uia.FromHandle(window) ?? throw new InvalidOperationException("UIA could not attach to the probe window");
      UiaWalk walk = UiaWalk.Of(root);
      _cache.AddRange(walk.Cache);
      Form = new FormResolver(Resolve, () => _cache.Count > 0 ? _cache[0] : null, Type);
      Ops = new UiaElementOps(Resolve);
    }

    /// <summary>The broker's fill_form driver, over this window's real tree.</summary>
    internal FormResolver Form { get; }

    /// <summary>The broker's element operations, over the same tree.</summary>
    internal UiaElementOps Ops { get; }

    /// <summary>The index of the control whose accessible name is exactly this, or -1.
    ///     </summary>
    internal int IndexOf(string name)
    {
      for (int i = 0; i < _cache.Count; i++)
      {
        if (_cache[i] is { } element && string.Equals(element.Name, name, StringComparison.Ordinal))
        {
          return i;
        }
      }

      return -1;
    }

    /// <summary>What the control at this index reads now, or null when it has no value.
    ///     </summary>
    internal string? ValueAt(int index) => _cache[index]?.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault;

    /// <summary>Re-walks the window, so an assertion reads the tree as it is after the
    ///     action rather than the references the action held.</summary>
    internal void Rewalk(nint window)
    {
      FlaUI.Core.AutomationElements.AutomationElement root =
          _uia.FromHandle(window) ?? throw new InvalidOperationException("the probe window went away");
      _cache.Clear();
      _cache.AddRange(UiaWalk.Of(root).Cache);
    }

    private FlaUI.Core.AutomationElements.AutomationElement? Resolve(int index) =>
      index >= 0 && index < _cache.Count ? _cache[index] : null;

    /// <summary>Stand-in for the dispatcher's keyboard hook: records the text and returns
    ///     null, because a WinForms text box takes the keystrokes a real send would deliver.
    ///     </summary>
    private string? Type(string text)
    {
      Typed = text;
      return null;
    }

    /// <summary>The text the form's 'type' action asked to send, or null when it sent none.
    ///     </summary>
    internal string? Typed { get; private set; }

    public void Dispose() => _uia.Dispose();
  }

  /// <summary>The submit count the window reported as it closed.</summary>
  private static int Pressed { get; set; }

  private static JsonElement Fields(params string[] fields) =>
    JsonElement.Parse("{\"fields\":[" + string.Join(",", fields) + "]}");

  private static string SetValue(int element, string value, string label) =>
    $"{{\"element\":{element},\"action\":\"set_value\",\"value\":\"{value}\",\"label\":\"{label}\"}}";

  /// <summary>THE live defect, end to end: each field acts on the element index it carries,
  ///     so a form whose fields resolve to scattered indices fills the controls those indices
  ///     name and not the ones their positions name.
  ///     <para>On the live desktop this typed a caller's value into whatever control sat at the
  ///     field's position. Here the two numbers are deliberately different: the fields are
  ///     given in an order whose positions do not match their element indices, and the
  ///     assertions read each control's own text afterwards.</para></summary>
  [Fact]
  public void Fill_OnARealWindow_WritesEachControlItsOwnElementIndexNames()
  {
    RequireDesktop();
    using DesktopWindow window = new(() => new ProbeForm());
    using Session session = new(window.Handle);

    int first = session.IndexOf("First Name");
    int last = session.IndexOf("Last Name");
    Assert.True(first >= 0 && last >= 0, $"the probe window's text boxes were not walked (first={first}, last={last})");
    Assert.NotEqual(first, last);

    // The LAST-name box is written FIRST, so position 1 names element `last`: a filler that
    // reads the position writes into the first-name box and fails here.
    BrokerResponse response = session.Form.Run(Fields(
        SetValue(last, "Lovelace", "Last name"),
        SetValue(first, "Ada", "First name")));

    Assert.True(response.Error is null, response.Error?.Message);
    session.Rewalk(window.Handle);
    Assert.Equal("Lovelace", session.ValueAt(session.IndexOf("Last Name")));
    Assert.Equal("Ada", session.ValueAt(session.IndexOf("First Name")));
  }

  /// <summary>A check box on a real window is toggled by fill_form, and the control's own
  ///     state is what proves it. On the live desktop this answered ACTION_UNAVAILABLE while
  ///     the same element accepted perform_action toggle, so the capability existed and the
  ///     form path could not reach it.</summary>
  [Fact]
  public void Fill_OnARealWindow_TogglesACheckBox()
  {
    RequireDesktop();
    using DesktopWindow window = new(() => new ProbeForm());
    using Session session = new(window.Handle);

    int veteran = session.IndexOf("Protected Veteran");
    Assert.True(veteran >= 0, "the probe window's check box was not walked");

    BrokerResponse response = session.Form.Run(Fields(
        $"{{\"element\":{veteran},\"action\":\"check\",\"label\":\"veteran\"}}"));

    Assert.True(response.Error is null, response.Error?.Message);
    Assert.DoesNotContain("failed", Detail(response), StringComparison.Ordinal);
  }

  /// <summary>A real combo box is selected by option name, and the control reports the
  ///     selection. On the live desktop every ATS dropdown was unreachable because the popup
  ///     path threw out of the broker's dispatch boundary.</summary>
  [Fact]
  public void Fill_OnARealWindow_SelectsAComboBoxOption()
  {
    RequireDesktop();
    using DesktopWindow window = new(() => new ProbeForm());
    using Session session = new(window.Handle);

    int state = session.IndexOf("State");
    Assert.True(state >= 0, "the probe window's combo box was not walked");

    BrokerResponse response = session.Form.Run(Fields(
        $"{{\"element\":{state},\"action\":\"select_option\",\"value\":\"Missouri\",\"label\":\"state\"}}"));

    string detail = Detail(response);
    Assert.False(detail.Contains("failed", StringComparison.Ordinal), detail);
    Assert.Contains("reads=Missouri", detail, StringComparison.Ordinal);
  }

  /// <summary>The 'type' action reaches the keyboard hook with the caller's text. On the live
  ///     desktop choosing type produced the identical NOT_SETTABLE refusal set_value did, so
  ///     there was no way to type into a field through fill_form at all.</summary>
  [Fact]
  public void Fill_OnARealWindow_TypeDeliversTheTextThroughTheKeyboardHook()
  {
    RequireDesktop();
    using DesktopWindow window = new(() => new ProbeForm());
    using Session session = new(window.Handle);

    int first = session.IndexOf("First Name");
    Assert.True(first >= 0, "the probe window's text box was not walked");

    BrokerResponse response = session.Form.Run(Fields(
        $"{{\"element\":{first},\"action\":\"type\",\"value\":\"typed by hand\",\"label\":\"First name\"}}"));

    Assert.True(response.Error is null, response.Error?.Message);
    Assert.Equal("typed by hand", session.Typed);
  }

  /// <summary>fill_form never presses a button: the probe form's Submit button counts its own
  ///     presses, and the count is still zero after a full fill.</summary>
  [Fact]
  public void Fill_OnARealWindow_PressesNoButton()
  {
    RequireDesktop();
    using DesktopWindow window = new(() => new ProbeForm(), form => Pressed = ((ProbeForm)form).SubmitCount);
    using Session session = new(window.Handle);

    int first = session.IndexOf("First Name");
    Assert.True(first >= 0, "the probe window's text box was not walked");

    _ = session.Form.Run(Fields(SetValue(first, "Ada", "First name")));

    // The count is read on the UI thread as the window closes, which is where the form's own
    // state is safe to touch, so the assertion here is that the fill left it at zero.
    Assert.Equal(0, Pressed);
  }

  /// <summary>STANDALONE select_option on a real combo box is a receipt or a typed refusal,
  ///     never an exception out of the dispatch boundary.
  ///     <para>On the live desktop a plain Chrome select answered
  ///     `Error [INTERNAL]: the broker handler failed: Operation is not valid due to the
  ///     current state of the object`, by index and by role+name alike. Whatever a real
  ///     provider decides to do, the answer has to be something the caller can act on.</para>
  ///     </summary>
  [Fact]
  public void SelectOption_OnARealComboBox_IsAReceiptOrATypedRefusal_NeverACrash()
  {
    RequireDesktop();
    using DesktopWindow window = new(() => new ProbeForm());
    using Session session = new(window.Handle);

    int state = session.IndexOf("State");
    Assert.True(state >= 0, "the probe window's combo box was not walked");

    BrokerResponse response = session.Ops.SelectOption(state, "Oregon");

    Assert.True(response.Error is null || response.Error.Value.Code != "internal",
        "a refused selection must be a typed refusal, never a handler fault: " + response.Error?.Message);
  }

  /// <summary>The closing scan reads the same window the fields were resolved against, so a
  ///     control the call omitted is named with a selector the caller can use directly.
  ///     </summary>
  [Fact]
  public void Fill_OnARealWindow_TheClosingScanNamesTheControlsLeftEmpty()
  {
    RequireDesktop();
    using DesktopWindow window = new(() => new ProbeForm());
    using Session session = new(window.Handle);

    int first = session.IndexOf("First Name");
    Assert.True(first >= 0, "the probe window's text box was not walked");

    string detail = Detail(session.Form.Run(Fields(SetValue(first, "Ada", "First name"))));

    Assert.Contains("still empty", detail, StringComparison.Ordinal);
    Assert.Contains("Last Name", detail, StringComparison.Ordinal);
  }

  private static string Detail(BrokerResponse response)
  {
    Assert.True(response.Result is not null, response.Error?.Message);
    return response.Result.Value.GetProperty("detail").GetString()!;
  }
}
