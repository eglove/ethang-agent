using System.Text.Json;

namespace eThangAgent.ComputerUse.Host;

/// <summary>What one fill_form field can ask a form to do, and nothing else. The surface
///     answers a BrokerResponse per call, so a failure is a typed value the loop records
///     rather than an exception it has to catch. A real UIA form is adapted onto it; tests
///     drive it with a fake, because an AutomationElement cannot be constructed without a
///     62-member framework double.</summary>
internal interface IFormSurface
{
  /// <summary>Writes value into the field's control through its Value pattern and reads it
  ///     back.</summary>
  /// <param name="field">The field to fill. Its ELEMENT index is the control addressed: it is
  ///     never the field's position in the array, which addresses a different control.</param>
  /// <param name="value">The value to write.</param>
  BrokerResponse Apply(FormField field, string value);

  /// <summary>Focuses the field's control and types value into it, clearing what the control
  ///     already holds first when it carries a Value pattern. This is the path a control with
  ///     no Value pattern is filled through, and it never refuses for lack of one.</summary>
  /// <param name="field">The field to fill, addressed by its element index.</param>
  /// <param name="value">The text to type.</param>
  BrokerResponse Type(FormField field, string value);

  /// <summary>Selects the named option on the field's control through its selection
  ///     pattern.</summary>
  /// <param name="field">The field whose control carries the option, addressed by its element
  ///     index.</param>
  /// <param name="value">The option name to select.</param>
  BrokerResponse SelectOption(FormField field, string value);

  /// <summary>Sets the field's control to the requested toggle state, flipping it only when
  ///     it already reads the other one, and reads the state back.</summary>
  /// <param name="field">The field whose control carries the toggle, addressed by its element
  ///     index.</param>
  /// <param name="state">The state to set: 'check' or 'uncheck'.</param>
  BrokerResponse Check(FormField field, string state);

  /// <summary>The editable controls of the same window that are still empty, each with the
  ///     role-and-name selector that addresses it and the box its row would state. Called
  ///     ONCE, after the last field.</summary>
  IReadOnlyList<(string Selector, string Box)> EmptyEditableControls();
}

/// <summary>One field a caller asked fill_form to fill, as the wire carries it: the element
///     index its target resolved to, the target as the caller named it, the action to take,
///     and the value that action carries.
///     <para>Two numbers travel here and they are not interchangeable. <see cref="Element"/>
///     is the control the field addresses and is the ONLY one an operation may act on.
///     <see cref="Position"/> is where the field sits in the caller's array and exists only so
///     a receipt line can say which field it is talking about. Addressing a control by
///     position types a caller's value into whatever control happens to sit at that index,
///     which is the defect this split exists to make impossible.</para></summary>
/// <param name="Position">The field's 1-based position in the caller's fields array, for the
///     receipt line only.</param>
/// <param name="Element">The element index the target resolved to in the latest observation:
///     the control this field acts on.</param>
/// <param name="Label">The target as the caller named it, for the field's receipt line.
///     </param>
/// <param name="Action">One of type, set_value, select_option, check, uncheck.</param>
/// <param name="Value">The value the action carries; null when the field carried none.</param>
internal sealed record FormField(int Position, int Element, string Label, string Action, string? Value);

/// <summary>The whole of fill_form: run every field in the order given, record each one's
///     outcome, and then scan the window ONCE for the editable controls still empty. A
///     failing field is recorded and the loop continues, because a half-filled form that
///     reports its own state is worth more than a call that bailed on field two.
///     <para>The form is never submitted: no button is pressed and no key is sent, so the
///     only control the action touches is one the caller named.</para></summary>
internal static class FormFiller
{
  /// <summary>The fewest fields a call may carry: a fill_form with nothing to fill is a
  ///     caller error, not an empty success.</summary>
  internal const int MinFields = 1;

  /// <summary>The most fields a call may carry: one call fills a form, not a batch job.
  ///     </summary>
  internal const int MaxFields = 50;

  /// <summary>The action names a field may carry, in the order the contract lists them.
  ///     </summary>
  internal static readonly string[] FieldActions = ["type", "set_value", "select_option", "check", "uncheck"];

  /// <summary>True when the name is one of <see cref="FieldActions"/> (case-sensitive).
  ///     </summary>
  /// <param name="action">The field's action name.</param>
  internal static bool IsFieldAction(string action) => Array.IndexOf(FieldActions, action) >= 0;

  /// <summary>True when the action reaches the keyboard: 'type' is the one field action that
  ///     injects input, so it is the one that needs the target window in the foreground.
  ///     </summary>
  /// <param name="action">The field's action name.</param>
  internal static bool ReachesKeyboard(string action) => action == "type";

  /// <summary>Fills the form: every field in the order given, then one closing scan. The
  ///     receipt is one line per field followed by the block naming what is still empty.
  ///     </summary>
  /// <param name="surface">The form's operations.</param>
  /// <param name="fields">The fields to fill, in the order to fill them.</param>
  internal static BrokerResponse Fill(IFormSurface surface, IReadOnlyList<FormField> fields)
  {
    ArgumentNullException.ThrowIfNull(surface);
    ArgumentNullException.ThrowIfNull(fields);
    if (fields.Count is < MinFields or > MaxFields)
    {
      return BrokerResponse.Fail("invalid_request", OutOfBounds(fields.Count));
    }

    List<string> lines = [];
    int failed = 0;
    for (int i = 0; i < fields.Count; i++)
    {
      FormField field = fields[i];
      BrokerResponse response = RunField(surface, field);
      lines.Add(FieldLine(field, response));
      if (response.Error is not null)
      {
        failed++;
      }
    }

    lines.AddRange(StillEmpty(surface, fields, lines));
    return Completed(lines, fields.Count, failed);
  }

  /// <summary>Runs one field's action on the control the field's ELEMENT index names. The
  ///     action name is validated by the parser, so an unknown one here is a programmer error
  ///     rather than a caller error.</summary>
  private static BrokerResponse RunField(IFormSurface surface, FormField field) =>
    field.Action switch
    {
      "type" => surface.Type(field, field.Value ?? string.Empty),
      "set_value" => surface.Apply(field, field.Value ?? string.Empty),
      "select_option" => surface.SelectOption(field, field.Value ?? string.Empty),
      "check" or "uncheck" => surface.Check(field, field.Action),
      _ => throw new InvalidOperationException("unreachable: the parser admits only the documented field actions"),
    };

  /// <summary>One field's line: the control it addressed, what was attempted, and what the
  ///     control reads now. A failure carries the surface code and the message the surface
  ///     gave, because that message is the one that says what to do instead.</summary>
  private static string FieldLine(FormField field, BrokerResponse response)
  {
    string head = $"field {field.Position} {field.Action} {field.Label} (element {field.Element}): ";
    return response.Error is { } error
      ? head + $"failed {error.Code} - {error.Message}"
      : head + "ok" + ReadsOf(response);
  }

  /// <summary>The read-back a receipt carries, or nothing when it carries none.</summary>
  private static string ReadsOf(BrokerResponse response) =>
    response.Result is { } result && result.ValueKind == JsonValueKind.Object
      && result.TryGetProperty("reads", out JsonElement reads)
      && reads.ValueKind == JsonValueKind.String
        ? $" reads={reads.GetString()}"
        : string.Empty;

  /// <summary>The closing block: ONE scan of the window, after the last field, stating what
  ///     the call did NOT achieve and naming every editable control still empty with the
  ///     selector that addresses it. A scan is what the caller would otherwise have to observe
  ///     for, so it names the follow-up form directly rather than describing the emptiness.
  ///     <para>The block reports the fields that FAILED alongside the controls that are still
  ///     empty, because those are two different facts and the second does not imply the first.
  ///     A call whose only field failed on a control the scan does not consider a form field
  ///     used to answer 'every editable control carries a value', which is true of the scan
  ///     and false of the call.</para></summary>
  private static List<string> StillEmpty(IFormSurface surface, IReadOnlyList<FormField> fields,
      List<string> lines)
  {
    List<string> block = [];
    List<string> failed = [.. fields
      .Where((_, i) => lines[i].Contains(" failed ", StringComparison.Ordinal))
      .Select(static f => $"field {f.Position} {f.Action} {f.Label} (element {f.Element})")];
    if (failed.Count > 0)
    {
      block.Add($"failed: {failed.Count} of {fields.Count} field(s) did not take: {string.Join(", ", failed)}.");
    }

    block.AddRange(EmptyBlock(surface, failed.Count > 0));
    return block;
  }

  /// <summary>The 'still empty' lines for the controls the scan found, stating whether the
  ///     call's own failures are among them.</summary>
  private static List<string> EmptyBlock(IFormSurface surface, bool anyFailed)
  {
    IReadOnlyList<(string Selector, string Box)> empty = surface.EmptyEditableControls();
    if (empty.Count > 0)
    {
      return [
        $"still empty: {empty.Count} editable control(s) in this window carry no value; address one with target {{type: element, role: ..., name: ...}}:",
        .. empty.Select(static e => $"  {e.Selector} {e.Box}"),
      ];
    }

    string none = "still empty: none - every editable control this scan considers a form field carries a value.";
    return [anyFailed ? none + " The failures above are not among them." : none];
  }

  /// <summary>The receipt: the action_sent/dispatch pair the tool renders, with the field
  ///     lines and the closing block as the detail.
  ///     <para>action_sent and dispatch_status state the same fact and must agree. A call whose
  ///     every field failed sent nothing, so it reports action_sent=false with
  ///     dispatch_status=possibly_sent - never 'accepted', which is the vocabulary for a
  ///     dispatch that completed. Reporting both at once told the caller a dispatch was
  ///     accepted and that nothing was sent, in four lines.</para></summary>
  private static BrokerResponse Completed(List<string> lines, int fieldCount, int failed)
  {
    string head = failed == 0
      ? $"{fieldCount} of {fieldCount} field(s) filled."
      : $"{fieldCount - failed} of {fieldCount} field(s) filled; {failed} failed and the rest still ran.";
    bool sent = failed < fieldCount;
    return BrokerResponse.Ok(JsonSerializer.SerializeToElement(new
    {
      action_sent = sent,
      dispatch_status = sent ? BrokerReceipt.Accepted : BrokerReceipt.PossiblySent,
      detail = head + "\n" + string.Join("\n", lines),
    }));
  }

  /// <summary>The refusal for a field count outside the documented bounds: it names the
  ///     count it was given and both bounds, so the caller can correct it in one retry.
  ///     </summary>
  /// <param name="count">How many fields the call carried.</param>
  internal static string OutOfBounds(int count) =>
    $"fill_form takes between {MinFields} and {MaxFields} fields, and this call carried {count}: nothing was filled. "
    + "Each field is {target, action, value}, and the fields run in the order given.";
}
