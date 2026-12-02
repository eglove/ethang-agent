using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.AI;

namespace eThangAgent.OpenRouter.ACL;

/// <summary>Presents the harness's provider factory as the model seam an agent runtime calls,
///     resolving the model configuration on every call so a model change between turns takes
///     effect on the next call without rebuilding anything.
///     <para>THE CONFIGURATION TRAVELS WITH THE CALL: <see cref="ChatOptions.AdditionalProperties"/>
///     carries the <see cref="ModelConfig"/> under <see cref="ModelConfigKey"/>, and the
///     constructor's default serves a call that carries none. A key that is present but holds
///     something else is a caller defect and never falls back, because a per-turn override that
///     is silently ignored is a defect the caller cannot see.</para>
///     <para>DELTAS ARE OBSERVATIONAL: <see cref="GetStreamingResponseAsync"/> yields one update
///     per content delta and one per reasoning delta as the provider produces them, then a final
///     update carrying the tool calls, the usage and the finish reason. Text already delivered as
///     deltas is not repeated in the final update, and a provider that streams nothing delivers
///     its whole answer in that final update.</para>
///     <para>ERRORS ARE EXCEPTIONS HERE: <see cref="IChatClient"/> has no error channel, so a
///     failed provider call reaches the caller as a <see cref="ModelProviderException"/> carrying
///     the domain error's own code.</para></summary>
public sealed class ModelProviderChatClient(IModelProviderFactory factory, ModelConfig? defaultConfig = null) : IChatClient
{
  /// <summary>The <see cref="ChatOptions.AdditionalProperties"/> key carrying the per-call
  ///     <see cref="ModelConfig"/>.</summary>
  public const string ModelConfigKey = "modelConfig";

  private readonly IModelProviderFactory _factory = factory ?? throw new ArgumentNullException(nameof(factory));

  /// <summary>Answers one model call through a provider created for the resolved configuration.</summary>
  public Task<ChatResponse> GetResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return SendAsync(messages, options, cancellationToken);
  }

  /// <summary>Answers one model call as the deltas the provider produces, followed by a final
  ///     update carrying what the deltas cannot.</summary>
  public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return StreamAsync(messages, options, cancellationToken);
  }

  /// <summary>Answers this client for <see cref="IChatClient"/> and the factory behind it for
  ///     <see cref="IModelProviderFactory"/>; every other service type is absent.</summary>
  public object? GetService(Type serviceType, object? serviceKey = null)
  {
    ArgumentNullException.ThrowIfNull(serviceType);
    return serviceKey is null
        ? serviceType switch
        {
          _ when serviceType == typeof(IChatClient) => this,
          _ when serviceType == typeof(IModelProviderFactory) => _factory,
          _ => null,
        }
        : null;
  }

  /// <summary>Nothing outlives a call: every provider and adapter is created and disposed
  ///     inside the call that needs it.</summary>
  public void Dispose() => GC.SuppressFinalize(this);

  private async Task<ChatResponse> SendAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options,
      CancellationToken cancellationToken)
  {
    ModelConfig config = Resolve(options);
    using ChatClientAdapter adapter = new(_factory.Create(config), config);
    return await adapter.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
  }

  private async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(
      IEnumerable<ChatMessage> messages,
      ChatOptions? options,
      [EnumeratorCancellation] CancellationToken cancellationToken)
  {
    ModelConfig config = Resolve(options);
    Channel<ChatResponseUpdate> channel = Channel.CreateUnbounded<ChatResponseUpdate>(
        new UnboundedChannelOptions { SingleReader = true });
    DeltaStream deltas = new(channel.Writer);
    using CancellationTokenSource pumpCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

    Task pump = PumpAsync(config, messages, options, deltas, pumpCancellation.Token);
    try
    {
      await foreach (ChatResponseUpdate update in channel.Reader
          .ReadAllAsync(cancellationToken).ConfigureAwait(false))
      {
        yield return update;
      }
    }
    finally
    {
      await pumpCancellation.CancelAsync().ConfigureAwait(false);
      await pump.ConfigureAwait(false);
    }
  }

  /// <summary>Runs one provider call to completion, handing every delta to the reader as it
  ///     arrives and the assembled response as the final update. The adapter lives inside this
  ///     call, so it is disposed only once the provider has finished with it.</summary>
  private async Task PumpAsync(
      ModelConfig config,
      IEnumerable<ChatMessage> messages,
      ChatOptions? options,
      DeltaStream deltas,
      CancellationToken cancellationToken)
  {
    try
    {
      using ChatClientAdapter adapter = new(new DeltaObservingProvider(_factory.Create(config), deltas), config);
      await foreach (ChatResponseUpdate update in adapter
          .GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
      {
        await deltas.WriteFinalAsync(update, cancellationToken).ConfigureAwait(false);
      }

      deltas.Complete();
    }
#pragma warning disable CA1031 // The reader is the only observer of a failed call: a failure that escaped here would strand it and never reach the caller.
    catch (Exception failure)
#pragma warning restore CA1031
    {
      deltas.Fail(failure);
    }
  }

  /// <summary>The configuration this call runs with: the one it carried, or the constructor's
  ///     default. A key holding something other than a <see cref="ModelConfig"/> is a caller
  ///     defect and never falls back.</summary>
  private ModelConfig Resolve(ChatOptions? options)
      => options?.AdditionalProperties is { } properties
          && properties.TryGetValue(ModelConfigKey, out object? carried)
              ? carried as ModelConfig ?? throw Malformed(carried)
              : defaultConfig ?? throw Missing();

  private static ModelProviderException Missing() => new(new DomainError("InvalidParameterValue",
      "ChatOptions.AdditionalProperties['" + ModelConfigKey
      + "'] carries no ModelConfig for this call, and this client was built without a default."));

  private static ModelProviderException Malformed(object? carried) => new(new DomainError("InvalidParameterValue",
      "ChatOptions.AdditionalProperties['" + ModelConfigKey + "'] must be a ModelConfig; it was "
      + (carried?.GetType().FullName ?? "null") + "."));

  /// <summary>Presents the provider's own delta callbacks as updates on the channel the reader
  ///     drains, whatever the caller of the provider passed.</summary>
  private sealed class DeltaObservingProvider(IModelProvider inner, DeltaStream deltas) : IModelProvider
  {
    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
        => inner.SendAsync(config, request, ct);

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null,
        Action<string>? onReasoningDelta = null,
        CancellationToken ct = default)
        => inner.SendStreamingAsync(config, request,
            text =>
            {
              onContentDelta?.Invoke(text);
              deltas.Content(text);
            },
            text =>
            {
              onReasoningDelta?.Invoke(text);
              deltas.Reasoning(text);
            },
            ct);
  }

  /// <summary>The updates the reader sees: one per delta as the provider produces it, then the
  ///     assembled response reduced to what the deltas did not already carry.</summary>
  private sealed class DeltaStream(ChannelWriter<ChatResponseUpdate> writer)
  {
    private readonly StringBuilder _content = new();
    private readonly StringBuilder _reasoning = new();

    public void Content(string text)
    {
      _ = _content.Append(text);
      _ = writer.TryWrite(new ChatResponseUpdate(ChatRole.Assistant, [new TextContent(text)]));
    }

    public void Reasoning(string text)
    {
      _ = _reasoning.Append(text);
      _ = writer.TryWrite(new ChatResponseUpdate(ChatRole.Assistant, [new TextReasoningContent(text)]));
    }

    public ValueTask WriteFinalAsync(ChatResponseUpdate assembled, CancellationToken cancellationToken)
        => writer.WriteAsync(Final(assembled), cancellationToken);

    public void Complete() => writer.TryComplete();

    public void Fail(Exception failure) => writer.TryComplete(failure);

    /// <summary>The assembled response with every fact the deltas already delivered removed. A
    ///     provider whose deltas cover only part of its answer still delivers the rest here, so a
    ///     consumer never sees less text than the model produced.</summary>
    private ChatResponseUpdate Final(ChatResponseUpdate assembled)
    {
      List<AIContent> contents = [];
      foreach (AIContent content in assembled.Contents)
      {
        switch (content)
        {
          case TextContent text:
            AppendRemainder(contents, text.Text, _content, remainder => new TextContent(remainder));
            break;
          case TextReasoningContent reasoning:
            AppendRemainder(contents, reasoning.Text, _reasoning, remainder => new TextReasoningContent(remainder));
            break;
          default:
            contents.Add(content);
            break;
        }
      }

      return new ChatResponseUpdate(ChatRole.Assistant, contents) { FinishReason = assembled.FinishReason };
    }

    /// <summary>Adds the part of <paramref name="assembled"/> the deltas did not deliver, and
    ///     nothing when they delivered all of it.</summary>
    private static void AppendRemainder(
        List<AIContent> contents, string? assembled, StringBuilder streamed, Func<string, AIContent> create)
    {
      if (assembled is null || assembled.Length <= streamed.Length)
      {
        return;
      }

      contents.Add(create(streamed.Length == 0 ? assembled : assembled[streamed.Length..]));
    }
  }
}
