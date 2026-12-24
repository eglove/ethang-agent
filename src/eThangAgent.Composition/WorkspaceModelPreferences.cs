using System.Text.Json;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Composition;

/// <summary>Strict parsing and durable keys for the two model choices a workspace keeps
///     beside its main model: the model a model-launched sibling runs on, and the model the
///     change narration is asked through.
///     <para>ONE ROW PER WORKSPACE, under a key carrying the workspace root. The stored value
///     is a JSON object naming the model id and the vendor that serves it; an absent row is
///     no choice, and anything that is not exactly that shape is a named failure.</para>
///     <para>THE VENDOR IS PART OF THE VALUE: the same model id under two vendors is two
///     different models, and a narration model may be served by a vendor other than the
///     session's.</para></summary>
public static class WorkspaceModelPreferences
{
  /// <summary>App-preference key prefix holding one workspace's default sub-agent model.</summary>
  public const string SubAgentPrefix = "workspace_subagent_model:";

  /// <summary>App-preference key prefix holding one workspace's narration model.</summary>
  public const string NarrationPrefix = "workspace_narration_model:";

  /// <summary>The named failure code every parse error carries.</summary>
  private const string ErrorCode = "InvalidWorkspaceModel";

  /// <summary>The key one workspace's default sub-agent model lives under.</summary>
  /// <param name="workspaceRoot">The workspace's root.</param>
  public static string SubAgentKey(string workspaceRoot) => SubAgentPrefix + workspaceRoot;

  /// <summary>The key one workspace's narration model lives under.</summary>
  /// <param name="workspaceRoot">The workspace's root.</param>
  public static string NarrationKey(string workspaceRoot) => NarrationPrefix + workspaceRoot;

  /// <summary>Serializes one model reference to the stored JSON shape.</summary>
  /// <param name="entry">The model and the vendor that serves it.</param>
  public static string Serialize(ModelSelectionEntry entry)
  {
    ArgumentNullException.ThrowIfNull(entry);
    return JsonSerializer.Serialize(entry);
  }

  /// <summary>Parses a stored model reference. Null or blank is no choice; a value that is
  ///     not a JSON object naming a non-blank model id is a named failure.</summary>
  /// <param name="stored">The stored value.</param>
  public static Result<ModelSelectionEntry?> Parse(string? stored)
  {
    if (string.IsNullOrWhiteSpace(stored))
    {
      return Result.Success<ModelSelectionEntry?>(null);
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(stored);
      return ReadEntry(document.RootElement);
    }
    catch (JsonException ex)
    {
      return Result.Failure<ModelSelectionEntry?>(new DomainError(ErrorCode,
          "the workspace model preference is not valid JSON: " + ex.Message));
    }
  }

  /// <summary>The entry one stored element describes, or a named failure.</summary>
  /// <param name="root">The parsed stored value.</param>
  private static Result<ModelSelectionEntry?> ReadEntry(JsonElement root)
  {
    if (root.ValueKind is not JsonValueKind.Object
        || !root.TryGetProperty("ModelId", out JsonElement modelId)
        || modelId.ValueKind is not JsonValueKind.String
        || modelId.GetString() is not { Length: > 0 } id
        || string.IsNullOrWhiteSpace(id))
    {
      return Result.Failure<ModelSelectionEntry?>(new DomainError(ErrorCode,
          "the workspace model preference must be a JSON object naming a non-blank ModelId."));
    }

    string? vendor = root.TryGetProperty("ProviderId", out JsonElement provider)
        && provider.ValueKind is JsonValueKind.String
            ? provider.GetString()
            : null;
    return Result.Success<ModelSelectionEntry?>(new ModelSelectionEntry(id, vendor));
  }
}
