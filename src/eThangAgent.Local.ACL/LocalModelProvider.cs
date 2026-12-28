using System.Diagnostics;
using System.Net;
using System.Text.Json;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.Provider.Wire;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Local.ACL;

/// <summary>Implements <see cref="IModelProvider"/> over a local model server's
///     OpenAI-compatible chat completions endpoint.
///     <para>THE COMPATIBLE ENDPOINT AND NOT A NATIVE ONE, because it is the surface every local
///     server publishes: LM Studio, llama.cpp's server, vLLM and Ollama's compatible shim all
///     answer it, so one provider reaches all of them and the address is the only thing that
///     differs.</para>
///     <para>ONE MODEL PER REQUEST. The model id travels in the body and nowhere else; there is
///     no models array and no routing-variant suffix, because a local server has neither. A
///     config that names a fallback list is served by the harness's walk, never by this
///     provider.</para>
///     <para>ONE ATTEMPT PER CALL. This provider never retries: a model the server refused is a
///     verdict the harness's walk acts on, and retrying inside the ACL would delay the drop it is
///     supposed to make.</para>
///     <para>EVERY FAILURE IS A NAMED <see cref="DomainError"/> CARRYING THE SERVER'S OWN TEXT.
///     A body this provider cannot read is a named failure, never an empty successful
///     response.</para></summary>
/// <param name="http">The HTTP client every call goes through.</param>
/// <param name="config">The address this provider calls.</param>
public sealed class LocalModelProvider(HttpClient http, LocalServerConfiguration config)
    : IModelProvider
{
  /// <summary>The server refused the request as unauthorized: a configuration fault, never a
  ///     busy pool.</summary>
  private const string ProviderUnauthorized = "ProviderUnauthorized";

  /// <summary>The server failed in a way that is not about the model.</summary>
  private const string ProviderError = "ProviderError";

  /// <summary>The model is rate limited or has no capacity free.</summary>
  private const string RateLimited = "RateLimited";

  /// <summary>The server refused this request, or serves no such model.</summary>
  private const string ModelRejected = "ModelRejected";

  /// <summary>The call ran out of time.</summary>
  private const string ProviderTimeout = "ProviderTimeout";

  /// <summary>The request exceeded the model's context window.</summary>
  private const string ContextWindowExceeded = "ContextWindowExceeded";

  /// <summary>A request this provider cannot send as it stands.</summary>
  private const string InvalidRequest = "InvalidRequest";

  /// <summary>The request carries an image and the model takes none.</summary>
  private const string ImageInputUnsupported = "ImageInputUnsupported";

  /// <summary>Substrings that identify a context-window overflow in a 400 body. Matched
  ///     case-insensitively, because servers capitalize inconsistently.</summary>
  private static readonly string[] ContextOverflowMarkers =
  [
      "maximum context length",
      "context_length_exceeded",
      "context length exceeded",
      "reduce the length of the messages",
      "prompt is too long",
      "exceeds the maximum token count",
      "available context size",
      "context window",
  ];

  /// <summary>The path the compatible chat completions endpoint is served on.</summary>
  private const string ChatCompletionsPath = "v1/chat/completions";

  private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
  private readonly LocalServerConfiguration _config =
      config ?? throw new ArgumentNullException(nameof(config));

  /// <inheritdoc />
  public async Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(config);
    Result<Dictionary<string, object?>> body = BuildBody(config, request, stream: false);
    return body.IsSuccess
        ? await SendOnceAsync(body.Value, stream: false, null, null, ct).ConfigureAwait(false)
        : Result.Failure<ModelResponse>(body.Error);
  }

  /// <inheritdoc />
  public async Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config,
      ModelRequest request, Action<string>? onContentDelta = null,
      Action<string>? onReasoningDelta = null, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(config);
    Result<Dictionary<string, object?>> body = BuildBody(config, request, stream: true);
    return body.IsSuccess
        ? await SendOnceAsync(body.Value, stream: true, onContentDelta, onReasoningDelta, ct)
            .ConfigureAwait(false)
        : Result.Failure<ModelResponse>(body.Error);
  }

  /// <summary>Sends one request and translates the answer, streaming the body when the caller
  ///     asked for a stream and the response is one.
  ///     <para>A SERVER THAT IGNORES THE STREAM FLAG IS READ AS A PLAIN BODY: the response is
  ///     parsed exactly as the non-streaming path parses it, so a transport fallback never changes
  ///     the parsing rules.</para></summary>
  /// <param name="body">The built request body, which already names the model.</param>
  /// <param name="stream">True when the caller asked for a stream.</param>
  /// <param name="onContentDelta">The content sink, or null.</param>
  /// <param name="onReasoningDelta">The reasoning sink, or null.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<ModelResponse>> SendOnceAsync(
      Dictionary<string, object?> body, bool stream, Action<string>? onContentDelta,
      Action<string>? onReasoningDelta, CancellationToken ct)
  {
    long started = Stopwatch.GetTimestamp();
    try
    {
      using HttpRequestMessage request = new(HttpMethod.Post, _config.Endpoint(ChatCompletionsPath))
      {
        Content = JsonContent.Create(body),
      };
      using HttpResponseMessage response = await _http
          .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
      if (!response.IsSuccessStatusCode)
      {
        return await StatusFailureAsync(response, ct).ConfigureAwait(false);
      }

      Result<ModelResponse> parsed = stream && IsEventStream(response)
          ? await LocalStreamReader.ReadAsync(response, onContentDelta, onReasoningDelta, ct)
              .ConfigureAwait(false)
          : await ReadJsonBodyAsync(response, ct).ConfigureAwait(false);
      return Stamp(parsed, started);
    }
    catch (OperationCanceledException)
    {
      return Result.Failure<ModelResponse>(new DomainError(ProviderTimeout,
          $"the local model server at {_config.BaseUrl.Authority} did not answer before the call "
          + "was cancelled."));
    }
    catch (HttpRequestException ex)
    {
      return Result.Failure<ModelResponse>(new DomainError(ProviderError,
          $"the local model server at {_config.BaseUrl.Authority} could not be reached: {ex.Message}"));
    }
    catch (IOException ex)
    {
      return Result.Failure<ModelResponse>(new DomainError(ProviderError,
          $"the connection to the local model server was lost while reading the response: {ex.Message}"));
    }
  }

  /// <summary>True when the response is an event stream rather than a single JSON body.
  ///     </summary>
  /// <param name="response">The response.</param>
  private static bool IsEventStream(HttpResponseMessage response)
      => string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream",
          StringComparison.OrdinalIgnoreCase);

  /// <summary>Stamps a successful response with how long the call took. A failure is returned
  ///     untouched: a failed call produced no response to describe.</summary>
  /// <param name="result">The parsed result.</param>
  /// <param name="started">The dispatch timestamp.</param>
  private static Result<ModelResponse> Stamp(Result<ModelResponse> result, long started)
      => result.IsSuccess
          ? Result.Success(result.Value with
          {
            DurationMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
          })
          : result;

  /// <summary>Builds the request body: the message list, the sampling knobs, the tools, the
  ///     stream flag, and on a stream the request that the server report token usage. Every
  ///     named refusal happens before a request is built, so a request this provider will not
  ///     send costs no round trip.</summary>
  /// <param name="config">The model this call names.</param>
  /// <param name="request">The turn's request.</param>
  /// <param name="stream">True when the caller asked for a stream.</param>
  private static Result<Dictionary<string, object?>> BuildBody(ModelConfig config,
      ModelRequest request, bool stream)
  {
    if (string.IsNullOrWhiteSpace(config.ModelId))
    {
      return Result.Failure<Dictionary<string, object?>>(new DomainError(InvalidRequest,
          "the request names no model."));
    }

    if (CarriesImage(request) && !config.AcceptsImageInput)
    {
      return Result.Failure<Dictionary<string, object?>>(new DomainError(ImageInputUnsupported,
          $"the request carries an image and {config.ModelId} does not accept image input."));
    }

    Result<List<object>> messages = Messages(request);
    if (!messages.IsSuccess)
    {
      return Result.Failure<Dictionary<string, object?>>(messages.Error);
    }

    Dictionary<string, object?> body = new()
    {
      ["model"] = config.ModelId,
      ["messages"] = messages.Value,
    };
    ApplySampling(body, config);
    ApplyReasoning(body, config);
    ApplyTools(body, request);
    if (stream)
    {
      body["stream"] = true;
      body["stream_options"] = new Dictionary<string, object?> { ["include_usage"] = true };
    }

    return Result.Success(body);
  }

  /// <summary>Writes the sampling knobs the model config states. A knob the config leaves null
  ///     is omitted so the server's own default applies, rather than being sent as a value the
  ///     user never chose.</summary>
  /// <param name="body">The body being built.</param>
  /// <param name="config">The model this call names.</param>
  private static void ApplySampling(Dictionary<string, object?> body, ModelConfig config)
  {
    body["max_tokens"] = config.MaxTokens;
    body["temperature"] = config.Temperature;
    AddWhenSet(body, "top_p", config.TopP);
    AddWhenSet(body, "top_k", config.TopK);
    AddWhenSet(body, "seed", config.Seed);
    AddWhenSet(body, "frequency_penalty", config.FrequencyPenalty);
    AddWhenSet(body, "presence_penalty", config.PresencePenalty);
    AddWhenSet(body, "repetition_penalty", config.RepetitionPenalty);
  }

  /// <summary>Writes the reasoning-off signal when the config asks for no reasoning. A server
  ///     that does not know the member ignores it, and one that does ends the model's thinking
  ///     before it writes its answer.</summary>
  /// <param name="body">The body being built.</param>
  /// <param name="config">The model this call names.</param>
  private static void ApplyReasoning(Dictionary<string, object?> body, ModelConfig config)
  {
    if (config.Effort is ReasoningEffort.None)
    {
      body["reasoning_effort"] = "none";
    }
  }

  /// <summary>Writes a knob only when the config states one.</summary>
  /// <param name="body">The body being built.</param>
  /// <param name="member">The wire member name.</param>
  /// <param name="value">The value, or null to omit the member.</param>
  private static void AddWhenSet<T>(Dictionary<string, object?> body, string member, T? value)
      where T : struct
  {
    if (value is { } stated)
    {
      body[member] = stated;
    }
  }

  /// <summary>Writes the tool array when the request advertises tools: the wire's nested
  ///     function shape, with the parameter schema and the required subset.</summary>
  /// <param name="body">The body being built.</param>
  /// <param name="request">The turn's request.</param>
  private static void ApplyTools(Dictionary<string, object?> body, ModelRequest request)
  {
    if (request.Tools is { Count: > 0 } tools)
    {
      body["tools"] = new List<object>(tools.Select(ToolEntry));
    }
  }

  /// <summary>One tool in the wire's nested function shape.</summary>
  /// <param name="tool">The tool's advertised contract.</param>
  private static Dictionary<string, object?> ToolEntry(ToolDefinition tool)
      => new()
      {
        ["type"] = "function",
        ["function"] = new Dictionary<string, object?>
        {
          ["name"] = tool.Name,
          ["description"] = tool.Description,
          ["parameters"] = new Dictionary<string, object?>
          {
            ["type"] = "object",
            ["properties"] = tool.Parameters.ToDictionary(
                parameter => parameter.Name,
                parameter => (object)ParameterSchema(parameter)),
            ["required"] = tool.RequiredParameters.ToArray(),
          },
        },
      };

  /// <summary>One parameter's JSON schema.</summary>
  /// <param name="parameter">The parameter's advertised contract.</param>
  private static Dictionary<string, object?> ParameterSchema(ToolParameter parameter)
  {
    Dictionary<string, object?> schema = new()
    {
      ["type"] = SchemaType(parameter.Type),
      ["description"] = parameter.Description,
    };
    if (parameter.Type is ToolParameterType.TextArray or ToolParameterType.ObjectArray)
    {
      schema["items"] = new Dictionary<string, object?>
      {
        ["type"] = parameter.Type == ToolParameterType.TextArray ? "string" : "object",
      };
    }

    if (parameter.Minimum is { } minimum)
    {
      schema["minimum"] = minimum;
    }

    return schema;
  }

  /// <summary>The JSON schema type a harness parameter type states.</summary>
  /// <param name="type">The parameter type.</param>
  private static string SchemaType(ToolParameterType type) => type switch
  {
    ToolParameterType.Text => "string",
    ToolParameterType.TextArray => "array",
    ToolParameterType.WholeNumber => "integer",
    ToolParameterType.Flag => "boolean",
    ToolParameterType.ObjectValue => "object",
    ToolParameterType.ObjectArray => "array",
    _ => throw new ArgumentOutOfRangeException(nameof(type), type,
        "Every parameter type must state its own schema type."),
  };

  /// <summary>True when the request carries an image whose bytes this call would send.
  ///     <para>A WITHHELD IMAGE IS NOT CARRIED: an image from an earlier turn renders as a
  ///     marker, so it needs no image support from the model. Only a part the resend plan sends
  ///     makes the request an image-bearing one.</para></summary>
  /// <param name="request">The turn's request.</param>
  private static bool CarriesImage(ModelRequest request)
  {
    ImageResendPlan plan = ImageResendPlan.For(request.Messages);
    for (int index = 0; index < request.Messages.Count; index++)
    {
      if (request.Messages[index].Parts is { Count: > 0 } parts
          && parts.Any(part => plan.Sends(part, index)))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>The wire message list.
  ///     <para>THE SYSTEM PROMPT RIDES AS A SYSTEM MESSAGE: the compatible chat body carries
  ///     instructions as a message, not as a top-level field.</para>
  ///     <para>A TOOL RESULT WITH NO CALL ID IS A NAMED FAILURE: the wire attributes a result to
  ///     a call by id, so a result that names none cannot be sent.</para></summary>
  /// <param name="request">The turn's request.</param>
  private static Result<List<object>> Messages(ModelRequest request)
  {
    List<object> messages = [];
    if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
    {
      messages.Add(MessageEntry("system", request.SystemPrompt));
    }

    ImageResendPlan plan = ImageResendPlan.For(request.Messages);
    for (int index = 0; index < request.Messages.Count; index++)
    {
      Message message = request.Messages[index];
      if (message.Role == Role.Tool && string.IsNullOrEmpty(message.ToolCallId))
      {
        return Result.Failure<List<object>>(new DomainError(InvalidRequest,
            "a tool message carries no call id, so the server cannot attribute its result."));
      }

      messages.Add(WireMessage(message, plan, index));
    }

    return Result.Success(messages);
  }

  /// <summary>One conversation message on the wire.
  ///     <para>AN ASSISTANT MESSAGE CARRYING A REASONING PAYLOAD GOES OUT WITH
  ///     <c>reasoning_content</c>: a server whose chat template preserves reasoning in history
  ///     reads it back, and one that does not know the member ignores it. A message with no
  ///     payload, and every message that is not an assistant message, carries no such member.
  ///     </para></summary>
  /// <param name="message">The message.</param>
  /// <param name="plan">The resend decision for the whole request.</param>
  /// <param name="index">The message's index in the request.</param>
  private static Dictionary<string, object?> WireMessage(Message message, ImageResendPlan plan,
      int index)
  {
    Dictionary<string, object?> wire = new()
    {
      ["role"] = RoleName(message.Role),
      ["content"] = Content(message, plan, index),
    };
    if (message.Role == Role.Tool)
    {
      wire["tool_call_id"] = message.ToolCallId;
    }

    if (message.ToolCalls is { Count: > 0 } calls)
    {
      wire["tool_calls"] = new List<object>(calls.Select(WireToolCall));
    }

    if (message.Role == Role.Assistant
        && LocalReasoning.Text(message.ReasoningJson) is { } reasoning)
    {
      wire[LocalReasoning.Member] = reasoning;
    }

    return wire;
  }

  /// <summary>The wire name of a message role.</summary>
  /// <param name="role">The role.</param>
  private static string RoleName(Role role) => role switch
  {
    Role.System => "system",
    Role.User => "user",
    Role.Assistant => "assistant",
    Role.Tool => "tool",
    _ => throw new ArgumentOutOfRangeException(nameof(role), role,
        "Every role must state its own wire name."),
  };

  /// <summary>One assistant tool call on the wire: the id, the function name, and the arguments
  ///     as the JSON text the wire carries.</summary>
  /// <param name="call">The call the model made.</param>
  private static Dictionary<string, object?> WireToolCall(ToolCall call)
      => new()
      {
        ["id"] = call.Id,
        ["type"] = "function",
        ["function"] = new Dictionary<string, object?>
        {
          ["name"] = call.Name,
          ["arguments"] = call.Arguments,
        },
      };

  /// <summary>A message's content: the plain text, or an input-part array when the message
  ///     carries an image whose bytes this call sends.
  ///     <para>A WITHHELD OR STORED IMAGE RENDERS AS ITS MARKER, the same rendering every other
  ///     parts consumer emits, so the history still records that a picture was there.</para>
  ///     </summary>
  /// <param name="message">The message.</param>
  /// <param name="plan">The resend decision for the whole request.</param>
  /// <param name="index">The message's index in the request.</param>
  private static object Content(Message message, ImageResendPlan plan, int index)
  {
    if (message.Parts is not { Count: > 0 } parts)
    {
      return message.Content;
    }

    List<object> content = [.. parts.Select(part => PartEntry(part, plan, index))];
    bool hasText = parts.Any(part => part is MessagePart.TextPart)
        || string.IsNullOrEmpty(message.Content);
    if (!hasText)
    {
      content.Insert(0, TextEntry(message.Content));
    }

    return content;
  }

  /// <summary>One content part on the wire.</summary>
  /// <param name="part">The part.</param>
  /// <param name="plan">The resend decision for the whole request.</param>
  /// <param name="index">The owning message's index in the request.</param>
  private static Dictionary<string, object?> PartEntry(MessagePart part, ImageResendPlan plan,
      int index) => part switch
      {
        MessagePart.TextPart text => TextEntry(text.Text),
        MessagePart.ImagePart image when plan.Sends(image, index) => ImageEntry(image),
        MessagePart.ImagePart withheld => TextEntry(
            ImagePartMarker.MarkerForNotResent(withheld.MediaType,
                ImagePartMarker.DecodedByteCount(withheld.Base64Data))),
        MessagePart.ImageReferencePart stored => TextEntry(
            ImagePartMarker.MarkerForStored(stored.MediaType, stored.Path)),
        _ => throw new InvalidOperationException(
            $"Unhandled message part type: {part.GetType().Name}."),
      };

  /// <summary>One text part on the wire.</summary>
  /// <param name="text">The text.</param>
  private static Dictionary<string, object?> TextEntry(string text)
      => new() { ["type"] = "text", ["text"] = text };

  /// <summary>One message whose content is a single text string.</summary>
  /// <param name="role">The wire role name.</param>
  /// <param name="text">The message text.</param>
  private static Dictionary<string, object?> MessageEntry(string role, string text)
      => new() { ["role"] = role, ["content"] = text };

  /// <summary>One image part on the wire, as the data URL the wire reads.</summary>
  /// <param name="image">The image part.</param>
  private static Dictionary<string, object?> ImageEntry(MessagePart.ImagePart image)
      => new()
      {
        ["type"] = "image_url",
        ["image_url"] = new Dictionary<string, object?>
        {
          ["url"] = ImageDataUrl.For(image.MediaType, image.Base64Data),
        },
      };

  /// <summary>Reads a non-streaming body.
  ///     <para>A BODY THAT CANNOT BE READ IS A NAMED FAILURE, never an empty successful
  ///     response: a turn that reported success with no content would look like a model that
  ///     said nothing.</para></summary>
  /// <param name="response">The successful response.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<Result<ModelResponse>> ReadJsonBodyAsync(HttpResponseMessage response,
      CancellationToken ct)
  {
    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    try
    {
      using JsonDocument document = JsonDocument.Parse(body);
      return document.RootElement.ValueKind == JsonValueKind.Object
          ? Result.Success(LocalResponse.Read(document.RootElement))
          : Result.Failure<ModelResponse>(new DomainError(ProviderError,
              "the local model server's response is not a JSON object."));
    }
    catch (JsonException ex)
    {
      return Result.Failure<ModelResponse>(new DomainError(ProviderError,
          $"the local model server's response is not valid JSON: {ex.Message}"));
    }
  }

  /// <summary>Reads the failed response's body and maps its status to a named failure.
  ///     </summary>
  /// <param name="response">The failed response.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<Result<ModelResponse>> StatusFailureAsync(HttpResponseMessage response,
      CancellationToken ct)
  {
    string body = await ReadBodyAsync(response, ct).ConfigureAwait(false);
    return StatusFailure(response.StatusCode, LocalErrorText.Of(body));
  }

  /// <summary>The failed response's body, or an empty string when it cannot be read: a read
  ///     fault never replaces the failure with one of its own.</summary>
  /// <param name="response">The failed response.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<string> ReadBodyAsync(HttpResponseMessage response,
      CancellationToken ct)
  {
    try
    {
      return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is OperationCanceledException or IOException
        or InvalidOperationException or NotSupportedException or ObjectDisposedException)
    {
      return string.Empty;
    }
  }

  /// <summary>Maps an HTTP status to its named failure, carrying the server's own text.
  ///     <para>A 429 IS A RATE LIMIT OR A FULL POOL AND NOTHING MORE: the provider names the
  ///     status and quotes the server's message rather than claiming which limit was
  ///     reached.</para>
  ///     <para>401 AND 403 ARE A REFUSED REQUEST, which is a configuration fault the user fixes
  ///     rather than a model verdict the walk may skip.</para></summary>
  /// <param name="status">The status the response carried.</param>
  /// <param name="detail">The server's own error text.</param>
  private static Result<ModelResponse> StatusFailure(HttpStatusCode status, string detail)
      => (int)status switch
      {
        429 => Failure(RateLimited, status, detail),
        401 or 403 => Failure(ProviderUnauthorized, status, detail),
        408 => Result.Failure<ModelResponse>(new DomainError(ProviderTimeout,
            Detail(status, detail))),
        400 when IsContextOverflow(detail) => Failure(ContextWindowExceeded, status, detail),
        400 or 404 => Failure(ModelRejected, status, detail),
        _ => Failure(ProviderError, status, detail),
      };

  /// <summary>A named failure carrying the status and the server's text.</summary>
  /// <param name="code">The failure code.</param>
  /// <param name="status">The status the response carried.</param>
  /// <param name="detail">The server's own error text.</param>
  private static Result<ModelResponse> Failure(string code, HttpStatusCode status, string detail)
      => Result.Failure<ModelResponse>(new DomainError(code, Detail(status, detail)));

  /// <summary>The failure message: the status and the server's own text.</summary>
  /// <param name="status">The status the response carried.</param>
  /// <param name="detail">The server's own error text, possibly empty.</param>
  private static string Detail(HttpStatusCode status, string detail)
      => detail.Length == 0
          ? $"the local model server returned HTTP {(int)status}."
          : $"the local model server returned HTTP {(int)status}: {detail}";

  /// <summary>True when the error body names the context-length fault. A body that cannot be
  ///     read is not an overflow: classification stays conservative.</summary>
  /// <param name="detail">The server's own error text.</param>
  private static bool IsContextOverflow(string detail)
      => ContextOverflowMarkers.Any(marker =>
          detail.Contains(marker, StringComparison.OrdinalIgnoreCase));
}
