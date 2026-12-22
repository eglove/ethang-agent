using eThangAgent.ToolDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The per-invocation policy of ONE turn, installed as the runtime's function invoker:
///     every tool call the turn makes passes through it, and it is the single place a call is
///     resolved, refused, budgeted, observed and reported.
///     <para>NOTHING HERE THROWS. A tool that throws, a name nothing holds, a name the grants
///     exclude and a turn cancelled mid-call each come back as the text the model reads, because
///     an exception escaping this boundary fails the whole turn instead of teaching the model
///     what went wrong.</para>
///     <para>THE TURN ENDS IN EXACTLY ONE PLACE: when the repeat guard declares a call the one
///     after its critical error, the handler sets <c>Terminate</c>, appends the stop line and
///     reports the stop, so the run ends and the turn fails with the guard's code. Every other
///     outcome leaves the turn running.</para>
///     <para>THE RESULT ENTERS THE CONVERSATION HERE, which is what makes the next model call
///     carry it: the runtime's own message list is a copy, and the harness's conversation is the
///     record every later call is built from.</para></summary>
public sealed class PolicyFunctionInvoker
{
  private readonly ToolRepeatGuard _guard;
  private readonly ToolInvocationPolicy _policy;
  private readonly ITurnCallRecorder _recorder;
  private readonly TurnCallbacks? _callbacks;
  private readonly TrifectaGate _trifecta;

  /// <summary>Builds the invoker for one turn. <paramref name="registry"/> is the surface the
  ///     turn dispatches through; <paramref name="grants"/> narrows it when the agent's contract
  ///     carries grants, and leaves it untouched when it carries none.</summary>
  public PolicyFunctionInvoker(
      ToolRepeatGuard guard,
      IToolRegistry registry,
      ToolGrantPolicy? grants,
      TurnCallbacks? callbacks,
      ITurnCallRecorder recorder,
      TrifectaGate? trifecta = null)
  {
    ArgumentNullException.ThrowIfNull(guard);
    ArgumentNullException.ThrowIfNull(registry);
    ArgumentNullException.ThrowIfNull(recorder);
    _guard = guard;
    _policy = new ToolInvocationPolicy(registry, grants);
    _callbacks = callbacks;
    _recorder = recorder;
    _trifecta = trifecta ?? new TrifectaGate();
    Handler = HandleAsync;
  }

  /// <summary>The delegate installed as the runtime's function invoker.</summary>
  public Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> Handler { get; }

  /// <summary>One call: report it, resolve it, run it, observe the repeat guard, record the
  ///     result, report it, and return the value the model reads. A call that never runs because
  ///     the turn was cancelled returns <see cref="Agent.InterruptedToolResult"/> so every
  ///     requested call still has a matching result.</summary>
  private async ValueTask<object?> HandleAsync(FunctionInvocationContext context, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(context);
    string name = context.Function.Name;
    string callId = context.CallContent.CallId;
    string arguments = ArgumentsOf(context);
    if (ct.IsCancellationRequested)
    {
      return Interrupt(callId, name);
    }

    _recorder.CountToolCall();
    _callbacks?.OnToolCall?.Invoke(name, arguments, context.FunctionCallIndex + 1, context.FunctionCount);
    if (_policy.Resolve(name) is not { Tool: { } resolved })
    {
      // A TOOL THE HARNESS BUILT IS THE HARNESS'S TO REFUSE; A FUNCTION IT DID NOT BUILD IS A
      // CONTEXT PROVIDER'S, AND RUNS. The registry holds every tool this turn created, so an
      // unresolved ToolFunction is a name the turn advertised and cannot dispatch - a typo, or
      // an exec action reached for as a top-level tool - and it is refused in the words that
      // teach the model the route. A function of any other type came from a context provider
      // (a skill source's load_skill, for instance), which the registry cannot hold because the
      // harness never created it.
      return context.Function is AIFunction function and not ToolFunction
          ? await PassThroughAsync(function, context, ct).ConfigureAwait(false)
          : Refuse(name, callId);
    }

    ITool tool = _recorder.BindLedger(resolved);
    if (_trifecta.Observe(name, arguments) is { } refusal)
    {
      _recorder.RecordRefusal(callId, name, refusal);
      return refusal;
    }

    ToolResult? result = await RunAsync(name, arguments, tool, ct).ConfigureAwait(false);
    return result is null || ct.IsCancellationRequested
        ? Interrupt(callId, name)
        : Record(context, name, callId, arguments, tool, result);
  }

  /// <summary>Runs a function the turn did not advertise, which is a context provider's own
  ///     tool. Its result is the value the model reads; the turn's conversation is not written
  ///     here, because the runtime stores a provider tool's exchange itself.
  ///     <para>NOTHING ESCAPES: a provider's function that throws comes back as the text the
  ///     model reads, on the same rule every harness tool follows.</para></summary>
  private static async ValueTask<object?> PassThroughAsync(AIFunction function,
      FunctionInvocationContext context, CancellationToken ct)
  {
    try
    {
      return await function.InvokeAsync(context.Arguments, ct).ConfigureAwait(false);
    }
#pragma warning disable CA1031 // A throwing function fails the whole turn, so every failure becomes a result the model reads.
    catch (Exception ex)
#pragma warning restore CA1031
    {
      return ToolInvocationPolicy.Failure(ex);
    }
  }

  /// <summary>The arguments this call carried, VERBATIM from the model: the turn's own record of
  ///     the call is authoritative, because a body that is not JSON does not survive the runtime's
  ///     parsed dictionary and an exec program's exactness depends on it.</summary>
  private string ArgumentsOf(FunctionInvocationContext context) =>
      _recorder.ArgumentsForCall(context.CallContent.CallId)
      ?? ToolInvocationPolicy.SerializeArguments(context.Arguments);

  /// <summary>Answers a call the turn will not run with the synthetic interrupted result, so the
  ///     conversation keeps one result per call and no later request carries a dangling call.
  ///     </summary>
  private string Interrupt(string callId, string name)
  {
    _recorder.RecordInterruptedCall(callId, name);
    return Agent.InterruptedToolResult;
  }

  /// <summary>Refuses a name the turn cannot dispatch, in the words the model can act on: a denied
  ///     tool renders the grant contract and a typo renders the unknown-tool line.</summary>
  private string Refuse(string name, string callId)
  {
    string refusal = _policy.Resolve(name).Refusal ?? ToolInvocationPolicy.UnknownTool(name);
    _recorder.RecordRefusal(callId, name, refusal);
    return refusal;
  }

  /// <summary>The post-call phase: budget the result, feed the guard, state the lines it and the
  ///     budget raise, record and report the result, and end the run when this call was the last
  ///     one it may make.</summary>
  private object? Record(FunctionInvocationContext context, string name, string callId,
      string arguments, ITool tool, ToolResult executed)
  {
    ToolResult result = ToolResultBudget.Apply(executed);
    GuardOutcome outcome = _guard.Observe(
        name, ToolInvocationPolicy.CallIdentity(tool, arguments), result.IsError, result.Content);
    if (outcome.NudgeLine is { } nudge)
    {
      _recorder.InjectSystemLine(nudge);
    }

    if (_recorder.BudgetNudgeLine(result) is { } budgetLine)
    {
      _recorder.InjectSystemLine(budgetLine);
    }

    object? value = Report(name, result);
    _recorder.RecordToolResult(callId, result);
    return Terminate(context, outcome) ? ToolInvocationPolicy.RepeatGuardStop : value;
  }

  /// <summary>Runs one tool and returns its result, or null when the turn was cancelled mid-call.
  ///     <para>A THROWING TOOL DOES NOT THROW HERE: its failure becomes the text the model reads,
  ///     because an exception escaping this boundary fails the whole turn.</para></summary>
  private async Task<ToolResult?> RunAsync(
      string name, string arguments, ITool tool, CancellationToken ct)
  {
    try
    {
      return await _recorder.RunToolAsync(name, arguments, tool, ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
      return null;
    }
#pragma warning disable CA1031 // A throwing tool fails the whole turn, so every failure becomes a result the model reads.
    catch (Exception ex)
#pragma warning restore CA1031
    {
      return new ToolResult(ToolInvocationPolicy.Failure(ex), true);
    }
  }

  /// <summary>Ends the run when this call was the last one it may make: the guard's stop, or the
  ///     work leaving this conversation. The calls after it never run, so each still gets the
  ///     synthetic interrupted result and the conversation keeps one result per call.</summary>
  private bool Terminate(FunctionInvocationContext context, GuardOutcome outcome)
  {
    if (outcome.EndTurn)
    {
      context.Terminate = true;
      _recorder.RepairInterruptedToolCalls();
      _recorder.RecordRepeatGuardStop();
      return true;
    }

    if (!_recorder.TurnMustEnd)
    {
      return false;
    }

    context.Terminate = true;
    _recorder.RepairInterruptedToolCalls();
    return false;
  }

  /// <summary>Reports the result to the turn's observers and returns the value the model reads:
  ///     the plain content string, or the content followed by one data part per attached image so
  ///     a picture survives the loop. The observer's rich argument carries a result only when the
  ///     tool declared a display title; the images ride the returned value either way.</summary>
  private object? Report(string name, ToolResult result)
  {
    _callbacks?.OnToolResult?.Invoke(name, Summarize(result.Content, result.IsError), result.Content,
        result.IsError, result.Title is null ? null : result);
    return result.Images is { Count: > 0 } images ? ContentOf(result.Content, images) : result.Content;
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
}
