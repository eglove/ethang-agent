using System.Diagnostics;
using System.Text;
using System.Text.Json;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Local.ACL;

/// <summary>Reads a chat-completions event stream into one assembled response.
///     <para>EVERY CHUNK CARRIES A DELTA, and the deltas are accumulated here rather than by the
///     caller: content fragments concatenate into the content, <c>reasoning_content</c>
///     fragments into the reasoning, and tool-call fragments into whole calls. The assembled
///     response is the SAME value the non-streaming call produces for the same request, so a
///     caller cannot tell which path served it.</para>
///     <para>A STREAM THAT ENDS WITHOUT ITS TERMINATOR IS A NAMED FAILURE. A connection dropped
///     mid-answer would otherwise read as a model that stopped talking, which is exactly the
///     truncation a caller must be able to see.</para>
///     <para>THE DELTAS ARE OBSERVATIONAL: a failure still travels exclusively through the
///     returned result, and a sink that throws cannot fail the call.</para></summary>
internal static class LocalStreamReader
{
  /// <summary>The stream's terminator.</summary>
  private const string DonePayload = "[DONE]";

  /// <summary>Reads the whole stream, invoking the sinks as fragments arrive.</summary>
  /// <param name="response">The successful response whose body is the stream.</param>
  /// <param name="onContentDelta">The content sink, or null.</param>
  /// <param name="onReasoningDelta">The reasoning sink, or null.</param>
  /// <param name="ct">Cancellation.</param>
  public static async Task<Result<ModelResponse>> ReadAsync(HttpResponseMessage response,
      Action<string>? onContentDelta, Action<string>? onReasoningDelta, CancellationToken ct)
  {
    Accumulator accumulated = new();
    Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
    await using (stream.ConfigureAwait(false))
    {
      using StreamReader reader = new(stream, Encoding.UTF8);
      return await ReadLinesAsync(reader, accumulated, onContentDelta, onReasoningDelta, ct)
          .ConfigureAwait(false);
    }
  }

  /// <summary>Reads the stream's lines until the terminator or the end of the body.</summary>
  /// <param name="reader">The stream's reader.</param>
  /// <param name="accumulated">The response being assembled.</param>
  /// <param name="onContentDelta">The content sink, or null.</param>
  /// <param name="onReasoningDelta">The reasoning sink, or null.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<Result<ModelResponse>> ReadLinesAsync(StreamReader reader,
      Accumulator accumulated, Action<string>? onContentDelta, Action<string>? onReasoningDelta,
      CancellationToken ct)
  {
    while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
    {
      if (!line.StartsWith("data:", StringComparison.Ordinal))
      {
        continue;
      }

      string payload = line[5..].Trim();
      if (payload.Length == 0)
      {
        continue;
      }

      if (string.Equals(payload, DonePayload, StringComparison.Ordinal))
      {
        return Result.Success(accumulated.Build(firstTokenMs: accumulated.FirstDeltaMs()));
      }

      Result<bool> applied = accumulated.Apply(payload, onContentDelta, onReasoningDelta);
      if (!applied.IsSuccess)
      {
        return Result.Failure<ModelResponse>(applied.Error);
      }
    }

    return Result.Failure<ModelResponse>(new DomainError("ProviderError",
        "the local model server's stream ended without its [DONE] terminator."));
  }

  /// <summary>The response being assembled from the stream's fragments.</summary>
  private sealed class Accumulator
  {
    private readonly StringBuilder _content = new();
    private readonly StringBuilder _reasoning = new();
    private readonly List<PendingToolCall> _calls = [];
    private FinishReason _finish = FinishReason.Unknown;
    private TokenUsage? _usage;
    private string? _servedModel;
    private long _firstDeltaAt;

    /// <summary>How long after dispatch the first delta arrived, or null when none did.
    ///     <para>NULL, NEVER ZERO, WHEN NOTHING ARRIVED: a stream that emitted no fragment has
    ///     no first one, and a fabricated zero would read as instant responsiveness.</para>
    ///     </summary>
    public long? FirstDeltaMs()
        => _firstDeltaAt == 0
            ? null
            : (long)Stopwatch.GetElapsedTime(_firstDeltaAt).TotalMilliseconds;

    /// <summary>Applies one chunk's payload.</summary>
    /// <param name="payload">The chunk's JSON text.</param>
    /// <param name="onContentDelta">The content sink, or null.</param>
    /// <param name="onReasoningDelta">The reasoning sink, or null.</param>
    public Result<bool> Apply(string payload, Action<string>? onContentDelta,
        Action<string>? onReasoningDelta)
    {
      try
      {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement chunk = document.RootElement;
        _servedModel ??= StringMember(chunk, "model");
        // THE USAGE ARRIVES ON ITS OWN CHUNK, after the last content delta and often with no
        // choice at all, so it is read from the chunk rather than from a choice.
        if (LocalResponse.UsageOf(chunk) is { } usage)
        {
          _usage = usage;
        }

        if (chunk.TryGetProperty("choices", out JsonElement choices)
            && choices.ValueKind == JsonValueKind.Array
            && choices.GetArrayLength() > 0)
        {
          ApplyChoice(choices[0], onContentDelta, onReasoningDelta);
        }

        return Result.Success(true);
      }
      catch (JsonException ex)
      {
        return Result.Failure<bool>(new DomainError("ProviderError",
            $"the local model server sent a stream chunk that is not valid JSON: {ex.Message}"));
      }
    }

    /// <summary>The assembled response.</summary>
    /// <param name="firstTokenMs">When the first delta arrived.</param>
    public ModelResponse Build(long? firstTokenMs)
    {
      string? reasoning = _reasoning.Length == 0 ? null : _reasoning.ToString();
      return new(
          _content.Length == 0 ? null : _content.ToString(),
          [.. _calls.Select(call => new ToolCallRequest(call.Id, call.Name, call.Arguments))],
          _finish,
          _usage)
      {
        Reasoning = reasoning,
        ReasoningItemJson = LocalReasoning.Payload(reasoning),
        ServedModelId = _servedModel,
        FirstTokenMs = firstTokenMs,
      };
    }

    /// <summary>Applies one choice's delta.</summary>
    /// <param name="choice">The choice element.</param>
    /// <param name="onContentDelta">The content sink, or null.</param>
    /// <param name="onReasoningDelta">The reasoning sink, or null.</param>
    private void ApplyChoice(JsonElement choice, Action<string>? onContentDelta,
        Action<string>? onReasoningDelta)
    {
      if (StringMember(choice, "finish_reason") is { Length: > 0 } reason)
      {
        _finish = LocalFinishReason.Of(reason);
      }

      if (!choice.TryGetProperty("delta", out JsonElement delta)
          || delta.ValueKind != JsonValueKind.Object)
      {
        return;
      }

      Append(StringMember(delta, "content"), _content, onContentDelta);
      Append(StringMember(delta, LocalReasoning.Member), _reasoning, onReasoningDelta);
      ApplyToolCalls(delta);
    }

    /// <summary>Appends one fragment to its accumulator and announces it.</summary>
    /// <param name="fragment">The fragment, or null when the chunk carried none.</param>
    /// <param name="into">The accumulator it belongs to.</param>
    /// <param name="sink">The sink to announce it on, or null.</param>
    private void Append(string? fragment, StringBuilder into, Action<string>? sink)
    {
      if (string.IsNullOrEmpty(fragment))
      {
        return;
      }

      if (_firstDeltaAt == 0)
      {
        _firstDeltaAt = Stopwatch.GetTimestamp();
      }

      _ = into.Append(fragment);
      sink?.Invoke(fragment);
    }

    /// <summary>Applies the tool-call fragments a delta carries, keyed by their index: the wire
    ///     splits one call's id, name and arguments across chunks, and the index is what says
    ///     which call a fragment belongs to.</summary>
    /// <param name="delta">The delta element.</param>
    private void ApplyToolCalls(JsonElement delta)
    {
      if (!delta.TryGetProperty("tool_calls", out JsonElement calls)
          || calls.ValueKind != JsonValueKind.Array)
      {
        return;
      }

      foreach (JsonElement fragment in calls.EnumerateArray()
          .Where(fragment => fragment.ValueKind == JsonValueKind.Object))
      {
        ApplyToolCall(fragment);
      }
    }

    /// <summary>Applies one tool-call fragment, growing the list to its index.</summary>
    /// <param name="fragment">The fragment element.</param>
    private void ApplyToolCall(JsonElement fragment)
    {
      int index = fragment.TryGetProperty("index", out JsonElement stated)
          && stated.ValueKind == JsonValueKind.Number
          && stated.TryGetInt32(out int position)
              ? position
              : _calls.Count;
      while (_calls.Count <= index)
      {
        _calls.Add(new PendingToolCall());
      }

      PendingToolCall call = _calls[index];
      call.Id = StringMember(fragment, "id") ?? call.Id;
      if (fragment.TryGetProperty("function", out JsonElement function)
          && function.ValueKind == JsonValueKind.Object)
      {
        call.Name = StringMember(function, "name") ?? call.Name;
        call.AppendArguments(StringMember(function, "arguments"));
      }
    }

    /// <summary>A string member's value, or null when the element states none.</summary>
    /// <param name="element">The element.</param>
    /// <param name="name">The member name.</param>
    private static string? StringMember(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
  }

  /// <summary>One tool call being assembled from its fragments.</summary>
  private sealed class PendingToolCall
  {
    private readonly StringBuilder _arguments = new();

    /// <summary>The call's id, or an empty string when no chunk stated one.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The function's name, or an empty string when no chunk stated one.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The arguments as the JSON text the wire carries, or an empty object when no
    ///     chunk stated any.</summary>
    public string Arguments => _arguments.Length == 0 ? "{}" : _arguments.ToString();

    /// <summary>Appends one arguments fragment.</summary>
    /// <param name="fragment">The fragment, or null when the chunk carried none.</param>
    public void AppendArguments(string? fragment)
    {
      if (!string.IsNullOrEmpty(fragment))
      {
        _ = _arguments.Append(fragment);
      }
    }
  }
}
