using eThangAgent.ModelDomain;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The model seam of ONE turn: it sends the conversation the harness holds, applies the
///     turn's per-iteration policy, and writes the reply into the conversation before the runtime's
///     tool loop reads it.
///     <para>THE HARNESS'S CONVERSATION IS THE REQUEST AND THE RECORD. The reply the provider
///     returns is appended to <see cref="Agent.Conversation"/> here - so the next model call of
///     the same run carries it, the transcript keeps it, and the runtime's own history is never the
///     source of truth.</para>
///     <para>EVERY FAILURE IS AN EXCEPTION, because <see cref="IChatClient"/> has no error channel:
///     a provider failure arrives as the <see cref="ModelProviderException"/> the agent's send
///     threw, already classified into the turn's own failure vocabulary.</para>
///     <para>ONE CALL IS ONE ITERATION: the pressure phase runs before the provider is asked, the
///     reply is recorded, and the usage and iteration observers fire after it - in that order.</para>
///     </summary>
internal sealed class TurnModelClient : IChatClient
{
  private readonly Agent _agent;
  private readonly Agent.TurnState _state;
  private readonly TurnCallbacks? _callbacks;
  private readonly Func<CancellationToken, Task<ModelResponse>> _send;
  private readonly IDisposable? _owned;
  private readonly Func<ChatOptions, ChatOptions> _merge;

  /// <summary>Wraps one turn's model calls. <paramref name="send"/> is the seam that answers one
  ///     call - the turn's own provider, or the walk that chooses among the session's models - and
  ///     defaults to the agent's single-provider send.</summary>
  /// <param name="agent">The agent whose conversation and policy this turn runs.</param>
  /// <param name="state">The turn-local state.</param>
  /// <param name="callbacks">The turn's observers.</param>
  /// <param name="send">The seam that answers one model call, or null for the agent's own send.
  ///     </param>
  /// <param name="owned">A seam this client owns and disposes with itself, or null for none.
  ///     </param>
  /// <param name="merge">Folds the runtime's own context into the options a call carries, or
  ///     null to forward them unchanged.</param>
  public TurnModelClient(Agent agent, Agent.TurnState state, TurnCallbacks? callbacks,
      Func<CancellationToken, Task<ModelResponse>>? send = null, IDisposable? owned = null,
      Func<ChatOptions, ChatOptions>? merge = null)
  {
    ArgumentNullException.ThrowIfNull(agent);
    ArgumentNullException.ThrowIfNull(state);
    _agent = agent;
    _state = state;
    _callbacks = callbacks;
    _send = send ?? (ct => agent.SendTurnAsync(state, callbacks, ct));
    _owned = owned;
    _merge = merge ?? (options => options);
  }

  /// <summary>Answers one model call: the pressure phase, the provider call, the reply written
  ///     into the conversation, then the usage and iteration observers.</summary>
  public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    ModelResponse response = await SendAsync(_merge(options ?? new ChatOptions()), cancellationToken)
        .ConfigureAwait(false);
    return ChatResponseMapping.ToChatResponse(response);
  }

  /// <summary>Answers one model call as the single update carrying the assembled reply. The
  ///     provider's own deltas already reached the turn's observers through the stream phase of
  ///     the send, so this update carries what the runtime needs to assemble the reply.</summary>
  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return StreamAsync(_merge(options ?? new ChatOptions()), cancellationToken);
  }

  /// <summary>Answers this client for <see cref="IChatClient"/> and nothing else: the turn's own
  ///     state is not a service an inner client may reach.</summary>
  public object? GetService(Type serviceType, object? serviceKey = null)
  {
    ArgumentNullException.ThrowIfNull(serviceType);
    return serviceKey is null && serviceType == typeof(IChatClient) ? this : null;
  }

  /// <summary>Nothing outlives the turn: the provider belongs to the agent, and a seam this
  ///     client owns is disposed with it.</summary>
  public void Dispose()
  {
    _owned?.Dispose();
    GC.SuppressFinalize(this);
  }

  private async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(ChatOptions options,
      [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
  {
    ModelResponse response = await SendAsync(options, cancellationToken).ConfigureAwait(false);
    yield return new ChatResponseUpdate(ChatRole.Assistant,
        [.. ChatResponseMapping.ToChatResponse(response).Messages.SelectMany(message => message.Contents)]);
  }

  /// <summary>One logical provider call, then the reply recorded and observed. The pressure phase
  ///     runs FIRST, so what it prunes is what this call sends.</summary>
  private async Task<ModelResponse> SendAsync(ChatOptions options, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(options);
    // The iteration boundary is a SAFE POINT: the conversation holds a complete assistant message
    // and every call it made has its result, so a steer drained here can never land between a call
    // and its result. Cancellation is checked here too, because nothing inside the runtime's loop
    // is obliged to observe it.
    ct.ThrowIfCancellationRequested();
    _agent.DrainInboxForTurn(_state);
    await _agent.ManageContextAsync(_state, _callbacks, ct).ConfigureAwait(false);
    ModelResponse response = await _send(ct).ConfigureAwait(false);
    await _agent.RecordReplyAsync(response, _state, _callbacks, ct).ConfigureAwait(false);
    return response;
  }
}
