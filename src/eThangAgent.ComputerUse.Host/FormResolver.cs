using System.Text.Json;

namespace eThangAgent.ComputerUse.Host;

/// <summary>Runs one fill_form call on the broker's behalf: reads the wire fields, resolves
///     each field's element index from the broker's latest walk, and hands the whole list to
///     <see cref="FormFiller"/> over a <see cref="UiaFormSurface"/> wrapping the same walk.
///     The closing scan therefore reads the SAME window the fields were resolved against.
///     </summary>
public sealed class FormResolver(Func<int, FlaUI.Core.AutomationElements.AutomationElement?> resolve,
    Func<FlaUI.Core.AutomationElements.AutomationElement?> root, Func<string, string?> type)
{
  /// <summary>Runs fill_form against the fields the parameters carry.</summary>
  /// <param name="parameters">The wire parameters: app_ref and fields.</param>
  internal BrokerResponse Run(JsonElement? parameters) =>
    ReadFields(parameters) is { } fields
      ? FormFiller.Fill(new UiaFormSurface(resolve, root(), type), fields)
      : Malformed();

  /// <summary>The fields the parameters carry, or null when the array is absent, is not an
  ///     array, or holds an entry missing its element index, its action, or its value.
  ///     </summary>
  private static List<FormField>? ReadFields(JsonElement? parameters)
  {
    if (parameters is not { } p || !p.TryGetProperty("fields", out JsonElement array)
      || array.ValueKind != JsonValueKind.Array)
    {
      return null;
    }

    List<FormField> fields = [];
    foreach (JsonElement entry in array.EnumerateArray())
    {
      if (ReadField(entry, fields.Count + 1) is not { } field)
      {
        return null;
      }

      fields.Add(field);
    }

    return fields;
  }

  /// <summary>One wire field, or null when it is missing the element index, the action, or
  ///     the value that action requires.</summary>
  private static FormField? ReadField(JsonElement entry, int position)
  {
    if (entry.ValueKind != JsonValueKind.Object
      || !entry.TryGetProperty("element", out JsonElement indexEl) || !indexEl.TryGetInt32(out int element)
      || !entry.TryGetProperty("action", out JsonElement actionEl) || actionEl.ValueKind != JsonValueKind.String)
    {
      return null;
    }

    string action = actionEl.GetString()!;
    string? value = entry.TryGetProperty("value", out JsonElement valueEl) && valueEl.ValueKind == JsonValueKind.String
      ? valueEl.GetString()
      : null;
    string label = entry.TryGetProperty("label", out JsonElement labelEl) && labelEl.ValueKind == JsonValueKind.String
      ? labelEl.GetString()!
      : $"element {element}";
    return new FormField(position, element, label, action, value);
  }

  /// <summary>The refusal for a fields array this broker cannot read: the parser would
  ///     already have rejected it, so a malformed frame is named rather than silently
  ///     filled with nothing.</summary>
  private static BrokerResponse Malformed() =>
    BrokerResponse.Fail("invalid_request",
      "fill_form requires params.fields: an array of {target, action, value}, with between "
      + $"{FormFiller.MinFields} and {FormFiller.MaxFields} entries. Nothing was filled.");
}
