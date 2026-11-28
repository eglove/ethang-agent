using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

// JSON002 fires only in the format/IDE host; the fixtures below are deliberately JSON -
// they are the arguments the parser is given, and the pragma pair is the repo's named pattern.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>fill_form's whole loop, driven through a fake form: every field runs in the order
///     given, a failing field is reported without stopping the rest, the closing scan runs
///     ONCE after the last field and names what is still empty with a selector the caller can
///     reuse, and no submit or unnamed button is ever invoked.</summary>
public class FormFillerTests
{
  private const string First = "target {\"type\": \"element\", \"role\": \"Edit\", \"name\": \"First name\"}";
  private const string Last = "target {\"type\": \"element\", \"role\": \"Edit\", \"name\": \"Last name\"}";
  private const string Missing = "target {\"type\": \"element\", \"role\": \"Edit\", \"name\": \"Company\"}";

  /// <summary>A fake form that records every call it receives, in order, so the loop's
  ///     behaviour is asserted rather than inferred from its receipt.</summary>
  private sealed class FakeForm : IFormSurface
  {

    /// <summary>The field indices whose Apply fails, keyed to the code it fails with.
    ///     </summary>
    public Dictionary<int, string> Failures { get; } = [];

    /// <summary>What each field's control reads after its action, keyed by field index.
    ///     </summary>
    public Dictionary<int, string> Reads { get; } = [];

    /// <summary>The controls the closing scan reports as still empty.</summary>
    public List<(string Selector, string Box)> Empty { get; } = [];

    /// <summary>How many times the closing scan ran: the scan is one walk, never one per
    ///     field, and this is the counter that proves it.</summary>
    public int ScanCount { get; private set; }

    /// <summary>Every call the loop made, in order, as 'apply:N' / 'select:N' / 'check:N'.
    ///     </summary>
    public List<string> Calls { get; } = [];

    /// <summary>The calls that would press a button or submit the form. The seam has no such
    ///     operation at all, so this list is the proof that none was attempted: a filler that
    ///     tried one would have to name it here.</summary>
    public IReadOnlyList<string> InvokeCalls =>
      [.. Calls.Where(static c => c.Contains("invoke", StringComparison.Ordinal) || c.Contains("submit", StringComparison.Ordinal))];

    public BrokerResponse Apply(int fieldIndex, string value)
    {
      Calls.Add($"apply:{fieldIndex}");
      return Failures.TryGetValue(fieldIndex, out string? code)
        ? BrokerResponse.Fail(code, $"element {fieldIndex} is not in the broker's latest observation; observe first.")
        : BrokerResponse.Selected(Reads.GetValueOrDefault(fieldIndex, value));
    }

    public BrokerResponse SelectOption(int fieldIndex, string value)
    {
      Calls.Add($"select:{fieldIndex}");
      return Failures.TryGetValue(fieldIndex, out string? code)
        ? BrokerResponse.Fail(code, $"element {fieldIndex} carries no option named '{value}'.")
        : BrokerResponse.Selected(Reads.GetValueOrDefault(fieldIndex, value));
    }

    public BrokerResponse Check(int fieldIndex, string state)
    {
      Calls.Add($"check:{fieldIndex}");
      return Failures.TryGetValue(fieldIndex, out string? code)
        ? BrokerResponse.Fail(code, $"element {fieldIndex} advertises no Toggle pattern.")
        : BrokerResponse.Selected(ToggleText(state));
    }

    private static string ToggleText(string state) => state == "check" ? "checked" : "unchecked";

    public IReadOnlyList<(string Selector, string Box)> EmptyEditableControls()
    {
      ScanCount++;
      return Empty;
    }
  }

  private static FormField Field(int element, string action, string? value = null, string? label = null) =>
    new(element, label ?? $"element {element}", action, value);

  private static string Detail(BrokerResponse response)
  {
    Assert.True(response.Result is not null, response.Error?.Message);
    return response.Result.Value.GetProperty("detail").GetString()!;
  }

  /// <summary>Two fields that both succeed: two ok lines, each stating what the control reads,
  ///     and a closing line saying no editable control is empty.</summary>
  [Fact]
  public void Fill_TwoFieldsThatBothSucceed_ReportsEachAndSaysNothingIsStillEmpty()
  {
    FakeForm form = new();
    form.Reads[0] = "Ada";
    form.Reads[1] = "Lovelace";

    BrokerResponse response = FormFiller.Fill(form, [Field(0, "set_value", "Ada", First), Field(1, "set_value", "Lovelace", Last)]);

    Assert.True(response.Error is null, response.Error?.Message);
    string detail = Detail(response);
    Assert.Contains($"field 1 set_value {First}: ok reads=Ada", detail, StringComparison.Ordinal);
    Assert.Contains($"field 2 set_value {Last}: ok reads=Lovelace", detail, StringComparison.Ordinal);
    Assert.Contains("still empty: none", detail, StringComparison.Ordinal);
    Assert.Equal(1, form.ScanCount);
  }

  /// <summary>A failing field does not stop the loop: all three Apply calls are recorded, in
  ///     the order given, and the middle one's line carries its own typed code.</summary>
  [Fact]
  public void Fill_AFailingField_DoesNotStopTheRest()
  {
    FakeForm form = new();
    form.Failures[1] = "element_unavailable";

    BrokerResponse response = FormFiller.Fill(form, [
      Field(0, "set_value", "Ada", First),
      Field(1, "set_value", "Acme", Missing),
      Field(2, "set_value", "Lovelace", Last),
    ]);

    Assert.True(response.Error is null, response.Error?.Message);
    Assert.Equal(["apply:0", "apply:1", "apply:2"], form.Calls);
    string detail = Detail(response);
    Assert.Contains("field 2 set_value " + Missing + ": failed element_unavailable", detail, StringComparison.Ordinal);
    Assert.Contains("2 of 3 field(s) filled; 1 failed and the rest still ran.", detail, StringComparison.Ordinal);
  }

  /// <summary>The closing scan names the controls still empty, each with the selector that
  ///     addresses it and its box, so a follow-up fill_form can name an omitted control with no
  ///     observe in between.</summary>
  [Fact]
  public void Fill_TheClosingScan_NamesWhatIsStillEmptyWithAReusableSelector()
  {
    FakeForm form = new();
    form.Failures[1] = "element_unavailable";
    form.Empty.Add((Missing, "box=[10,20,200,24] (window-relative)"));

    BrokerResponse response = FormFiller.Fill(form, [
      Field(0, "set_value", "Ada", First),
      Field(1, "set_value", "Acme", Missing),
      Field(2, "set_value", "Lovelace", Last),
    ]);

    string detail = Detail(response);
    Assert.Contains("still empty: 1 editable control(s)", detail, StringComparison.Ordinal);
    Assert.Contains(Missing + " box=[10,20,200,24]", detail, StringComparison.Ordinal);
  }

  /// <summary>The selector the scan reports is one a target accepts: it is the role-and-name
  ///     form the parser admits, so the caller can copy it into a follow-up call verbatim.
  ///     </summary>
  [Fact]
  public void Fill_TheClosingScansSelector_IsOneATargetAccepts()
  {
    FakeForm form = new();
    form.Empty.Add((Missing, "box=[10,20,200,24] (window-relative)"));

    string detail = Detail(FormFiller.Fill(form, [Field(0, "set_value", "Ada", First)]));

    // The selector the scan printed is the target of a follow-up field, parsed by the same
    // parser a caller's call goes through - so the advice is followable, not decorative.
    string selector = """
      {"type": "element", "role": "Edit", "name": "Company"}
      """;
    Assert.Contains(selector, detail, StringComparison.Ordinal);
    Result<ComputerToolInput> parsed = ComputerToolInput.Create(
      $"{{\"action\":\"fill_form\",\"timeoutSeconds\":30,\"fields\":[{{\"target\":{selector},\"action\":\"set_value\",\"value\":\"Acme\"}}]}}");
    Assert.True(parsed.IsSuccess, parsed.IsSuccess ? string.Empty : parsed.Error.Message);
    Assert.Equal("Company", parsed.Value.Fields![0].Target.Name);
  }

  /// <summary>The scan is ONE walk, after the last field: a five-field form scans once, never
  ///     once per field.</summary>
  [Fact]
  public void Fill_AFiveFieldForm_ScansExactlyOnce()
  {
    FakeForm form = new();

    _ = FormFiller.Fill(form, [.. Enumerable.Range(0, 5).Select(i => Field(i, "set_value", $"v{i}"))]);

    Assert.Equal(1, form.ScanCount);
  }

  /// <summary>No submit and no unnamed button is invoked: the seam has no such operation, so
  ///     the recorded calls hold none - and the fields that ran are exactly the ones named.
  ///     </summary>
  [Fact]
  public void Fill_InvokesNoButtonAndNoSubmit()
  {
    FakeForm form = new();

    _ = FormFiller.Fill(form, [Field(0, "set_value", "Ada"), Field(1, "check", null)]);

    Assert.Empty(form.InvokeCalls);
    Assert.Equal(["apply:0", "check:1"], form.Calls);
  }

  /// <summary>check and uncheck route to the toggle surface with the state they name, and a
  ///     control that advertises no Toggle fails that field while the loop continues.
  ///     </summary>
  [Fact]
  public void Fill_CheckAndUncheck_RouteToTheToggleAndAFailureContinues()
  {
    FakeForm form = new();
    form.Failures[1] = "action_unavailable";

    BrokerResponse response = FormFiller.Fill(form, [
      Field(0, "check", null),
      Field(1, "uncheck", null),
      Field(2, "check", null),
    ]);

    Assert.Equal(["check:0", "check:1", "check:2"], form.Calls);
    string detail = Detail(response);
    Assert.Contains("field 1 check element 0: ok reads=checked", detail, StringComparison.Ordinal);
    Assert.Contains("field 2 uncheck element 1: failed action_unavailable", detail, StringComparison.Ordinal);
    Assert.Contains("field 3 check element 2: ok reads=checked", detail, StringComparison.Ordinal);
  }

  /// <summary>select_option routes to the selection surface with the value it names.</summary>
  [Fact]
  public void Fill_SelectOption_RoutesToTheSelectionSurface()
  {
    FakeForm form = new();
    form.Reads[0] = "Yes";

    BrokerResponse response = FormFiller.Fill(form, [Field(0, "select_option", "Yes")]);

    Assert.Equal(["select:0"], form.Calls);
    Assert.Contains("field 1 select_option element 0: ok reads=Yes", Detail(response), StringComparison.Ordinal);
  }

  /// <summary>A call whose every field failed reports action_sent=false: nothing it asked for
  ///     took, so claiming a dispatch happened would be the lie the receipt exists to prevent.
  ///     </summary>
  [Fact]
  public void Fill_WhenEveryFieldFails_ReportsNothingWasSent()
  {
    FakeForm form = new();
    form.Failures[0] = "element_unavailable";

    BrokerResponse response = FormFiller.Fill(form, [Field(0, "set_value", "Ada")]);

    Assert.True(response.Result is not null, response.Error?.Message);
    Assert.False(response.Result.Value.GetProperty("action_sent").GetBoolean());
  }

  /// <summary>The field-count bounds: 1 and 50 fill, 0 and 51 are refused naming the limit,
  ///     and nothing is dispatched for a refused count.</summary>
  [Theory]
  [InlineData(1, true)]
  [InlineData(50, true)]
  [InlineData(0, false)]
  [InlineData(51, false)]
  public void Fill_TheFieldCountBounds_AreOneToFifty(int count, bool accepted)
  {
    FakeForm form = new();

    BrokerResponse response = FormFiller.Fill(form, [.. Enumerable.Range(0, count).Select(i => Field(i, "set_value", $"v{i}"))]);

    if (accepted)
    {
      Assert.True(response.Error is null, response.Error?.Message);
      Assert.Equal(count, form.Calls.Count);
    }
    else
    {
      Assert.True(response.Error is not null, "a field count outside the bounds must be refused");
      Assert.Equal("invalid_request", response.Error.Value.Code);
      Assert.Contains("between 1 and 50", response.Error.Value.Message, StringComparison.Ordinal);
      Assert.Contains($"carried {count}", response.Error.Value.Message, StringComparison.Ordinal);
      Assert.Empty(form.Calls);
    }
  }
}
