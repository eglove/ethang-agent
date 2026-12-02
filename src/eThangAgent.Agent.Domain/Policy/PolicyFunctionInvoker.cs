using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The per-invocation policy every tool call in a turn passes through. Installed as
///     <c>FunctionInvokingChatClient.FunctionInvoker</c>, so it is the single place a call is
///     resolved, refused, budgeted, observed and reported.
///     <para>NOTHING HERE THROWS. A tool that throws, a name nothing holds, a name the grants
///     exclude and a turn cancelled mid-call each come back as the text the model reads, because
///     an exception escaping this boundary fails the whole turn instead of teaching the model
///     what went wrong.</para>
///     <para>THE TURN ENDS IN EXACTLY ONE PLACE: when the repeat guard declares a call the one
///     after its critical error, the handler sets <c>Terminate</c> and returns the stop line.
///     Every other outcome leaves the turn running.</para></summary>
public sealed class PolicyFunctionInvoker
{
  private readonly ToolRepeatGuard _guard;
  private readonly ToolInvocationPolicy _policy;
  private readonly TurnCallbacks? _callbacks;

  /// <summary>Builds the invoker for one turn. <paramref name="registry"/> is the surface the
  ///     turn dispatches through; <paramref name="grants"/> narrows it when the agent's contract
  ///     carries grants, and leaves it untouched when it carries none.</summary>
  public PolicyFunctionInvoker(
      ToolRepeatGuard guard,
      IToolRegistry registry,
      ToolGrantPolicy? grants,
      TurnCallbacks? callbacks)
  {
    ArgumentNullException.ThrowIfNull(guard);
    ArgumentNullException.ThrowIfNull(registry);
    _guard = guard;
    _policy = new ToolInvocationPolicy(registry, grants);
    _callbacks = callbacks;
    Handler = HandleAsync;
  }

  /// <summary>The delegate installed as <c>FunctionInvokingChatClient.FunctionInvoker</c>.
  ///     </summary>
  public Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> Handler { get; }

  /// <summary>One call: report it, resolve it, run it under its own budget, observe the repeat
  ///     guard, report the result, and return the value the model reads. A call that never runs
  ///     because the turn was cancelled returns <see cref="Agent.InterruptedToolResult"/> so every
  ///     requested call still has a matching result.</summary>
  private async ValueTask<object?> HandleAsync(FunctionInvocationContext context, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(context);
    string name = context.Function.Name;
    string arguments = ToolInvocationPolicy.SerializeArguments(context.Arguments);
    if (ct.IsCancellationRequested)
    {
      return Agent.InterruptedToolResult;
    }

    _callbacks?.OnToolCall?.Invoke(name, arguments, context.FunctionCallIndex + 1, context.FunctionCount);
    ToolResolution resolution = _policy.Resolve(name);
    if (resolution.Tool is not { } tool)
    {
      return Report(name, resolution.Refusal ?? ToolInvocationPolicy.UnknownTool(name), isError: true, result: null);
    }

    // The semantic identity is read BEFORE the call runs, because a tool that declares one (exec's
    // program body) keys the guard on it: envelope fields the model free-varies reset nothing.
    string identity = ToolInvocationPolicy.CallIdentity(tool, arguments);
    ToolResult result;
    try
    {
      result = await ExecuteAsync(name, arguments, tool, ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
      return Agent.InterruptedToolResult;
    }
#pragma warning disable CA1031 // A throwing tool fails the whole turn, so every failure becomes a result the model reads.
    catch (Exception ex)
#pragma warning restore CA1031
    {
      result = new ToolResult(ToolInvocationPolicy.Failure(ex), true);
    }

    if (ct.IsCancellationRequested)
    {
      return Agent.InterruptedToolResult;
    }

    result = ToolResultBudget.Apply(result);
    GuardOutcome outcome = _guard.Observe(name, identity, result.IsError, result.Content);
    if (outcome.NudgeLine is { } nudge)
    {
      InjectSystemLine(context, nudge);
    }

    if (outcome.EndTurn)
    {
      context.Terminate = true;
      InjectSystemLine(context, Agent.RepeatGuardStopLine);
      return Report(name, ToolInvocationPolicy.RepeatGuardStop, isError: true, result: null);
    }

    return Report(name, result.Content, result.IsError, result);
  }

  /// <summary>Runs the resolved tool under the budget its own arguments declare. A missing or
  ///     malformed budget is the tool's own refusal text, and the tool never runs.</summary>
  private static async Task<ToolResult> ExecuteAsync(
      string name, string arguments, ITool tool, CancellationToken ct)
  {
    Result<ToolCallEnvelope> envelope = ToolCallEnvelopeParser.Parse(name, arguments);
    return !envelope.IsSuccess
        ? new ToolResult("Error [" + envelope.Error.Code + "]: " + envelope.Error.Message, true)
        : await ToolExecution.RunAsync(
            name,
            envelope.Value.Timeout,
            token => tool.ExecuteAsync(new RawToolInput(name, arguments), token),
            ct).ConfigureAwait(false);
  }

  /// <summary>Reports the result to the turn's observers and returns the value the model reads:
  ///     the plain content string, or the content followed by one data part per attached image so
  ///     a picture survives the loop. The observer's rich argument carries a result only when the
  ///     tool declared a display title; the images ride the returned value either way.</summary>
  private object? Report(string name, string content, bool isError, ToolResult? result)
  {
    _callbacks?.OnToolResult?.Invoke(name, Summarize(content, isError), content, isError,
        result?.Title is null ? null : result);
    return result is { Images: { Count: > 0 } images } ? ContentOf(content, images) : content;
  }

  /// <summary>The result value carrying images: one text part, then one data part per image.
  ///     </summary>
  private static List<AIContent> ContentOf(string content, IReadOnlyList<ToolResultImage> images)
  {
    List<AIContent> contents = [new TextContent(content)];
    foreach (ToolResultImage image in images)
    {
      contents.Add(new DataContent(Convert.FromBase64String(image.Base64Data), image.MediaType));
    }

    return contents;
  }

  /// <summary>A failed result reports its first 77 characters plus an ellipsis; a success
  ///     reports "ok".</summary>
  private static string Summarize(string content, bool isError) =>
      isError ? Truncate(content) : "ok";

  /// <summary>The first 77 characters of a failed result, with an ellipsis when it was cut.
  ///     </summary>
  private static string Truncate(string content) =>
      content.Length > 80 ? content[..77] + "…" : content;

  /// <summary>Appends a loop-voice System line to the conversation the model is about to be sent,
  ///     so a nudge the guard raised reaches the model on its next call and the transcript records
  ///     what it was told.</summary>
  private void InjectSystemLine(FunctionInvocationContext context, string line)
  {
    context.Messages.Add(new ChatMessage(ChatRole.System, line));
    _callbacks?.OnSystemMessage?.Invoke(line);
  }
}
