using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace eThangAgent.Documents.ACL;

/// <summary><see cref="IStructuredDataAccess"/> over System.Text.Json and YamlDotNet: both
///     formats parse into one JSON tree so the query and validation logic is written once.
///     JSON is parsed leniently (comments and trailing commas accepted); a parse or read
///     failure is a typed <see cref="DomainError"/>, never an exception.</summary>
public sealed class StructuredDataAccess : IStructuredDataAccess
{
  private static readonly JsonDocumentOptions JsonOptions = new()
  {
    CommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
  };

  private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

  /// <inheritdoc />
  public async Task<Result<JsonElement>> ParseAsync(
      string path, StructuredDataFormat format, CancellationToken ct = default)
  {
    string text;
    try
    {
      text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return Result.Failure<JsonElement>(new DomainError("QueryFailed", $"Could not read '{path}': {ex.Message}"));
    }

    return format == StructuredDataFormat.Json ? ParseJson(text, path) : ParseYaml(text, path);
  }

  /// <inheritdoc />
  public Task<Result<string>> RenderAsync(
      JsonElement document, StructuredDataFormat format, CancellationToken ct = default)
  {
    ct.ThrowIfCancellationRequested();
    return Task.FromResult(format == StructuredDataFormat.Json
        ? Result.Success(JsonSerializer.Serialize(document, WriteOptions))
        : RenderYaml(document));
  }

  private static Result<JsonElement> ParseJson(string text, string path)
  {
    try
    {
      using JsonDocument doc = JsonDocument.Parse(text, JsonOptions);
      return Result.Success(doc.RootElement.Clone());
    }
    catch (JsonException ex)
    {
      return Result.Failure<JsonElement>(new DomainError("InvalidData", $"Invalid JSON in '{path}': {ex.Message}"));
    }
  }

  private static Result<JsonElement> ParseYaml(string text, string path)
  {
    try
    {
      YamlStream stream = [];
      using StringReader reader = new(text);
      stream.Load(reader);
      if (stream.Documents.Count == 0)
      {
        return Result.Success(JsonSerializer.SerializeToElement<object?>(null));
      }

      if (stream.Documents.Count > 1)
      {
        return Result.Failure<JsonElement>(new DomainError("InvalidData",
            $"'{path}' holds {stream.Documents.Count.ToString(CultureInfo.InvariantCulture)} YAML documents; " +
            "data_query reads a single document."));
      }

      JsonNode? node = ToJsonNode(stream.Documents[0].RootNode);
      return Result.Success(JsonSerializer.SerializeToElement(node));
    }
    catch (YamlException ex)
    {
      return Result.Failure<JsonElement>(new DomainError("InvalidData", $"Invalid YAML in '{path}': {ex.Message}"));
    }
  }

  private static JsonNode? ToJsonNode(YamlNode node) => node switch
  {
    YamlMappingNode mapping => MappingToObject(mapping),
    YamlSequenceNode sequence => SequenceToArray(sequence),
    YamlScalarNode scalar => ScalarToValue(scalar),
    _ => JsonValue.Create(node.ToString()),
  };

  private static JsonObject MappingToObject(YamlMappingNode mapping)
  {
    JsonObject obj = [];
    foreach (KeyValuePair<YamlNode, YamlNode> entry in mapping.Children)
    {
      string key = entry.Key is YamlScalarNode scalarKey
          ? scalarKey.Value ?? string.Empty
          : entry.Key.ToString();
      obj[key] = ToJsonNode(entry.Value);
    }

    return obj;
  }

  private static JsonArray SequenceToArray(YamlSequenceNode sequence)
  {
    JsonArray array = [];
    foreach (YamlNode item in sequence.Children)
    {
      array.Add(ToJsonNode(item));
    }

    return array;
  }

  private static JsonValue? ScalarToValue(YamlScalarNode scalar)
  {
    string? value = scalar.Value;
    return IsNullScalar(scalar, value) ? null : ValueOf(value!);
  }

  private static bool IsNullScalar(YamlScalarNode scalar, string? value) =>
      value is null || (scalar.Style == ScalarStyle.Plain && value is "" or "~" or "null" or "Null" or "NULL");

  private static JsonValue? ValueOf(string value) =>
      bool.TryParse(value, out bool flag)
        ? JsonValue.Create(flag)
        : NumberOf(value);

  private static JsonValue? NumberOf(string value) =>
      long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer)
        ? JsonValue.Create(integer)
        : FractionOf(value);

  private static JsonValue? FractionOf(string value) =>
      double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
        ? JsonValue.Create(number)
        : JsonValue.Create(value);

  private static Result<string> RenderYaml(JsonElement document)
  {
    try
    {
      YamlNode root = ToYamlNode(document);
      YamlStream stream = [];
      stream.Documents.Add(new YamlDocument(root));
      using StringWriter writer = new(CultureInfo.InvariantCulture);
      stream.Save(writer);
      return Result.Success(writer.ToString().TrimEnd());
    }
    catch (YamlException ex)
    {
      return Result.Failure<string>(new DomainError("InvalidData", $"Could not render YAML: {ex.Message}"));
    }
  }

  private static YamlNode ToYamlNode(JsonElement element) =>
      element.ValueKind == JsonValueKind.Object
          ? ObjectToMapping(element)
          : SequenceOrScalar(element);

  private static YamlNode SequenceOrScalar(JsonElement element) =>
      element.ValueKind == JsonValueKind.Array ? ArrayToSequence(element) : ScalarNode(element);

  private static YamlScalarNode ScalarNode(JsonElement element) =>
      element.ValueKind == JsonValueKind.String
          ? StringScalar(element.GetString() ?? string.Empty)
          : new YamlScalarNode(ScalarText(element));

  private static string ScalarText(JsonElement element) =>
      element.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Undefined
          ? "null"
          : element.GetRawText();

  private static YamlMappingNode ObjectToMapping(JsonElement element)
  {
    YamlMappingNode mapping = [];
    foreach (JsonProperty property in element.EnumerateObject())
    {
      mapping.Add(new YamlScalarNode(property.Name), ToYamlNode(property.Value));
    }

    return mapping;
  }

  private static YamlSequenceNode ArrayToSequence(JsonElement element)
  {
    YamlSequenceNode sequence = [];
    foreach (JsonElement item in element.EnumerateArray())
    {
      sequence.Add(ToYamlNode(item));
    }

    return sequence;
  }

  private static YamlScalarNode StringScalar(string value) =>
      NeedsQuoting(value)
        ? new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted }
        : new YamlScalarNode(value);

  private static bool NeedsQuoting(string value) =>
      value.Length == 0
      || value is "~" or "null" or "Null" or "NULL"
      || bool.TryParse(value, out _)
      || long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
      || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
}
