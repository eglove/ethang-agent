using Microsoft.Agents.AI;

namespace eThangAgent.AgentDomain;

/// <summary>A context provider as a contribution of instructions only: the wrapped provider's
///     instructions and messages reach the prompt, and the tools it would add never reach the
///     model. The caller's tool surface passes through unchanged, so the request advertises the
///     harness's own tools and nothing else.
///     <para>THE ONE TOOL SURFACE IS THE REGISTRY'S. A capability the model may reach is an
///     exec action; a provider's own function is not offered, so a call to one is refused as
///     unknown rather than dispatched behind the registry's back.</para></summary>
public sealed class InstructionsOnlyProvider(AIContextProvider inner) : AIContextProvider, IDisposable
{
  private readonly AIContextProvider _inner = inner ?? throw new ArgumentNullException(nameof(inner));

  /// <summary>The inner provider's instructions and messages, with the tool surface left
  ///     exactly as the caller handed it.</summary>
#pragma warning disable MAAI001 // AIContextProvider.InvokingContext is experimental in MAF 1.29.0.
  protected override async ValueTask<AIContext> InvokingCoreAsync(InvokingContext context,
      CancellationToken cancellationToken = default)
#pragma warning restore MAAI001
  {
    ArgumentNullException.ThrowIfNull(context);
    AIContext contributed = await _inner.InvokingAsync(context, cancellationToken).ConfigureAwait(false);
    return new AIContext
    {
      Instructions = contributed.Instructions,
      Messages = contributed.Messages,
      Tools = context.AIContext.Tools,
    };
  }

  /// <summary>Disposes the wrapped provider when it owns resources.</summary>
  public void Dispose() => (_inner as IDisposable)?.Dispose();
}
