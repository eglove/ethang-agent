using System.Text.Json;
using eThangAgent.ModelDomain;

namespace eThangAgent.Local.ACL;

/// <summary>Translates one model from a local server's model list into a catalog entry.
///     <para>EVERY FACT IS READ FROM WHAT THE SERVER SAID, and a fact it did not state stays
///     unknown rather than defaulting to a claim. A model whose type is not stated is offered as
///     a chat model, because the list is a model list and refusing every untyped id would empty
///     the picker on a server that states no types.</para>
///     <para>THE TYPES THAT ARE NOT CHAT MODELS ARE EXCLUDED: an embedding model cannot serve a
///     turn, and listing one would offer the user a model that fails on its first call.</para>
///     <para>TOOL SUPPORT IS ASSUMED FOR A CHAT MODEL. The lists state nothing about it, the
///     harness drives every turn through tools, and a local chat model without tool support
///     cannot serve a turn at all - so the assumption is what makes the model selectable, and
///     the turn states the truth if it is wrong.</para></summary>
internal static class LocalModelFacts
{
  /// <summary>The model types that cannot serve a chat turn.</summary>
  private static readonly string[] NonChatTypes = ["embeddings", "embedding"];

  /// <summary>The model types that accept image input.</summary>
  private static readonly string[] VisionTypes = ["vlm", "vision"];

  /// <summary>The entry one model element from LM Studio's own list describes, or null when the
  ///     element names no model or names one that cannot serve a chat turn.</summary>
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

  /// <summary>The entry one model element from the OpenAI-compatible list describes, or null
  ///     when the element names no model or names one that cannot serve a chat turn.
  ///     <para>THE COMPATIBLE LIST IS NOT ALWAYS IDS ONLY. llama.cpp publishes each model's
  ///     metadata under <c>meta</c> - the per-request usable window in <c>n_ctx</c> and the
  ///     trained maximum in <c>n_ctx_train</c> - and what the model can read and write under
  ///     <c>architecture</c>; llama.cpp's router states the usable window as
  ///     <c>context_length</c>; vLLM states it as <c>max_model_len</c>. Each is read when the
  ///     server states it, and a server that states none of them leaves the window unknown.
  ///     </para>
  ///     <para>A MODEL THAT CANNOT PRODUCE TEXT IS EXCLUDED: llama.cpp states a decision model
  ///     as <c>decisions</c> and a speech model as <c>audio</c> without <c>text</c>, and neither
  ///     can answer a chat turn.</para></summary>
  /// <param name="model">One model element from the compatible list.</param>
  public static ModelProviderEntry? CompatibleEntry(JsonElement model)
  {
    if (model.ValueKind != JsonValueKind.Object
        || StringMember(model, "id") is not { Length: > 0 } modelId)
    {
      return null;
    }

    string[]? outputs = StringArrayMember(model, "architecture", "output_modalities");
    if (outputs is { Length: > 0 }
        && !outputs.Contains("text", StringComparer.OrdinalIgnoreCase))
    {
      return null;
    }

    string[]? inputs = StringArrayMember(model, "architecture", "input_modalities");
    bool vision = inputs?.Contains("image", StringComparer.OrdinalIgnoreCase) == true;
    return new ModelProviderEntry(
        modelId,
        ModelVendors.Local,
        PromptPricePerToken: null,
        PromptCacheReadPricePerToken: null,
        CompletionPricePerToken: null,
        ContextLength: ContextLength(model),
        MaxCompletionTokens: 0,
        SupportsToolUse: true,
        SupportsVision: vision,
        SupportsTextOutput: true,
        IntelligenceScore: null,
        CodingScore: null,
        AgenticScore: null,
        LatencyMs: null,
        ThroughputTokensPerSec: null,
        Description: null);
  }

  /// <summary>The context window a compatible-list element states, or zero when it states none.
  ///     <para>THE USABLE WINDOW IS PREFERRED OVER THE TRAINED MAXIMUM: a server that loaded a
  ///     model at a smaller context than it was trained for can only serve the smaller one, and
  ///     a budget sized to the trained maximum would overrun what the server accepts.</para>
  ///     </summary>
  /// <param name="model">One model element from the compatible list.</param>
  private static int ContextLength(JsonElement model)
  {
    int usable = NestedInteger(model, "meta", "n_ctx");
    if (usable > 0)
    {
      return usable;
    }

    int router = Integer(model, "context_length");
    if (router > 0)
    {
      return router;
    }

    int vllm = Integer(model, "max_model_len");
    return vllm > 0 ? vllm : NestedInteger(model, "meta", "n_ctx_train");
  }

  /// <summary>The member name a model's metadata keys the context window under, after the
  ///     model's architecture (<c>llama.context_length</c>, <c>qwen3.context_length</c>).</summary>
  private const string ContextLengthMember = ".context_length";

  /// <summary>The context window a model-detail answer states, or zero when it states none.
  ///     <para>OLLAMA'S <c>/api/show</c> PUBLISHES THE WINDOW UNDER <c>model_info</c>, KEYED BY
  ///     THE MODEL'S ARCHITECTURE: the member is <c>&lt;architecture&gt;.context_length</c>, so
  ///     the window is the member whose name ends in <c>.context_length</c>.</para></summary>
  /// <param name="detail">The model-detail answer.</param>
  public static int DetailContextLength(JsonElement detail)
  {
    if (detail.ValueKind != JsonValueKind.Object
        || !detail.TryGetProperty("model_info", out JsonElement info)
        || info.ValueKind != JsonValueKind.Object)
    {
      return 0;
    }

    int window = 0;
    foreach (JsonProperty member in info.EnumerateObject())
    {
      if (member.Name.EndsWith(ContextLengthMember, StringComparison.OrdinalIgnoreCase)
          && member.Value.ValueKind == JsonValueKind.Number
          && member.Value.TryGetInt32(out int stated)
          && stated > window)
      {
        window = stated;
      }
    }

    return window;
  }

  /// <summary>The context window each running model is served at, keyed by the model names the
  ///     answer carries, or empty when the server runs none. Ollama's <c>/api/ps</c> states the
  ///     loaded window as <c>context_length</c>, which is the window a request is held to - it
  ///     can be smaller than the trained maximum the model's detail states.</summary>
  /// <param name="running">The running-model answer.</param>
  public static IReadOnlyDictionary<string, int> LoadedContextLengths(JsonElement running)
  {
    Dictionary<string, int> windows = [];
    if (running.ValueKind != JsonValueKind.Object
        || !running.TryGetProperty("models", out JsonElement models)
        || models.ValueKind != JsonValueKind.Array)
    {
      return windows;
    }

    foreach (JsonElement model in models.EnumerateArray())
    {
      if (model.ValueKind != JsonValueKind.Object)
      {
        continue;
      }

      int window = Integer(model, "context_length");
      if (window <= 0)
      {
        continue;
      }

      string?[] names = [StringMember(model, "name"), StringMember(model, "model")];
      foreach (string name in names.OfType<string>().Where(name => name.Length > 0))
      {
        windows[name] = window;
      }
    }

    return windows;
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

  /// <summary>An integer member of a nested object, or zero when either states none.</summary>
  /// <param name="element">The element.</param>
  /// <param name="container">The nested object's member name.</param>
  /// <param name="name">The member name inside it.</param>
  private static int NestedInteger(JsonElement element, string container, string name)
      => element.TryGetProperty(container, out JsonElement nested)
          && nested.ValueKind == JsonValueKind.Object
              ? Integer(nested, name)
              : 0;

  /// <summary>A string array member of a nested object, or null when either states none.
  ///     </summary>
  /// <param name="element">The element.</param>
  /// <param name="container">The nested object's member name.</param>
  /// <param name="name">The member name inside it.</param>
  private static string[]? StringArrayMember(JsonElement element, string container, string name)
  {
    if (!element.TryGetProperty(container, out JsonElement nested)
        || nested.ValueKind != JsonValueKind.Object
        || !nested.TryGetProperty(name, out JsonElement array)
        || array.ValueKind != JsonValueKind.Array)
    {
      return null;
    }

    List<string> values = [];
    foreach (JsonElement item in array.EnumerateArray())
    {
      if (item.ValueKind == JsonValueKind.String && item.GetString() is { } value)
      {
        values.Add(value);
      }
    }

    return [.. values];
  }
}
