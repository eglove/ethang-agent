using System.Text.Json;
using System.Threading.Channels;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Transport.ACL;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Api;

/// <summary>One turn streamed to a client as server-sent events.
///     <para>EVERY FRAME IS ONE JSON OBJECT ON ONE LINE. The host's payloads are text that may
///     contain newlines (a delta is arbitrary model output), and SSE framing breaks on a raw
///     newline inside a <c>data:</c> field - so the payload is JSON-escaped and the frame stays
///     one line whatever the model said.</para>
///     <para>A DISCONNECT DOES NOT STOP THE TURN. The client's connection is not the work: the
///     turn is persisted as it runs, so a refresh or a closed tab loses the stream and not the
///     answer, and the client can read it back from the session's history. Stopping work is an
///     explicit act - <c>POST /v1/sessions/{id}/interrupt</c>.</para></summary>
internal static class ApiMessageStream
{
  /// <summary>The idle window a turn is given before the host is considered unaddressable.
  ///     The host heartbeats inside it, so the window measures liveness rather than busyness.
  ///     </summary>
  private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);

  /// <summary>The wire's own casing: the host serializes its payloads the same way.</summary>
  private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

  /// <summary>Sends one turn and streams its events until it settles.</summary>
  /// <param name="http">The response to stream onto.</param>
  /// <param name="session">The session to run the turn on.</param>
  /// <param name="text">The user's message.</param>
  /// <param name="registry">The registry a model-requested sibling session is opened in.</param>
  /// <param name="ct">The caller's stop, used for writes only.</param>
  internal static async Task StreamAsync(HttpContext http, ApiSession session, string text,
      ApiSessionRegistry registry, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(http);
    ArgumentNullException.ThrowIfNull(session);
    ArgumentNullException.ThrowIfNull(text);
    ArgumentNullException.ThrowIfNull(registry);

    IRootTurnChannel channel = session.Session.Services.GetRequiredService<IRootTurnChannel>();

    http.Response.StatusCode = StatusCodes.Status200OK;
    http.Response.ContentType = "text/event-stream";
    http.Response.Headers.CacheControl = "no-cache";
    // Proxies and browsers both buffer an event stream that does not say otherwise.
    http.Response.Headers["X-Accel-Buffering"] = "no";
    await http.Response.Body.FlushAsync(ct).ConfigureAwait(false);

    // The host raises its events on its own pump thread, so the frames are queued and one
    // writer drains them: two concurrent writes to one response interleave and corrupt the
    // framing.
    Channel<SseFrame> frames = Channel.CreateUnbounded<SseFrame>(
        new UnboundedChannelOptions { SingleReader = true });

    using CancellationTokenSource writing = CancellationTokenSource.CreateLinkedTokenSource(ct);
    Task writer = WriteFramesAsync(http, frames.Reader, writing.Token);

    string turnId = Guid.NewGuid().ToString("N");
    RootTurnRequest turn = new(turnId, text, [])
    {
      // The model choice lives with the session and the agent lives in its host, so the
      // carrier travels or the host serves whatever its own preference happens to hold.
      ModelPreferences = session.Session.Preferences is { } preferences
          ? SessionModelPreferencesJson.Serialize(preferences)
          : null,
      UserMessageId = Guid.NewGuid().ToString("N"),
      IdleTimeout = IdleTimeout,
      PlanMode = session.Session.Services.GetService(typeof(PlanModeState)) is PlanModeState planMode
          ? planMode.Enabled
          : null,
    };

    session.LiveTurnId = turnId;
    Result<string> settled;
    // THE TURN IS NOT BOUND TO THE REQUEST. Cancelling it with the connection would make a
    // refresh destroy work the harness had already started and persisted.
    try
    {
      settled = await channel
          .SendRootTurnAsync(turn, evt => OnHostEvent(evt, frames, session, registry),
              CancellationToken.None)
          .ConfigureAwait(false);
    }
    finally
    {
      session.LiveTurnId = null;
    }

    _ = frames.Writer.TryComplete();
    await writer.ConfigureAwait(false);

    await EmitAsync(http, settled.IsSuccess
        ? new SseFrame("settled", settled.Value)
        : new SseFrame("error", JsonSerializer.Serialize(
            new ErrorResponse(settled.Error.Code, settled.Error.Message))), ct).ConfigureAwait(false);
  }

  /// <summary>Queues one host event for the stream, and answers a model's request to start a
  ///     SIBLING session.
  ///     <para>A SESSION REQUEST IS NOT OPTIONAL. When the model calls <c>agent.launch</c> the
  ///     host emits <c>session-request</c> and waits for an answer; a frontend that only
  ///     forwarded it to a client would leave the model's launch hanging forever. The server
  ///     opens the sibling itself, in the same workspace, and answers on the same channel.
  ///     </para></summary>
  private static void OnHostEvent(RootTurnEvent evt, Channel<SseFrame> frames, ApiSession session,
      ApiSessionRegistry registry)
  {
    ArgumentNullException.ThrowIfNull(evt);

    if (string.Equals(evt.Kind, "session-request", StringComparison.Ordinal))
    {
      _ = AnswerSessionRequestAsync(evt.Payload, session, registry);
    }

    if (string.Equals(evt.Kind, "plan-mode", StringComparison.Ordinal)
        && RootTurnPlanModePayload.Parse(evt.Payload) is { } planMode
        && session.Session.Services.GetService(typeof(PlanModeState)) is PlanModeState state)
    {
      state.Load(planMode.Enabled);
    }

    _ = frames.Writer.TryWrite(new SseFrame(evt.Kind, evt.Payload));
  }

  /// <summary>The model choice a session-request carried, or null when it carried none.
  ///     </summary>
  private static Result<ModelChoice?> ParseChoice(string? json)
      => string.IsNullOrWhiteSpace(json)
          ? Result.Success<ModelChoice?>(null)
          : ModelChoiceJson.Parse(json).Map(choice => (ModelChoice?)choice);

  /// <summary>Opens the session a model asked for and reports its id back to the host.</summary>
  private static async Task AnswerSessionRequestAsync(string payload, ApiSession session,
      ApiSessionRegistry registry)
  {
    IRootTurnChannel channel = session.Session.Services.GetRequiredService<IRootTurnChannel>();

    // Named decision (CA1031): this runs off the event pump, where a fault has nobody to
    // surface to - and the model's launch must still be answered, with the failure named.
#pragma warning disable CA1031 // the request answer is a background boundary
    try
    {
      SessionRequestPayload? request = JsonSerializer.Deserialize<SessionRequestPayload>(payload,
          JsonOptions);
      if (request is null)
      {
        return;
      }

      Result<ModelChoice?> named = ParseChoice(request.Choice);
      if (!named.IsSuccess)
      {
        channel.SendSessionResponse(request.RequestId, null, named.Error.Code,
            named.Error.Message);
        return;
      }

      // The sibling inherits the requesting session's current choice, with the launch's own
      // named choice applied over it.
      ModelChoice current = session.Session.Preferences is { } preferences
          ? ModelChoice.From(preferences)
          : ModelChoice.For(session.Session.ModelId);
      ModelChoice resolved = named.Value?.Over(current) ?? current;
      Result<ApiSession> opened = await registry
          .OpenAsync(session.WorkspaceRoot, resolved, provider: null, CancellationToken.None)
          .ConfigureAwait(false);

      channel.SendSessionResponse(request.RequestId,
          opened.IsSuccess ? opened.Value.Id.ToString() : null,
          opened.IsSuccess ? null : opened.Error.Code,
          opened.IsSuccess ? null : opened.Error.Message);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      _ = ex;
    }
#pragma warning restore CA1031
  }
  /// <summary>Drains queued frames onto the response until the channel completes. A write that
  ///     fails means the client is gone; the turn keeps running and the frames stop.
  ///     </summary>
  private static async Task WriteFramesAsync(HttpContext http, ChannelReader<SseFrame> reader,
      CancellationToken ct)
  {
    try
    {
      await foreach (SseFrame frame in reader.ReadAllAsync(ct).ConfigureAwait(false))
      {
        await EmitAsync(http, frame, ct).ConfigureAwait(false);
      }
    }
    // Named decision (CA1031): the client's connection is the one thing this writer cannot
    // control, and losing it is an ordinary outcome rather than a fault in the turn.
#pragma warning disable CA1031 // the stream writer is a connection boundary
    catch (Exception)
#pragma warning restore CA1031
    {
      // The client is gone: nothing left to write to, and the turn is not this method's to stop.
    }
  }

  /// <summary>Writes one frame: a single JSON object on one line, then the blank line that ends
  ///     the event.</summary>
  private static async Task EmitAsync(HttpContext http, SseFrame frame, CancellationToken ct)
  {
    string line = JsonSerializer.Serialize(frame, JsonOptions);
    await http.Response.WriteAsync("data: " + line + "\n\n", ct).ConfigureAwait(false);
    await http.Response.Body.FlushAsync(ct).ConfigureAwait(false);
  }
}

/// <summary>One event on the stream: the host's own kind, and its payload verbatim.</summary>
/// <param name="Kind">The event kind - the host's wire vocabulary, or <c>settled</c> /
///     <c>error</c> for the turn's own outcome.</param>
/// <param name="Payload">The payload: model text for <c>delta</c>, JSON for <c>tool</c> and
///     <c>usage</c>, the answer for <c>settled</c>.</param>
internal sealed record SseFrame(string Kind, string Payload);
