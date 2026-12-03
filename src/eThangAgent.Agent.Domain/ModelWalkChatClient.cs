using System.Runtime.CompilerServices;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The model seam of ONE turn that walks the session's ordered model list: each model call
///     is served by the entry the turn is on, and the walk advances to the next entry only when the
///     entry just attempted returns a verdict that makes it unusable for the rest of the turn.
///     <para>THE WALK IS ADVANCED HERE AND NOWHERE ELSE. A transient fault is retried on the SAME
///     model by the send this client delegates to, and a context overflow runs its own recovery on
///     the same model, so neither reaches this type as a drop: advancing on one would spend an entry
///     on a failure the turn had already recovered from.</para>
///     <para>A REFUSED CREDENTIAL ENDS THE TURN. <c>ProviderUnauthorized</c> is a configuration fault
///     about the account rather than a verdict about the model, so it is raised to the caller with the
///     provider's own text instead of being walked past.</para>
///     <para>THE SEND IS THE CALLER'S: it runs one attempt through that attempt's provider and returns
///     the harness's own response vocabulary, which is what keeps the turn's streaming observers and
///     its usage attribution intact across an advance.</para>
///     <para>AN ENTRY ALREADY SERVING THE TURN IS HANDED BACK IN, so a turn that runs more than one
///     round is served by the model that served the earlier round instead of advancing past it.
///     </para></summary>
public sealed class ModelWalkChatClient : IChatClient
{
  private readonly ModelConfig _config;
  private readonly IModelProviderResolver _resolver;
  private readonly Func<ModelWalkAttempt, CancellationToken, Task<Result<ModelResponse>>> _send;
  private readonly Action<string?, string?, DomainError>? _dropped;
  private readonly Action<ModelWalkAttempt?>? _entered;

  /// <summary>Walks <paramref name="walk"/> for one turn, sending each attempt through
  ///     <paramref name="send"/>.</summary>
  /// <param name="walk">The turn's ordered models, already built from the session's list.</param>
  /// <param name="config">The turn's resolved config; each attempt's model id replaces its own.</param>
  /// <param name="resolver">The vendor-keyed provider resolution.</param>
  /// <param name="send">The send that runs one attempt through that attempt's provider.</param>
  /// <param name="dropped">Told about each model that could not serve, with its vendor and the
  ///     reason it gave, before the walk continues past it.</param>
  /// <param name="current">The entry already serving this turn, or null to enter the walk's first
  ///     one.</param>
  /// <param name="entered">Told which entry serves after every change, so the caller can hold it
  ///     across rounds.</param>
  public ModelWalkChatClient(
      ModelWalk walk,
      ModelConfig config,
      IModelProviderResolver resolver,
      Func<ModelWalkAttempt, CancellationToken, Task<Result<ModelResponse>>> send,
      Action<string?, string?, DomainError>? dropped = null,
      ModelWalkAttempt? current = null,
      Action<ModelWalkAttempt?>? entered = null)
  {
    ArgumentNullException.ThrowIfNull(walk);
    ArgumentNullException.ThrowIfNull(config);
    ArgumentNullException.ThrowIfNull(resolver);
    ArgumentNullException.ThrowIfNull(send);
    Walk = walk;
    Current = current;
    _config = config;
    _resolver = resolver;
    _send = send;
    _dropped = dropped;
    _entered = entered;
  }

  /// <summary>The model the turn is attempting now, or null when the next call must enter one.
  ///     It survives between model calls, so a second iteration of the same run is served by the
  ///     entry the first one was served by.</summary>
  public ModelWalkAttempt? Current { get; private set; }

  /// <summary>The walk this client advances, so a caller can read what the turn has attempted.
  ///     </summary>
  public ModelWalk Walk { get; }

  /// <summary>Answers one model call: the turn's current entry serves it, and a drop verdict
  ///     advances to the next entry and answers again.</summary>
  /// <param name="messages">The messages the caller sent; the send decides what the request is.
  ///     </param>
  /// <param name="options">The caller's options, carried to the send unchanged.</param>
  /// <param name="cancellationToken">Cancellation.</param>
  public async Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    ModelResponse response = await SendAsync(cancellationToken).ConfigureAwait(false);
    return ChatResponseMapping.ToChatResponse(response);
  }

  /// <summary>Answers one model call as the single update carrying the assembled reply.</summary>
  /// <param name="messages">The messages the caller sent; the send decides what the request is.
  ///     </param>
  /// <param name="options">The caller's options, carried to the send unchanged.</param>
  /// <param name="cancellationToken">Cancellation.</param>
  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return StreamAsync(cancellationToken);
  }

  /// <summary>Answers this client for <see cref="IChatClient"/> and nothing else: the turn's own
  ///     walk is not a service an inner client may reach.</summary>
  /// <param name="serviceType">The service the caller asks for.</param>
  /// <param name="serviceKey">The key it asks under, or null.</param>
  public object? GetService(Type serviceType, object? serviceKey = null)
  {
    ArgumentNullException.ThrowIfNull(serviceType);
    return serviceKey is null && serviceType == typeof(IChatClient) ? this : null;
  }

  /// <summary>Nothing outlives the turn: the providers belong to the agent.</summary>
  public void Dispose() => GC.SuppressFinalize(this);

  /// <summary>One model call answered by the turn's walk: the current entry serves it, and every
  ///     entry that cannot is recorded, stated, and walked past until one serves or the list is
  ///     spent.
  ///     <para>A SPENT WALK IS THE TURN'S FAILURE, carrying the last attempt's own code so a reader
  ///     that classifies by code still sees what the final model said.</para></summary>
  /// <param name="cancellationToken">Cancellation.</param>
  public async Task<ModelResponse> SendAsync(CancellationToken cancellationToken = default)
  {
    while (true)
    {
      cancellationToken.ThrowIfCancellationRequested();
      if (Current is null && !EnterNext())
      {
        throw new ModelProviderException(Walk.SpentError());
      }

      Result<ModelResponse> result = await _send(Current!, cancellationToken).ConfigureAwait(false);
      if (result.IsSuccess)
      {
        return result.Value;
      }

      if (!TurnRetryPolicy.IsDropVerdict(result.Error.Code))
      {
        throw new ModelProviderException(result.Error);
      }

      Drop(result.Error);
    }
  }

  private async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(
      [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    ModelResponse response = await SendAsync(cancellationToken).ConfigureAwait(false);
    ChatResponse assembled = ChatResponseMapping.ToChatResponse(response);
    List<AIContent> contents = [.. assembled.Messages.SelectMany(message => message.Contents)];
    if (assembled.Usage is { } usage)
    {
      contents.Add(new UsageContent(usage));
    }

    yield return new ChatResponseUpdate(ChatRole.Assistant, contents)
    {
      FinishReason = assembled.FinishReason,
    };
  }

  /// <summary>Enters the next entry that can be served, recording and stating every entry that
  ///     cannot. False means the list is spent.</summary>
  private bool EnterNext()
  {
    ModelWalkStep step = Walk.Enter(_config, _resolver, Dropped);
    Current = step.Attempt;
    _entered?.Invoke(Current);
    return Current is not null;
  }

  /// <summary>Records the verdict the entry just returned and states why it could not serve.
  ///     </summary>
  private void Drop(DomainError error)
  {
    string? model = Walk.CurrentModelId;
    string? vendor = Walk.CurrentVendor;
    Walk.Drop(error);
    Current = null;
    _entered?.Invoke(null);
    Dropped(model, vendor, error);
  }

  /// <summary>Reports one model that could not serve, naming the model, its vendor, and the reason
  ///     it gave.</summary>
  private void Dropped(string? model, string? vendorId, DomainError error) =>
      _dropped?.Invoke(model, vendorId, error);
}
