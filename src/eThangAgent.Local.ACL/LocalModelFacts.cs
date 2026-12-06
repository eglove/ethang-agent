using System.Text.Json;
using eThangAgent.ModelDomain;

namespace eThangAgent.Local.ACL;

/// <summary>Translates one model from LM Studio's own list into a catalog entry.
///     <para>EVERY FACT IS READ FROM WHAT THE SERVER SAID, and a fact it did not state stays
///     unknown rather than defaulting to a claim. A model whose type is not stated is offered as
///     a chat model, because the list is a model list and refusing every untyped id would empty
///     the picker on a server that states no types.</para>
///     <para>THE TYPES THAT ARE NOT CHAT MODELS ARE EXCLUDED: an embedding model cannot serve a
///     turn, and listing one would offer the user a model that fails on its first call.</para>
///     <para>TOOL SUPPORT IS ASSUMED FOR A CHAT MODEL. The list states nothing about it, the
///     harness drives every turn through tools, and a local chat model without tool support
///     cannot serve a turn at all - so the assumption is what makes the model selectable, and
///     the turn states the truth if it is wrong.</para></summary>
internal static class LocalModelFacts
{
  /// <summary>The model types that cannot serve a chat turn.</summary>
  private static readonly string[] NonChatTypes = ["embeddings", "embedding"];

  /// <summary>The model types that accept image input.</summary>
  private static readonly string[] VisionTypes = ["vlm", "vision"];

  /// <summary>The entry one model element describes, or null when the element names no model or
  ///     names one that cannot serve a chat turn.</summary>
  /// <param name="model">One model element from LM Studio's list.</param>
  public static ModelProviderEntry? ToEntry(JsonElement model)
  {
    if (model.ValueKind != JsonValueKind.Object
        || StringMember(model, "id") is not { Length: > 0 } modelId)
    {
      return null;
    }

    string? type = StringMember(model, "type");
    if (type is { Length: > 0 } stated
        && NonChatTypes.Contains(stated, StringComparer.OrdinalIgnoreCase))
    {
      return null;
    }

    bool vision = type is { Length: > 0 } kind
        && VisionTypes.Contains(kind, StringComparer.OrdinalIgnoreCase);
    return new ModelProviderEntry(
        modelId,
        ModelVendors.Local,
        PromptPricePerToken: null,
        PromptCacheReadPricePerToken: null,
        CompletionPricePerToken: null,
        ContextLength: Integer(model, "max_context_length"),
        MaxCompletionTokens: 0,
        SupportsToolUse: true,
        SupportsVision: vision,
        SupportsTextOutput: true,
        IntelligenceScore: null,
        CodingScore: null,
        AgenticScore: null,
        LatencyMs: null,
        ThroughputTokensPerSec: null,
        Description: StringMember(model, "arch"));
  }

  /// <summary>A string member's value, or null when the element states none.</summary>
  /// <param name="element">The element.</param>
  /// <param name="name">The member name.</param>
  private static string? StringMember(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
          ? value.GetString()
          : null;

  /// <summary>An integer member's value, or zero when the element states none. A context length
  ///     the server did not state is unknown, and zero is how this record spells unknown for a
  ///     count it cannot carry as null.</summary>
  /// <param name="element">The element.</param>
  /// <param name="name">The member name.</param>
  private static int Integer(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value)
          && value.ValueKind == JsonValueKind.Number
          && value.TryGetInt32(out int stated)
              ? stated
              : 0;
}
