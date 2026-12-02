using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The stream phase of an iteration, innermost in the policy pipeline and therefore
///     closest to the provider: it reports each streamed fragment to the turn's observers and
///     stamps stream activity so a watchdog sees liveness during a long stream.
///     <para>THE STAMP FIRES BEFORE THE OBSERVER, because liveness is a property of the stream
///     having produced something and must not depend on a consumer being wired or fast. The stamp
///     is not a heartbeat: it never resets the idle clock, because streaming tokens is not loop
///     progress.</para>
///     <para>A NON-STREAMING CALL HAS NO FRAGMENTS, so this phase forwards it untouched and fires
///     nothing. That is the honest reading: a single response body never streamed, so there is no
///     delta to report and no liveness to stamp.</para>
///     <para>EVERY UPDATE IS FORWARDED UNCHANGED, and an exception from the inner client is not
///     caught: a failure reaches the caller with its original type.</para></summary>
public sealed class StreamActivityMiddleware(IChatClient innerClient, PolicyContext context)
    : DelegatingChatClient(innerClient)
{
  /// <summary>The content fragment kind a watchdog reads for a text delta.</summary>
  public const string ContentKind = "content";

  /// <summary>The content fragment kind a watchdog reads for a reasoning delta.</summary>
  public const string ReasoningKind = "reasoning";

  private readonly PolicyContext _context = context ?? throw new ArgumentNullException(nameof(context));

  /// <summary>Forwards every update as it arrives, reporting each fragment and stamping activity
  ///     for it first.</summary>
  public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return Forward(messages, options, cancellationToken);
  }

  /// <summary>The inner stream, reported and stamped fragment by fragment as it arrives.</summary>
  private async IAsyncEnumerable<ChatResponseUpdate> Forward(IEnumerable<ChatMessage> messages,
      ChatOptions? options, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
  {
    await foreach (ChatResponseUpdate update in base
        .GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
    {
      Observe(update);
      yield return update;
    }
  }

  /// <summary>Reports and stamps every fragment the update carries: reasoning first, then text,
  ///     because a provider that emits both in one update emitted its reasoning before its
  ///     answer.</summary>
  private void Observe(ChatResponseUpdate update)
  {
    ArgumentNullException.ThrowIfNull(update);
    foreach (AIContent content in update.Contents)
    {
      if (content is TextReasoningContent reasoning)
      {
        Stamp(ReasoningKind);
        _context.Callbacks?.OnReasoningDelta?.Invoke(reasoning.Text);
      }
      else if (content is TextContent text)
      {
        Stamp(ContentKind);
        _context.Callbacks?.OnContentDelta?.Invoke(text.Text);
      }
    }
  }

  /// <summary>Stamps one fragment's activity, or does nothing when no watchdog is wired.</summary>
  private void Stamp(string kind) => _context.StreamActivity?.Invoke(kind);
}
