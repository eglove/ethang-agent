using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain;

public partial class Agent
{
  /// <summary>The reply the runtime run ended on, written into the conversation before the run's
  ///     next model call reads it, and the two per-iteration observers that follow it.
  ///     <para>THE REPLY IS THE TURN'S RECORD EVEN WHEN IT CARRIES TOOL CALLS: an assistant message
  ///     with calls is what the tool results answer, so it is appended with its calls and the next
  ///     request carries the pairing. A reply with no calls and no text is written by the answer
  ///     policy instead, which owns the empty-answer budget.</para></summary>
  internal async Task RecordReplyAsync(ModelResponse response, TurnState state,
      TurnCallbacks? callbacks, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(response);
    _servingModelId = response.ServedModelId ?? Config.ModelId;
    ReportUsage(new ModelRequest([.. Conversation.Messages], _turnPrefix.Tools,
        JoinInstructions(_turnPrefix.SystemPrompt, state.ProviderInstructions), _sessionId),
        response, callbacks);
    // The usage counts are recorded BEFORE the iteration advances: the safe point is the moment the
    // response exists, so a crash later in the turn still leaves every completed iteration persisted
    // (issue #270). The record reads state.Iteration here; recording it after the increment would
    // number the row one ahead of the call it describes.
    await RecordUsageTelemetryAsync(response, state, callbacks).ConfigureAwait(false);
    state.Iteration++;
    state.ModelCalls++;
    state.ModelMs += response.DurationMs ?? 0;
    callbacks?.OnIterationEnd?.Invoke();
    await SurfaceServerToolCallsAsync(response, callbacks, ct).ConfigureAwait(false);
    if (response.ToolCalls.Count > 0)
    {
      Conversation.AddAssistantMessage(response.Content ?? "",
          [.. response.ToolCalls.Select(call => new ToolCall(call.Id, call.Name, RecordedArguments(call)))],
          reasoningJson: response.ReasoningItemJson);
    }

    state.LastResponse = response;
    // The complete reasoning is checked too: a provider that delivered its reasoning as one
    // body (no streamed fragments) still shows the repetition, and a reply carrying tool calls
    // continues the turn, so the nudge reaches the model on its next call.
    ReasoningLoopGuard? recurring = null;
    if (response.ToolCalls.Count > 0 && response.Reasoning is { Length: > 0 } reasoning)
    {
      recurring = Recurring(reasoning);
    }

    if (recurring is not null)
    {
      HandleReasoningLoop(state, callbacks, recurring);
    }
    else
    {
      // A reply whose reasoning did not recur is progress: the turn's nudge budget is fresh again.
      state.ReasoningLoopNudges = 0;
    }
  }

  /// <summary>The tripped guard for a complete reasoning text, or null when the text does not
  ///     carry the loop signature the stream guard watches for.</summary>
  private static ReasoningLoopGuard? Recurring(string reasoning)
  {
    ReasoningLoopGuard guard = new();
    return guard.Observe(reasoning) ? guard : null;
  }

  /// <summary>True when the turn has nothing left to do here: a launch the handoff asked for started
  ///     the successor, or a plan this session wrote has started and the harness runs it. Another
  ///     model call in either case is paid for nothing.</summary>
  internal static bool TurnMustEnd =>
      HandoffLedger.Current is { IsHandoffTurn: true, Launched: not null }
      || HandoffLedger.Current?.HandoverLine is not null;

  /// <summary>Drains the turn's steering inbox into the conversation at an iteration boundary, so
  ///     a message typed while the previous call ran reaches the model on this call.
  ///     <para>THE BOUNDARY IS THE SAFE POINT: the conversation holds a complete assistant message
  ///     and every call it made has its result, so the drained User message can never split a call
  ///     from the result that answers it.</para></summary>
  internal void DrainInboxForTurn(TurnState state)
  {
    ArgumentNullException.ThrowIfNull(state);
    if (state.Pump is { } pump && state.Inbox is { } inbox)
    {
      // THE PUMP DELIVERS AS WELL AS RECORDS: it appends the message to the conversation, which is
      // what the next request is built from, and enqueues it so the runtime's loop answers it. A
      // drain that only appended would leave the steer unread until a later turn.
      _ = pump.PumpAsync(inbox, CancellationToken.None);
      return;
    }

    _ = DrainInbox(state.Inbox);
  }

  /// <summary>The arguments a tool call records: a tool whose arguments may be written as a
  ///     literal template normalizes the body to canonical JSON, so history replay, the
  ///     transcript card, the repeat guard and the tool itself all read the same JSON.</summary>
  private string RecordedArguments(ToolCallRequest call) =>
      _tools.Peek(call.Name) is IToolCallArgumentsTemplate templated
          ? templated.NormalizeArguments(call.Arguments)
          : call.Arguments;
  /// <summary>Executes one resolved tool call under the serving model's ambient scope, so a tool
  ///     that attributes its work names the model that actually ran and no other flow sees it.
  ///     </summary>
  internal async Task<ToolResult> ExecuteToolAsync(string name, string arguments, ITool tool,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(tool);
    PublishProgress(AgentPhase.ToolExec, "tool:" + name);
    _heartbeat?.Beat(Id);
    string? previous = AmbientServingModel.Current;
    AmbientServingModel.Current = _servingModelId;
    try
    {
      return await tool.ExecuteAsync(new RawToolInput(name, arguments), ct).ConfigureAwait(false);
    }
    finally
    {
      AmbientServingModel.Current = previous;
    }
  }

  /// <summary>Feeds the repeat guard one completed call and returns its verdict.</summary>
  internal GuardOutcome ObserveCall(string name, string identity, ToolResult result)
  {
    ArgumentNullException.ThrowIfNull(result);
    return _repeatGuard.Observe(name, identity, result.IsError, result.Content);
  }

  /// <summary>Writes one call's result into the conversation, so the next model call carries it,
  ///     and beats the turn's liveness surfaces: a tool that ran is loop progress.
  ///     <para>THE RESULT'S IMAGES RIDE THE MESSAGE PARTS, which is what makes a screenshot or a
  ///     rendered page reach the model on its next call rather than only the tool's text.</para>
  ///     </summary>
  internal void RecordToolResult(string callId, ToolResult result)
  {
    ArgumentNullException.ThrowIfNull(result);
    Conversation.AddToolResult(callId, result.Content, ToParts(result.Images));
    _ = Conversation.TrimEarlierDuplicateToolResult(result.Content);
    ObserveShrinkSentinel(result);
    _heartbeat?.Beat(Id);
    PublishProgress(AgentPhase.Draining, "tool-result");
  }

  /// <summary>Converts a tool result's images into conversation message parts; null or empty stays
  ///     null so a text-only result keeps the legacy message shape.</summary>
  private static IReadOnlyList<MessagePart>? ToParts(IReadOnlyList<ToolResultImage>? images)
      => images is { Count: > 0 }
          ? [.. images.Select(image => new MessagePart.ImagePart(image.MediaType, image.Base64Data))]
          : null;

  /// <summary>A refused call's result, written into the conversation so the model reads the
  ///     refusal on its next call.</summary>
  internal void RecordRefusal(string callId, string refusal)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(refusal);
    Conversation.AddToolResult(callId, refusal);
  }

  /// <summary>A call the turn never ran, answered with the synthetic interrupted result so the
  ///     conversation keeps one result per call and no later request carries a dangling call.
  ///     </summary>
  internal void RecordInterruptedCall(string callId)
      => Conversation.AddToolResult(callId, InterruptedToolResult);

  /// <summary>The repeat guard's stop: the conversation ends on WHY the turn stopped, never on a
  ///     bare tool result.</summary>
  internal void RecordRepeatGuardStop(TurnCallbacks? callbacks)
      => InjectSystemLine(RepeatGuardStopLine, callbacks);

  /// <summary>The arguments the model sent for one call, VERBATIM, or null when the conversation
  ///     holds no call with that id.
  ///     <para>THE CONVERSATION IS THE AUTHORITY ON WHAT WAS ASKED. The runtime hands the invoker a
  ///     parsed argument dictionary, and a body that is not JSON (a malformed tool call, an exec
  ///     program the model wrote as plain text) does not survive that round trip. Reading the
  ///     recorded call keeps every tool's input byte-identical to what the model produced, which is
  ///     what a program body's exactness depends on.</para></summary>
  internal string? ArgumentsForCall(string callId)
  {
    foreach (Message message in Conversation.Messages)
    {
      if (message.ToolCalls?.FirstOrDefault(call => string.Equals(call.Id, callId, StringComparison.Ordinal))
          is { } call)
      {
        return call.Arguments;
      }
    }

    return null;
  }
}
