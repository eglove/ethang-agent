using System.Text.Json;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The runtime's advertised tools as the harness's own tool vocabulary. Only a
///     function declaration carries a contract the harness can describe; any other tool is
///     not advertised to the provider.</summary>
public static class RuntimeToolMapping
{
  /// <summary>The definitions for <paramref name="tools"/>, or null when none of them is a
  ///     function declaration.</summary>
  /// <param name="tools">The advertised tools, or null for none.</param>
  public static IReadOnlyList<ToolDefinition>? From(IEnumerable<AITool>? tools)
  {
    if (tools is null)
    {
      return null;
    }

    List<ToolDefinition> definitions = [];
    foreach (AITool tool in tools)
    {
      if (tool is AIFunctionDeclaration declaration)
      {
        definitions.Add(ToToolDefinition(declaration));
      }
    }

    return definitions.Count == 0 ? null : definitions;
  }

  private static ToolDefinition ToToolDefinition(AIFunctionDeclaration declaration)
  {
    List<ToolParameter> parameters = [];
    if (declaration.JsonSchema.ValueKind == JsonValueKind.Object
        && declaration.JsonSchema.TryGetProperty("properties", out JsonElement properties)
        && properties.ValueKind == JsonValueKind.Object)
    {
      foreach (JsonProperty property in properties.EnumerateObject())
      {
        parameters.Add(new ToolParameter(
            property.Name, ToParameterType(property.Value), DescriptionOf(property.Value)));
      }
    }

    return new ToolDefinition(
        declaration.Name, declaration.Description ?? string.Empty, parameters, RequiredOf(declaration.JsonSchema));
  }

  private static IReadOnlyList<string> RequiredOf(JsonElement schema) =>
      schema.ValueKind == JsonValueKind.Object
      && schema.TryGetProperty("required", out JsonElement required)
      && required.ValueKind == JsonValueKind.Array
          ? [.. required.EnumerateArray()
              .Select(item => item.GetString())
              .Where(name => !string.IsNullOrEmpty(name))
              .Select(name => name!)]
          : [];

  private static string DescriptionOf(JsonElement schema) =>
      schema.ValueKind == JsonValueKind.Object
      && schema.TryGetProperty("description", out JsonElement description)
      && description.ValueKind == JsonValueKind.String
          ? description.GetString() ?? string.Empty
          : string.Empty;

  /// <summary>The domain's parameter type for a JSON schema type. The domain vocabulary has
  ///     one numeric type, so a JSON number reads as a whole number; an untyped or unknown
  ///     schema reads as text.</summary>
  private static ToolParameterType ToParameterType(JsonElement schema) => TypeNameOf(schema) switch
  {
    "integer" or "number" => ToolParameterType.WholeNumber,
    "boolean" => ToolParameterType.Flag,
    "array" => ItemsAreText(schema) ? ToolParameterType.TextArray : ToolParameterType.ObjectArray,
    "object" => ToolParameterType.ObjectValue,
    _ => ToolParameterType.Text,
  };

  private static string? TypeNameOf(JsonElement schema) =>
      schema.ValueKind == JsonValueKind.Object
      && schema.TryGetProperty("type", out JsonElement type)
      && type.ValueKind == JsonValueKind.String
          ? type.GetString()
          : null;

  private static bool ItemsAreText(JsonElement schema) =>
      schema.ValueKind == JsonValueKind.Object
      && schema.TryGetProperty("items", out JsonElement items)
      && TypeNameOf(items) == "string";
}
