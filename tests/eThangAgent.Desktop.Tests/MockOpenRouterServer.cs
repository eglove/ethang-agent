using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace eThangAgent.Desktop.Tests;

internal sealed partial class MockOpenRouterServer(string responsesPath = "/api/v1/responses") : IDisposable
{
  private readonly HttpListener _listener = new();
  private readonly CancellationTokenSource _cts = new();
  private readonly Queue<string> _scriptedResponses = new();
  private readonly Dictionary<string, Queue<string>> _modelScripts = [];
  private readonly List<(string Marker, Queue<string> Queue)> _contentScripts = [];
  private readonly Dictionary<string, TimeSpan> _modelDelays = [];
  // Dispatch runs every request on its own task, so these are written from more than one
  // thread while the test thread reads them. The snapshots below hand out copies taken under
  // the lock: a live List handed to the test thread throws 'Collection was modified' whenever
  // the server happens to be recording another request at that moment.
  private readonly Lock _gate = new();
  private readonly List<string> _requestBodies = [];
  private readonly string _responsesPath = responsesPath;
  private readonly List<string> _responsesRequestPaths = [];
  private readonly Dictionary<string, Queue<int>> _modelStatuses = [];
  private readonly Queue<int> _anyStatuses = new();
  private string? _catalogResponse;
  public string? EndpointsResponse { get; set; }
  public Task? CatalogGate { get; set; }
  public TaskCompletionSource CatalogRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
  public int CatalogStatusCode { get; set; } = 200;
  private int _port;

  public IReadOnlyList<string> RequestBodies
  {
    get
    {
      lock (_gate)
      {
        return [.. _requestBodies];
      }
    }
  }

  public Uri BaseUrl { get; private set; } = null!;

  /// <summary>Body of the most recent /api/v1/responses request, for asserting what the CLI sent.</summary>
  public string? LastChatRequestBody { get; private set; }

  /// <summary>Absolute path of every responses request the server served.</summary>
  public IReadOnlyList<string> ChatRequestPaths
  {
    get
    {
      lock (_gate)
      {
        return [.. _responsesRequestPaths];
      }
    }
  }

  public void Start()
  {
    // devskim: ignore DS162092 - E2E mock provider server must bind to loopback
    StartListenerOnFreePort("http://127.0.0.1:");
    BaseUrl = new Uri($"http://127.0.0.1:{_port}/");
    _ = Task.Run(LoopAsync, _cts.Token);
  }

  public MockOpenRouterServer Returns(string responseJson)
  {
    lock (_gate)
    {
      _scriptedResponses.Enqueue(responseJson);
    }

    return this;
  }

  /// <summary>Scripts turns for a specific request model: when a responses request body's
  ///     top-level "model" field matches, turns are served from that model's queue
  ///     (first call => first response) instead of the default script. Lets one mock
  ///     server play both parent and child in a nested-spawn session.</summary>
  /// <summary>Scripts the /api/v1/models catalog response. When unset, the endpoint
  ///     serves an empty data array.</summary>

  /// <summary>Delays EVERY response for a model by the given span — how a test stalls
  ///     an agent mid-provider-call so the session sits inside a turn while steering
  ///     arrives. Applied before the scripted body is served.</summary>
  public MockOpenRouterServer DelayResponsesForModel(string model, TimeSpan delay)
  {
    ArgumentNullException.ThrowIfNull(model);
    lock (_gate)
    {
      _modelDelays[model] = delay;
    }
    return this;
  }
  public MockOpenRouterServer ReturnsCatalog(string catalogJson)
  {
    ArgumentNullException.ThrowIfNull(catalogJson);
    lock (_gate)
    {
      _catalogResponse = catalogJson;
    }
    return this;
  }

  /// <summary>Scripts one HTTP STATUS for the next request to <paramref name="model"/>, in
  ///     order, so a test can make a model refuse (429, 401, 503) and then answer.
  ///     <para>A status of 200 falls through to the ordinary scripted body, so a queue can mix
  ///     failures and successes for one model.</para></summary>
  public MockOpenRouterServer ReturnsStatusForModel(string model, params int[] statusCodes)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(model);
    ArgumentNullException.ThrowIfNull(statusCodes);
    lock (_gate)
    {
      if (!_modelStatuses.TryGetValue(model, out Queue<int>? queue))
      {
        queue = _modelStatuses[model] = new Queue<int>();
      }

      foreach (int status in statusCodes)
      {
        queue.Enqueue(status);
      }
    }

    return this;
  }

  /// <summary>Scripts one HTTP STATUS for the next request whatever its model.</summary>
  public MockOpenRouterServer ReturnsStatus(params int[] statusCodes)
  {
    ArgumentNullException.ThrowIfNull(statusCodes);
    lock (_gate)
    {
      foreach (int status in statusCodes)
      {
        _anyStatuses.Enqueue(status);
      }
    }

    return this;
  }

  public MockOpenRouterServer ReturnsForModel(string model, params string[] responseJsons)
  {
    ArgumentNullException.ThrowIfNull(responseJsons);
    if (string.IsNullOrWhiteSpace(model))
    {
      throw new ArgumentException("model is required.", nameof(model));
    }

    lock (_gate)
    {
      if (!_modelScripts.TryGetValue(model, out Queue<string>? queue))
      {
        queue = _modelScripts[model] = new Queue<string>();
      }

      foreach (string response in responseJsons)
      {
        queue.Enqueue(response);
      }
    }

    return this;
  }

  /// <summary>Scripts one turn for EVERY request whose body contains <paramref name="marker"/>,
  ///     consumed in the order scripted.
  ///     <para>WHY THIS EXISTS BESIDE THE MODEL QUEUE: two sessions on one model draw from one
  ///     queue in arrival order, so a script written for one of them is served to whichever
  ///     asked first. A marker the session's own prompt carries - its step position, say -
  ///     answers each session with its own script whatever the order.</para></summary>
  /// <param name="marker">Text the request body must contain.</param>
  /// <param name="responseJson">The response body.</param>
  public MockOpenRouterServer ReturnsForRequestContaining(string marker, string responseJson)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(marker);
    ArgumentNullException.ThrowIfNull(responseJson);
    lock (_gate)
    {
      (string Marker, Queue<string> Queue) rule = _contentScripts
          .FirstOrDefault(candidate => string.Equals(candidate.Marker, marker, StringComparison.Ordinal));
      if (rule.Queue is null)
      {
        rule = (marker, new Queue<string>());
        _contentScripts.Add(rule);
      }

      rule.Queue.Enqueue(responseJson);
    }

    return this;
  }

  /// <summary>Extracts the top-level "model" field from a responses request body,
  ///     or null when the body is not an object or carries no string model.</summary>
  public static string? TryGetRequestModel(string requestBody)
  {
    try
    {
      using JsonDocument doc = JsonDocument.Parse(requestBody);
      return doc.RootElement.ValueKind == JsonValueKind.Object
          && doc.RootElement.TryGetProperty("model", out JsonElement model)
          && model.ValueKind == JsonValueKind.String
          ? model.GetString()
          : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  /// <summary>Placeholder replaced with the most recently observed child-agent id before a
  ///     scripted response is served: child ids are runtime Guids no static script can
  ///     predict, so scripts reference them only through this placeholder.</summary>
  public const string AgentIdPlaceholder = "{{child_id}}";

  /// <summary>Agent-id annotation inside a tool result. The async contract renders
  ///     'id=&lt;guid&gt; status=…' lines (spawn/status results); the legacy '[agent] '
  ///     gutter prefix is accepted so canned bodies in either shape substitute.</summary>
  [GeneratedRegex(@"(?:\[agent\]\s+)?id=([0-9a-fA-F-]{36})")]
  private static partial Regex AgentIdAnnotationRegex();

  /// <summary>Extracts the guid from the MOST RECENT function_call_output input item whose
  ///     output carries an agent-id annotation, or null when no tool result matches. The
  ///     output is either a flat string or an input-part array (input_text parts carry the
  ///     text when the result rode images); the request body is decoded first — raw JSON
  ///     escapes quotes and would corrupt the match.</summary>
  public static Guid? TryGetMostRecentAgentId(string requestBody)
  {
    try
    {
      using JsonDocument doc = JsonDocument.Parse(requestBody);
      if (doc.RootElement.ValueKind is not JsonValueKind.Object
          || !doc.RootElement.TryGetProperty("input", out JsonElement input)
          || input.ValueKind is not JsonValueKind.Array)
      {
        return null;
      }

      Guid? last = null;
      foreach (JsonElement item in input.EnumerateArray())
      {
        if (!IsToolOutputItem(item, out JsonElement output))
        {
          continue;
        }

        foreach (string text in OutputTexts(output))
        {
          Match match = AgentIdAnnotationRegex().Match(text);
          if (match.Success)
          {
            last = Guid.Parse(match.Groups[1].Value);
          }
        }
      }
      return last;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  private static bool IsToolOutputItem(JsonElement item, out JsonElement output)
  {
    output = default;
    return item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty("type", out JsonElement type)
        && type.ValueKind == JsonValueKind.String
        && type.GetString() == "function_call_output"
        && item.TryGetProperty("output", out output);
  }

  /// <summary>The decoded text fragments of one function_call_output's output value:
  ///     the value itself when it is a string, each input_text part's text when it is
  ///     an input-part array.</summary>
  private static List<string> OutputTexts(JsonElement output)
  {
    if (output.ValueKind == JsonValueKind.String)
    {
      return [output.GetString() ?? ""];
    }

    if (output.ValueKind != JsonValueKind.Array)
    {
      return [];
    }

    List<string> texts = [];
    foreach (JsonElement part in output.EnumerateArray())
    {
      if (part.ValueKind == JsonValueKind.Object
          && part.TryGetProperty("type", out JsonElement type)
          && type.ValueKind == JsonValueKind.String
          && type.GetString() == "input_text"
          && part.TryGetProperty("text", out JsonElement text)
          && text.ValueKind == JsonValueKind.String)
      {
        texts.Add(text.GetString()!);
      }
    }

    return texts;
  }

  /// <summary>Picks the next scripted response for a responses request — the first matching
  ///     CONTENT rule, then the request model's queue, then the default script, then the
  ///     pineapple fallback — and applies {{child_id}} substitution before the body is served.
  ///     <para>A CONTENT RULE IS ADDRESSED BY WHAT THE REQUEST SAYS, not by which model asked:
  ///     two sessions on one model draw from one queue in arrival order, so a script written
  ///     for one of them is served to whichever asked first. A rule keyed on a fact the
  ///     session's own prompt carries answers each session with its own script whatever the
  ///     order.</para></summary>
  /// <summary>The next scripted HTTP status for this request, or null when none is
  ///     scripted. A model's own queue is consulted first, so a test can refuse one model
  ///     while another answers.</summary>
  private int? NextScriptedStatus(string requestBody)
  {
    string? model = TryGetRequestModel(requestBody);
    lock (_gate)
    {
      int? forModel = DequeueModelStatus(model);
      return forModel ?? DequeueAnyStatus();
    }
  }

  /// <summary>This model's own scripted status, or null when it has none left.</summary>
  private int? DequeueModelStatus(string? model) =>
      model is not null
      && _modelStatuses.TryGetValue(model, out Queue<int>? scripted)
      && scripted.Count > 0
          ? scripted.Dequeue()
          : null;

  /// <summary>The next status scripted for any model, or null when none is left.</summary>
  private int? DequeueAnyStatus() => _anyStatuses.Count > 0 ? _anyStatuses.Dequeue() : null;

  private string NextScriptedBody(string requestBody)
  {
    string? model = TryGetRequestModel(requestBody);
    string body;
    lock (_gate)
    {
      body = MatchingContentScript(requestBody) ?? (model is not null
          && _modelScripts.TryGetValue(model, out Queue<string>? scripted)
          && scripted.Count > 0
          ? scripted.Dequeue()
          : NextDefaultScriptedBody());
    }

    return SubstituteAgentId(body, requestBody);
  }

  /// <summary>The first content rule whose marker the request body carries, or null. A rule
  ///     whose queue is spent no longer matches, so a later request falls through to the
  ///     ordinary selection instead of being served an answer twice.</summary>
  /// <param name="requestBody">The request as the server received it.</param>
  private string? MatchingContentScript(string requestBody)
  {
    foreach ((string marker, Queue<string> queue) in _contentScripts)
    {
      if (queue.Count > 0 && requestBody.Contains(marker, StringComparison.Ordinal))
      {
        return queue.Dequeue();
      }
    }

    return null;
  }

  private string NextDefaultScriptedBody()
  {
    return _scriptedResponses.Count > 0
        ? _scriptedResponses.Dequeue()
        : /*lang=json,strict*/ """{"output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"pineapple"}]}],"status":"completed"}""";
  }

  /// <summary>Replaces every {{child_id}} occurrence in a scripted response with the most
  ///     recent agent id observed in the request's tool results. A script demanding
  ///     substitution with no observed id is a broken test script: refused loudly as a 500,
  ///     never served as-is where the failure would surface far from its cause.</summary>
  private static string SubstituteAgentId(string scriptedBody, string requestBody)
  {
    return !scriptedBody.Contains(AgentIdPlaceholder, StringComparison.Ordinal)
        ? scriptedBody
        : Substitute(scriptedBody, requestBody);
  }

  private static string Substitute(string scriptedBody, string requestBody)
  {
    return TryGetMostRecentAgentId(requestBody) is { } agentId
        ? scriptedBody.Replace(AgentIdPlaceholder, agentId.ToString("D"), StringComparison.Ordinal)
        : throw new InvalidOperationException(
            $"Scripted response contains '{AgentIdPlaceholder}' but no tool result " +
            "in the request carries an agent id ('id=<guid>').");
  }

  private async Task LoopAsync()
  {
    while (!_cts.IsCancellationRequested)
    {
      HttpListenerContext ctx;
      try
      {
        ctx = await _listener.GetContextAsync().ConfigureAwait(false);
      }
      catch (HttpListenerException)
      {
        break;
      }
      catch (ObjectDisposedException)
      {
        break;
      }

      // CONCURRENT dispatch: each request is served on its own task — a delayed
      // in-flight response must never block the loop from receiving and serving the
      // next request. The steer-during-wait E2E depends on the parent's wait request
      // being served while the child's delayed response is still pending; the
      // sequential loop made the child's delay also delay the parent's requests,
      // racing the wait's subscribe against the child's settlement (the E2E flake).
      _ = Task.Run(() => DispatchAsync(ctx), _cts.Token);
    }
  }

  /// <summary>Dispatches one request to its handler and closes the response. Fire-and-
  ///     forget over the loop: the loop only accepts connections.</summary>
  private async Task DispatchAsync(HttpListenerContext ctx)
  {
    try
    {
      if (ctx.Request.Url!.AbsolutePath == "/api/v1/models")
      {
        await ServeCatalogAsync(ctx).ConfigureAwait(false);
      }
      else if (ctx.Request.Url.AbsolutePath.EndsWith("/endpoints", StringComparison.Ordinal) && EndpointsResponse is { } endpoints)
      {
        ctx.Response.ContentType = "application/json";
        byte[] bytes = Encoding.UTF8.GetBytes(endpoints);
        await ctx.Response.OutputStream.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
      }
      else if (ctx.Request.Url.AbsolutePath == _responsesPath)
      {
        await ServeResponsesAsync(ctx).ConfigureAwait(false);
      }
      else
      {
        ctx.Response.StatusCode = 404;
      }
    }
#pragma warning disable CA1031 // Mock server: a handler fault must not kill the loop; the response closes so the client sees an error.
    catch (Exception)
#pragma warning restore CA1031
    {
      try
      {
        ctx.Response.StatusCode = 500;
      }
#pragma warning disable CA1031 // best-effort close
      catch (Exception)
#pragma warning restore CA1031
      {
        // connection already gone
      }
    }
    finally
    {
      ctx.Response.Close();
    }
  }

  /// <summary>Serves the models-catalog endpoint: signals the catalog request, waits on
  ///     the optional gate, then writes the scripted (or empty) catalog body.</summary>
  private async Task ServeCatalogAsync(HttpListenerContext ctx)
  {
    _ = CatalogRequested.TrySetResult();
    if (CatalogGate is { } gate)
    {
      await gate.WaitAsync(_cts.Token).ConfigureAwait(false);
    }

    string body;
    lock (_gate)
    {
      body = _catalogResponse ?? /*lang=json,strict*/ """{"data":[]}""";
    }
    byte[] bytes = Encoding.UTF8.GetBytes(body);
    ctx.Response.StatusCode = CatalogStatusCode;
    ctx.Response.ContentType = "application/json";
    ctx.Response.ContentLength64 = bytes.Length;
    await ctx.Response.OutputStream.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
  }

  /// <summary>Serves one responses request: records the body, applies the per-model delay,
  ///     then writes the scripted body as SSE or JSON. A broken script (placeholder with no
  ///     observed child id) is refused as a 500 carrying the reason.</summary>
  private async Task ServeResponsesAsync(HttpListenerContext ctx)
  {
    using StreamReader reader = new(ctx.Request.InputStream);
    string requestBody = await reader.ReadToEndAsync(_cts.Token).ConfigureAwait(false);
    lock (_gate)
    {
      LastChatRequestBody = requestBody;
      _requestBodies.Add(requestBody);
      _responsesRequestPaths.Add(ctx.Request.Url!.AbsolutePath);
    }

    try
    {
      await ApplyModelDelayAsync(requestBody).ConfigureAwait(false);
      if (NextScriptedStatus(requestBody) is { } scriptedStatus and not 200)
      {
        ctx.Response.StatusCode = scriptedStatus;
        ctx.Response.ContentType = "application/json";
        byte[] error = Encoding.UTF8.GetBytes(
            "{\"error\":{\"message\":\"scripted " + scriptedStatus + "\"}}");
        await ctx.Response.OutputStream.WriteAsync(error, _cts.Token).ConfigureAwait(false);
        return;
      }

      string scriptedBody = NextScriptedBody(requestBody);
      ctx.Response.StatusCode = 200;
      await WriteScriptedBodyAsync(ctx, requestBody, scriptedBody).ConfigureAwait(false);
    }
    catch (InvalidOperationException ex)
    {
      byte[] bytes = Encoding.UTF8.GetBytes(ex.Message);
      ctx.Response.StatusCode = 500;
      ctx.Response.ContentType = "text/plain";
      await ctx.Response.OutputStream.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
    }
  }

  private async Task ApplyModelDelayAsync(string requestBody)
  {
    TimeSpan? delay = null;
    lock (_gate)
    {
      if (TryGetRequestModel(requestBody) is { } requestModel
          && _modelDelays.TryGetValue(requestModel, out TimeSpan configured))
      {
        delay = configured;
      }
    }

    if (delay is { } span)
    {
      await Task.Delay(span, _cts.Token).ConfigureAwait(false);
    }
  }

  /// <summary>Writes the scripted body in the shape the request asked for: SSE when the
  ///     request set stream=true (exercising real client-side chunk assembly), else JSON.</summary>
  private async Task WriteScriptedBodyAsync(HttpListenerContext ctx, string requestBody, string scriptedBody)
  {
    if (RequestWantsStream(requestBody))
    {
      ctx.Response.ContentType = "text/event-stream";
      byte[] bytes = Encoding.UTF8.GetBytes(ToSse(scriptedBody));
      await ctx.Response.OutputStream.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
      return;
    }

    ctx.Response.ContentType = "application/json";
    byte[] jsonBytes = Encoding.UTF8.GetBytes(scriptedBody);
    await ctx.Response.OutputStream.WriteAsync(jsonBytes, _cts.Token).ConfigureAwait(false);
  }

  private static bool RequestWantsStream(string requestBody)
  {
    try
    {
      using JsonDocument doc = JsonDocument.Parse(requestBody);
      return doc.RootElement.ValueKind == JsonValueKind.Object
          && doc.RootElement.TryGetProperty("stream", out JsonElement stream)
          && stream.ValueKind == JsonValueKind.True;
    }
    catch (JsonException)
    {
      return false;
    }
  }

  /// <summary>Converts a canned non-streaming responses body into the equivalent SSE event
  ///     stream: response.created, message text split across two output_text.delta chunks
  ///     (proving client-side chunk assembly), each function_call item announced by an
  ///     output_item.added event with its arguments served whole in an arguments.delta
  ///     (plus the authoritative .done), terminated by a response.completed event carrying
  ///     the full response (usage and status ride it) and [DONE].</summary>
  private static string ToSse(string responseBody)
  {
    using JsonDocument doc = JsonDocument.Parse(responseBody);
    StringBuilder sse = new();
    _ = sse.Append("""data: {"type":"response.created"}""").Append("\n\n");
    if (doc.RootElement.TryGetProperty("output", out JsonElement output)
        && output.ValueKind == JsonValueKind.Array)
    {
      int outputIndex = 0;
      foreach (JsonElement item in output.EnumerateArray())
      {
        EmitItem(sse, outputIndex, item);
        outputIndex++;
      }
    }

    // The terminal response.completed event carries the whole canned body: usage
    // and status ride it exactly as the live endpoint frames them.
    Chunk(sse, new { type = "response.completed", response = JsonSerializer.Deserialize<JsonElement>(responseBody) });
    _ = sse.Append("data: [DONE]\n\n");
    return sse.ToString();
  }

  /// <summary>Emits one output item: a message's text parts as deltas, or a
  ///     function_call as its added/arguments frames. Other item types emit nothing.</summary>
  private static void EmitItem(StringBuilder sse, int outputIndex, JsonElement item)
  {
    string type = item.TryGetProperty("type", out JsonElement t) && t.ValueKind == JsonValueKind.String
        ? t.GetString()! : "";
    if (type == "message")
    {
      EmitMessageText(sse, item);
    }
    else if (type == "function_call")
    {
      EmitFunctionCall(sse, outputIndex, item);
    }
    else if (type == "reasoning")
    {
      EmitReasoningDeltas(sse, ReasoningTextOf(item));
    }
  }

  /// <summary>One reasoning item's trace text: its reasoning_text parts, or its summary_text
  ///     parts when the item carries no raw trace.</summary>
  private static string ReasoningTextOf(JsonElement item)
  {
    string text = PartsText(item, "content", "reasoning_text");
    return text.Length > 0 ? text : PartsText(item, "summary", "summary_text");
  }

  private static string PartsText(JsonElement item, string member, string partType)
  {
    if (!item.TryGetProperty(member, out JsonElement parts) || parts.ValueKind != JsonValueKind.Array)
    {
      return string.Empty;
    }

    StringBuilder text = new();
    foreach (JsonElement part in parts.EnumerateArray())
    {
      if (part.ValueKind == JsonValueKind.Object
          && part.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
          && type.GetString() == partType
          && part.TryGetProperty("text", out JsonElement value) && value.ValueKind == JsonValueKind.String)
      {
        _ = text.Append(value.GetString());
      }
    }

    return text.ToString();
  }

  /// <summary>The trace text as reasoning_text.delta frames, the shape a live model streams.
  ///     </summary>
  private static void EmitReasoningDeltas(StringBuilder sse, string text)
  {
    const int DeltaSize = 400;
    for (int i = 0; i < text.Length; i += DeltaSize)
    {
      Chunk(sse, new
      {
        type = "response.reasoning_text.delta",
        delta = text[i..Math.Min(i + DeltaSize, text.Length)],
      });
    }
  }

  private static void EmitMessageText(StringBuilder sse, JsonElement item)
  {
    if (!item.TryGetProperty("content", out JsonElement content) || content.ValueKind != JsonValueKind.Array)
    {
      return;
    }

    foreach (JsonElement part in content.EnumerateArray())
    {
      if (IsOutputTextPart(part))
      {
        EmitTextDeltas(sse, part.GetProperty("text").GetString() ?? "");
      }
    }
  }

  private static bool IsOutputTextPart(JsonElement part)
      => part.ValueKind == JsonValueKind.Object
          && part.TryGetProperty("type", out JsonElement partType)
          && partType.ValueKind == JsonValueKind.String
          && partType.GetString() == "output_text"
          && part.TryGetProperty("text", out JsonElement text)
          && text.ValueKind == JsonValueKind.String;

  /// <summary>One message text split across two output_text.delta frames.</summary>
  private static void EmitTextDeltas(StringBuilder sse, string text)
  {
    int cut = text.Length / 2;
    if (cut > 0)
    {
      Chunk(sse, new { type = "response.output_text.delta", delta = text[..cut] });
    }

    if (text.Length - cut > 0)
    {
      Chunk(sse, new { type = "response.output_text.delta", delta = text[cut..] });
    }
  }

  /// <summary>One function_call item: the output_item.added event carries the complete
  ///     call_id and name, the arguments ride the delta (and the authoritative done)
  ///     events — all keyed by the item's output_index, as the stream core requires.</summary>
  private static void EmitFunctionCall(StringBuilder sse, int outputIndex, JsonElement item)
  {
    string callId = item.TryGetProperty("call_id", out JsonElement id) && id.ValueKind == JsonValueKind.String
        ? id.GetString() ?? "" : "";
    string name = item.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String
        ? n.GetString() ?? "" : "";
    string arguments = item.TryGetProperty("arguments", out JsonElement args) && args.ValueKind == JsonValueKind.String
        ? args.GetString() ?? "" : "";
    Chunk(sse, new
    {
      type = "response.output_item.added",
      output_index = outputIndex,
      item = new { type = "function_call", call_id = callId, name },
    });
    if (arguments.Length > 0)
    {
      Chunk(sse, new { type = "response.function_call_arguments.delta", output_index = outputIndex, delta = arguments });
      Chunk(sse, new { type = "response.function_call_arguments.done", output_index = outputIndex, arguments });
    }
  }

  private static void Chunk(StringBuilder sse, object payload) =>
      sse.Append("data: ").Append(JsonSerializer.Serialize(payload)).Append("\n\n");

  private static int GetFreePort()
  {
    using TcpListener listener = new(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
  }

  /// <summary>Binds the HTTP listener, retrying on a stolen port: the TcpListener probe
  ///     above closes before HttpListener binds, and a concurrently starting mock can
  ///     win that port under a parallel run. Each retry re-probes a fresh port.</summary>
  private void StartListenerOnFreePort(string prefix)
  {
    const int maxAttempts = 5;
    for (int attempt = 1; attempt <= maxAttempts; attempt++)
    {
      int port = GetFreePort();
      _port = port;
      _listener.Prefixes.Clear();
      _listener.Prefixes.Add(prefix + port + "/");
      try
      {
        _listener.Start();
        return;
      }
      catch (HttpListenerException) when (attempt < maxAttempts)
      {
        // the port was stolen between probe and bind - probe a fresh one
      }
    }

    throw new InvalidOperationException("could not bind the mock provider listener; all port attempts collided.");
  }

  public void Dispose()
  {
    _cts.Cancel();
    _cts.Dispose();
    _listener.Stop();
    _listener.Close();
  }
}
