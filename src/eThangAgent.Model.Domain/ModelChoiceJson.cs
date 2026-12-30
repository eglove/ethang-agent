using System.Text;
using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.ModelDomain;

/// <summary>The one JSON shape a model choice travels in: the HTTP API's request body, the
///     agent.launch tool's argument, and the stored preference all read and write this
///     document.
///     <para>THE PARSE IS STRICT. Unknown members, wrong types, duplicate members, and enum
///     names this build does not define are refused by name - nothing is silently coerced to a
///     default the caller never asked for. Member names are matched case-insensitively so a
///     client writing camelCase reads the same document the stored preference wrote in
///     PascalCase.</para>
///     <para>THE SERIALIZED FORM OMITS EVERY UNSTATED MEMBER, so the document a picker save
///     writes is the exact shape the stored preference has always had and a reader sees only
///     what was actually chosen.</para></summary>
public static class ModelChoiceJson
{
  private const string InvalidChoiceCode = "InvalidModelChoice";

  private const string ModelsMember = "models";
  private const string VariantMember = "variant";
  private const string RetentionMember = "retention";
  private const string ListModeMember = "mode";
  private const string EffortMember = "effort";
  private const string TemperatureMember = "temperature";
  private const string MaxTokensMember = "maxTokens";
  private const string TopPMember = "topP";
  private const string TopKMember = "topK";
  private const string FrequencyPenaltyMember = "frequencyPenalty";
  private const string PresencePenaltyMember = "presencePenalty";
  private const string RepetitionPenaltyMember = "repetitionPenalty";
  private const string MinPMember = "minP";
  private const string TopAMember = "topA";
  private const string SeedMember = "seed";
  private const string VerbosityMember = "verbosity";
  private const string ParallelToolCallsMember = "parallelToolCalls";
  private const string ProviderSettingsMember = "providerSettings";

  private static readonly HashSet<string> KnownMembers =
  [
    with(StringComparer.OrdinalIgnoreCase),
    ModelsMember, VariantMember, RetentionMember, ListModeMember, EffortMember, TemperatureMember,
    MaxTokensMember, TopPMember, TopKMember, FrequencyPenaltyMember, PresencePenaltyMember,
    RepetitionPenaltyMember, MinPMember, TopAMember, SeedMember, VerbosityMember,
    ParallelToolCallsMember, ProviderSettingsMember,
  ];

  /// <summary>Renders a choice as its JSON document: every stated member, nothing else.</summary>
  /// <param name="choice">The choice to render.</param>
  public static string Serialize(ModelChoice choice)
  {
    ArgumentNullException.ThrowIfNull(choice);
    using MemoryStream stream = new();
    using (Utf8JsonWriter writer = new(stream))
    {
      writer.WriteStartObject();
      WriteModels(writer, choice.Entries);
      WriteName(writer, "Variant", choice.Variant?.ToString());
      WriteName(writer, "Retention", choice.Retention?.ToString());
      WriteName(writer, "Mode", choice.Mode?.ToString());
      WriteName(writer, "Effort", choice.Effort?.ToString());
      WriteNumber(writer, "Temperature", choice.Temperature);
      WriteNumber(writer, "MaxTokens", choice.MaxTokens);
      WriteNumber(writer, "TopP", choice.TopP);
      WriteNumber(writer, "TopK", choice.TopK);
      WriteNumber(writer, "FrequencyPenalty", choice.FrequencyPenalty);
      WriteNumber(writer, "PresencePenalty", choice.PresencePenalty);
      WriteNumber(writer, "RepetitionPenalty", choice.RepetitionPenalty);
      WriteNumber(writer, "MinP", choice.MinP);
      WriteNumber(writer, "TopA", choice.TopA);
      WriteNumber(writer, "Seed", choice.Seed);
      WriteName(writer, "Verbosity", choice.Verbosity?.ToString());
      WriteFlag(writer, "ParallelToolCalls", choice.ParallelToolCalls);
      WriteName(writer, "ProviderSettings", choice.ProviderSettings);
      writer.WriteEndObject();
    }

    return Encoding.UTF8.GetString(stream.ToArray());
  }

  /// <summary>Writes the ordered model list: bare ids when no entry names a vendor, entry
  ///     objects when one does - the same rule the stored selection document follows.</summary>
  private static void WriteModels(Utf8JsonWriter writer, IReadOnlyList<ModelSelectionEntry>? entries)
  {
    if (entries is null)
    {
      return;
    }

    writer.WriteStartArray("Models");
    bool anyVendor = entries.Any(entry => entry.HasVendor);
    foreach (ModelSelectionEntry entry in entries)
    {
      if (anyVendor)
      {
        writer.WriteStartObject();
        writer.WriteString("ModelId", entry.ModelId);
        if (entry.Vendor is { } vendor)
        {
          writer.WriteString("Provider", vendor);
        }

        writer.WriteEndObject();
      }
      else
      {
        writer.WriteStringValue(entry.ModelId);
      }
    }

    writer.WriteEndArray();
  }

  /// <summary>Writes one optional string member, omitted when unstated.</summary>
  private static void WriteName(Utf8JsonWriter writer, string name, string? value)
  {
    if (value is not null)
    {
      writer.WriteString(name, value);
    }
  }

  /// <summary>Writes one optional numeric member, omitted when unstated.</summary>
  private static void WriteNumber(Utf8JsonWriter writer, string name, float? value)
  {
    if (value is { } number)
    {
      writer.WriteNumber(name, number);
    }
  }

  /// <summary>Writes one optional integer member, omitted when unstated.</summary>
  private static void WriteNumber(Utf8JsonWriter writer, string name, int? value)
  {
    if (value is { } number)
    {
      writer.WriteNumber(name, number);
    }
  }

  /// <summary>Writes one optional boolean member, omitted when unstated.</summary>
  private static void WriteFlag(Utf8JsonWriter writer, string name, bool? value)
  {
    if (value is { } flag)
    {
      writer.WriteBoolean(name, flag);
    }
  }

  /// <summary>Reads a choice document back, or fails with a named error when the text is not
  ///     one.</summary>
  /// <param name="json">The document text.</param>
  public static Result<ModelChoice> Parse(string json)
  {
    if (string.IsNullOrWhiteSpace(json))
    {
      return Fail("the model choice document was empty.");
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(json);
      return ParseDocument(document.RootElement);
    }
    catch (JsonException ex)
    {
      return Fail("the model choice document is not valid JSON: " + ex.Message);
    }
    catch (ModelChoiceFormatException ex)
    {
      return Fail(ex.Message);
    }
  }

  /// <summary>Reads one choice document from its root element, refusing anything the shape
  ///     does not allow.</summary>
  private static Result<ModelChoice> ParseDocument(JsonElement root)
  {
    if (root.ValueKind != JsonValueKind.Object)
    {
      throw new ModelChoiceFormatException("the model choice document must be a JSON object.");
    }

    Dictionary<string, JsonElement> members = MembersOf(root);
    return ModelChoice.Create(
        entries: ReadModels(members),
        variant: ReadVariant(members),
        retention: ReadEnum<RetentionPolicy>(members, RetentionMember),
        effort: ReadEnum<ReasoningEffort>(members, EffortMember),
        temperature: ReadFloat(members, TemperatureMember),
        maxTokens: ReadInt(members, MaxTokensMember),
        topP: ReadFloat(members, TopPMember),
        topK: ReadInt(members, TopKMember),
        frequencyPenalty: ReadFloat(members, FrequencyPenaltyMember),
        presencePenalty: ReadFloat(members, PresencePenaltyMember),
        repetitionPenalty: ReadFloat(members, RepetitionPenaltyMember),
        minP: ReadFloat(members, MinPMember),
        topA: ReadFloat(members, TopAMember),
        seed: ReadInt(members, SeedMember),
        verbosity: ReadEnum<VerbosityLevel>(members, VerbosityMember),
        parallelToolCalls: ReadFlag(members, ParallelToolCallsMember),
        providerSettings: ReadString(members, ProviderSettingsMember),
        mode: ReadMode(members));
  }

  /// <summary>The document's members keyed case-insensitively, refusing an unknown name or a
  ///     repeated one.</summary>
  private static Dictionary<string, JsonElement> MembersOf(JsonElement root)
  {
    Dictionary<string, JsonElement> members = [with(StringComparer.OrdinalIgnoreCase)];
    foreach (JsonProperty property in root.EnumerateObject())
    {
      if (!KnownMembers.Contains(property.Name))
      {
        throw new ModelChoiceFormatException(
            $"the model choice document names the unknown member '{property.Name}'.");
      }

      if (!members.TryAdd(property.Name, property.Value))
      {
        throw new ModelChoiceFormatException(
            $"the model choice document names the member '{property.Name}' twice.");
      }
    }

    return members;
  }

  /// <summary>The ordered entries the <c>models</c> member names, or null when absent. An
  ///     array is read as one kind or refused: every element a bare id, or every element an
  ///     entry object carrying a model id.</summary>
  private static List<ModelSelectionEntry>? ReadModels(Dictionary<string, JsonElement> members)
  {
    if (!members.TryGetValue(ModelsMember, out JsonElement value))
    {
      return null;
    }

    if (value.ValueKind != JsonValueKind.Array)
    {
      throw new ModelChoiceFormatException("'models' must be an array of model ids or entries.");
    }

    List<JsonElement> elements = [.. value.EnumerateArray()];
    if (elements.Count == 0)
    {
      throw new ModelChoiceFormatException("'models' must name at least one model.");
    }

    bool anyString = elements.Any(element => element.ValueKind == JsonValueKind.String);
    bool anyObject = elements.Any(element => element.ValueKind == JsonValueKind.Object);
    return anyString && anyObject
        ? throw new ModelChoiceFormatException(
            "'models' mixes bare model ids and entry objects; state one kind.")
        : ReadModelsOfKind(elements, anyString);
  }

  /// <summary>The entries of a uniform array: bare ids when <paramref name="bare"/>, entry
  ///     objects otherwise.</summary>
  private static List<ModelSelectionEntry> ReadModelsOfKind(List<JsonElement> elements, bool bare)
      => bare ? ReadBareModels(elements) : ReadEntryModels(elements);

  /// <summary>The entries a bare-id array names.</summary>
  private static List<ModelSelectionEntry> ReadBareModels(List<JsonElement> elements)
  {
    List<ModelSelectionEntry> entries = [];
    foreach (JsonElement element in elements)
    {
      if (element.ValueKind != JsonValueKind.String)
      {
        throw new ModelChoiceFormatException(
            "'models' must be an array of model ids or entries.");
      }

      entries.Add(new ModelSelectionEntry(element.GetString() ?? string.Empty));
    }

    return entries;
  }

  /// <summary>The entries an entry-object array names.</summary>
  private static List<ModelSelectionEntry> ReadEntryModels(List<JsonElement> elements)
  {
    List<ModelSelectionEntry> entries = [];
    foreach (JsonElement element in elements)
    {
      if (element.ValueKind != JsonValueKind.Object)
      {
        throw new ModelChoiceFormatException(
            "'models' must be an array of model ids or entries.");
      }

      entries.Add(ReadEntry(element));
    }

    return entries;
  }

  /// <summary>One entry object: a required model id and an optional vendor, with no other
  ///     member accepted.</summary>
  private static ModelSelectionEntry ReadEntry(JsonElement element)
  {
    string? modelId = null;
    string? vendor = null;
    foreach (JsonProperty property in element.EnumerateObject())
    {
      if (string.Equals(property.Name, "ModelId", StringComparison.OrdinalIgnoreCase))
      {
        modelId = StringOf(property.Value, "ModelId");
      }
      else
      {
        vendor = ReadVendorMember(property);
      }
    }

    return modelId is null
        ? throw new ModelChoiceFormatException("a model entry needs a 'ModelId'.")
        : new ModelSelectionEntry(modelId, vendor);
  }

  /// <summary>The vendor member of an entry object, refusing any other member by name.
  ///     </summary>
  private static string? ReadVendorMember(JsonProperty property)
      => string.Equals(property.Name, "Provider", StringComparison.OrdinalIgnoreCase)
          ? StringOf(property.Value, "Provider")
          : throw new ModelChoiceFormatException(
              $"a model entry names the unknown member '{property.Name}'.");

  /// <summary>One string member of an entry object.</summary>
  private static string StringOf(JsonElement value, string name)
      => value.ValueKind == JsonValueKind.String
          ? value.GetString() ?? string.Empty
          : throw new ModelChoiceFormatException($"'{name}' must be a string.");

  /// <summary>The list-mode member, requiring a mode this build defines. Null when absent.</summary>
  private static ModelListMode? ReadMode(Dictionary<string, JsonElement> members)
  {
    if (!members.TryGetValue(ListModeMember, out JsonElement value))
    {
      return null;
    }

    string text = StringOf(value, ListModeMember);
    return ModelListModes.TryParseName(text, out ModelListMode mode)
        ? mode
        : throw new ModelChoiceFormatException(
            $"'{ListModeMember}' names the unknown value '{text}'; known values are "
            + $"{string.Join(", ", Enum.GetNames<ModelListMode>())}.");
  }

  /// <summary>The variant member, requiring a variant this build defines. The retired Cache
  ///     Floor name reads as Cheapest. Null when absent.</summary>
  private static ModelVariant? ReadVariant(Dictionary<string, JsonElement> members)
  {
    if (!members.TryGetValue(VariantMember, out JsonElement value))
    {
      return null;
    }

    string text = StringOf(value, VariantMember);
    return ModelVariants.TryParseName(text, out ModelVariant variant)
        ? variant
        : throw new ModelChoiceFormatException(
            $"'{VariantMember}' names the unknown value '{text}'; known values are "
            + $"{string.Join(", ", Enum.GetNames<ModelVariant>())}.");
  }

  /// <summary>One optional enum member, requiring a DEFINED member: Enum.TryParse alone
  ///     accepts "5" and would hand back a value the domain never defined.</summary>
  private static TEnum? ReadEnum<TEnum>(Dictionary<string, JsonElement> members, string name)
      where TEnum : struct, Enum
  {
    if (!members.TryGetValue(name, out JsonElement value))
    {
      return null;
    }

    string text = StringOf(value, name);
    return Enum.TryParse(text, ignoreCase: true, out TEnum parsed) && Enum.IsDefined(parsed)
        ? parsed
        : throw new ModelChoiceFormatException(
            $"'{name}' names the unknown value '{text}'; known values are "
            + $"{string.Join(", ", Enum.GetNames<TEnum>())}.");
  }

  /// <summary>One optional float member.</summary>
  private static float? ReadFloat(Dictionary<string, JsonElement> members, string name)
      => members.TryGetValue(name, out JsonElement value) ? FloatOf(value, name) : null;

  /// <summary>One numeric element read as a float.</summary>
  private static float FloatOf(JsonElement value, string name)
      => value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out float number)
          ? number
          : throw new ModelChoiceFormatException($"'{name}' must be a number.");

  /// <summary>One optional integer member.</summary>
  private static int? ReadInt(Dictionary<string, JsonElement> members, string name)
      => members.TryGetValue(name, out JsonElement value) ? IntOf(value, name) : null;

  /// <summary>One numeric element read as a whole number.</summary>
  private static int IntOf(JsonElement value, string name)
      => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)
          ? number
          : throw new ModelChoiceFormatException($"'{name}' must be a whole number.");

  /// <summary>One optional boolean member.</summary>
  private static bool? ReadFlag(Dictionary<string, JsonElement> members, string name)
      => members.TryGetValue(name, out JsonElement value) ? FlagOf(value, name) : null;

  /// <summary>One boolean element.</summary>
  private static bool FlagOf(JsonElement value, string name)
      => value.ValueKind is JsonValueKind.True or JsonValueKind.False
          ? value.GetBoolean()
          : throw new ModelChoiceFormatException($"'{name}' must be true or false.");

  /// <summary>One optional string member.</summary>
  private static string? ReadString(Dictionary<string, JsonElement> members, string name)
      => members.TryGetValue(name, out JsonElement value) ? StringOf(value, name) : null;

  /// <summary>The named refusal every parse fault answers with.</summary>
  private static Result<ModelChoice> Fail(string message)
      => Result.Failure<ModelChoice>(new DomainError(InvalidChoiceCode, message));

}
