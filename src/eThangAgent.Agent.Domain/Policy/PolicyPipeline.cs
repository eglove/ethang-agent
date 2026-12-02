using eThangAgent.ModelDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>Everything the per-iteration policy middleware needs from the turn it serves, and
///     nothing else: the observer surface, the context monitor the pressure decision reads, the
///     session identity a usage row is attributed to, the price source a row is stamped from, the
///     event log a row is persisted to, the clock, and the stream-liveness stamp.
///     <para>EVERY MEMBER IS OPTIONAL IN EFFECT: a null monitor means no pressure decision, a null
///     log means no persisted row, a null price source means unknown prices, and a null callback
///     surface means nothing is observed. A context built with all of them null produces a
///     pipeline that forwards every request and response byte-identically.</para></summary>
/// <param name="Callbacks">The turn's observer surface; <c>OnPruned</c>, <c>OnContentDelta</c>,
///     <c>OnReasoningDelta</c> and <c>OnUsageRecorded</c> are the members the policy fires.</param>
/// <param name="Monitor">The context accounting the pressure phase reads utilization and the
///     context window from.</param>
/// <param name="SessionId">The durable session identity, as a string. A value that parses as a
///     GUID attributes the usage rows to that agent; anything else records no row, because a row
///     with no owner cannot be attributed.</param>
/// <param name="Prices">Resolves the per-token prices stamped onto each usage row at write time.</param>
/// <param name="Log">The append-only event log each usage row is persisted to.</param>
/// <param name="Clock">The clock a persisted usage row is stamped with.</param>
/// <param name="StreamActivity">Invoked with "content" or "reasoning" on every streamed
///     fragment, so a watchdog sees liveness during a long stream. Null stamps nothing.</param>
/// <param name="TurnId">The turn a usage row is attributed to. A turn is one <c>SendMessage</c>
///     call, so a pipeline built per turn carries one id for every row it writes.</param>
/// <param name="ModelId">The model the session ASKED for, which a usage row records as the
///     requested model and uses as the pricing fallback when the response names no serving
///     model.</param>
/// <param name="PricingProvider">The vendor whose price table answers, or null to ask every
///     configured vendor.</param>
/// <param name="WorkspaceId">The workspace a usage row belongs to, or null when unwired. One
///     database serves many workspaces, so a row without it cannot be attributed.</param>
public sealed record PolicyContext(
    TurnCallbacks? Callbacks,
    IContextMonitor? Monitor,
    string? SessionId,
    IUsagePriceSource? Prices,
    IAgentEventLog? Log,
    Func<DateTimeOffset> Clock,
    Action<string>? StreamActivity = null,
    Guid TurnId = default,
    string? ModelId = null,
    string? PricingProvider = null,
    string? WorkspaceId = null);

/// <summary>Builds the per-iteration policy pipeline a turn's model client runs behind.
///     <para>THE ORDER IS THE CONTRACT. The pressure phase is outermost, so it sees the request
///     before anything else and can rewrite the message list the provider receives. The usage
///     phase wraps the stream phase, so it sees the response after the stream phase has already
///     observed each fragment. The stream phase is innermost, closest to the provider.</para>
///     <para>ONE ENTRY PER MODEL CALL: the runtime invokes the pipeline once per model call inside
///     a tool loop, so a three-call turn runs the whole pipeline three times. No phase counts
///     iterations by any other means, because the function-invoking client exposes no
///     per-iteration event.</para>
///     <para>NOTHING HERE SWALLOWS A PROVIDER FAILURE: no phase catches, so an exception from the
///     inner client reaches the caller with its original type.</para></summary>
public static class PolicyPipeline
{
  /// <summary>Wraps <paramref name="inner"/> in the pressure, usage and stream phases, in that
  ///     order from outermost to innermost.</summary>
  public static IChatClient Build(IChatClient inner, PolicyContext context)
  {
    ArgumentNullException.ThrowIfNull(inner);
    ArgumentNullException.ThrowIfNull(context);
    // Ownership of each wrapper TRANSFERS to the one wrapping it: disposing the returned client
    // disposes the whole chain, and the caller owns exactly the outermost instance.
#pragma warning disable CA2000 // Ownership transfers to the wrapping middleware, then to the caller.
    IChatClient streaming = new StreamActivityMiddleware(inner, context);
    IChatClient usage = new UsageRecordingMiddleware(streaming, context);
    return new ContextPressureMiddleware(usage, context);
#pragma warning restore CA2000
  }
}
