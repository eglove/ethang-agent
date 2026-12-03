using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>Builds the runtime one turn runs on: a <see cref="ChatClientAgent"/> over a
///     function-invoking pipeline whose iteration and consecutive-error caps are lifted, so a
///     turn ends when the model answers without a tool call instead of at a fixed count.
///     <para>THE TOOL SURFACE IS THE CALLER'S: the agent advertises exactly the
///     <see cref="ITool"/>s it is handed, in the order given, through
///     <see cref="ToolFunctionFactory"/>. Nothing is added, so a runtime default cannot
///     reappear in the model's request.</para>
///     <para>EVERY CALL PASSES THROUGH THE INVOKER when one is supplied: it is installed as the
///     pipeline's <c>FunctionInvoker</c>, which is where the grant policy, the repeat guard and
///     the failure contract live. Without one, the pipeline's own invocation applies.</para>
///     <para>THE RUNTIME OWNS THE LOOP PIPELINE. The client handed here is the model seam and
///     nothing more; the function-invoking stage is the runtime's, which is what makes a
///     configured <see cref="ChatHistoryProvider"/> run once per model call instead of once per
///     turn. A pipeline the caller built itself would sit INSIDE the history middleware, so the
///     whole tool loop would look like one model call to it.</para></summary>
public static class ChatClientAgentFactory
{
  /// <summary>The iteration cap a turn runs under: no cap. A turn is unbounded by design and
  ///     terminates when the model answers without a tool call.</summary>
  public const int UnlimitedIterations = int.MaxValue;

  /// <summary>Creates the agent for one turn. <paramref name="tools"/> is the whole advertised
  ///     surface; <paramref name="providers"/> is attached only when non-empty, so a turn with
  ///     no context providers sends a request with none; <paramref name="invoker"/> is installed
  ///     as the pipeline's per-invocation policy when supplied; <paramref name="history"/> is
  ///     the history seam the runtime reports to after each model call when supplied;
  ///     <paramref name="enableMessageInjection"/> adds the runtime's message-injecting stage when
  ///     the turn has an inbox to deliver.
  ///     </summary>
  /// <param name="client">The model seam, with no loop stage of its own.</param>
  /// <param name="name">The agent's name.</param>
  /// <param name="tools">The whole advertised tool surface.</param>
  /// <param name="providers">Context providers to attach, or null for none.</param>
  /// <param name="invoker">The per-invocation policy, or null for the runtime's own.</param>
  /// <param name="history">The history seam, or null for the runtime's in-memory default.</param>
  /// <param name="enableMessageInjection">Whether the pipeline carries the message-injecting stage.</param>
  public static AIAgent Create(
      IChatClient client,
      string name,
      IReadOnlyList<ITool> tools,
      IReadOnlyList<AIContextProvider>? providers = null,
      Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? invoker = null,
      ChatHistoryProvider? history = null,
      bool enableMessageInjection = false)
  {
    ArgumentNullException.ThrowIfNull(client);
    ArgumentException.ThrowIfNullOrWhiteSpace(name);
    ArgumentNullException.ThrowIfNull(tools);

    List<AITool> advertised = [.. tools.Select(tool => (AITool)ToolFunctionFactory.Create(tool))];
    ChatClientAgentOptions options = new()
    {
      Name = name,
      ChatOptions = new ChatOptions { Tools = advertised.Count == 0 ? null : advertised },
    };
    if (providers is { Count: > 0 })
    {
      options.AIContextProviders = providers;
    }

    if (enableMessageInjection)
    {
      // WITHOUT THIS FLAG AN ENQUEUED MESSAGE IS DROPPED SILENTLY: the runtime only adds its
      // message-injecting stage when asked, and a caller that enqueues into a pipeline without it
      // gets no error and no delivery.
      options.EnableMessageInjection = true;
    }

    if (history is not null)
    {
      options.ChatHistoryProvider = history;
      // ONE HISTORY INCREMENT PER MODEL CALL, not one per turn: the runtime's per-service-call
      // stage is what asks the provider to store what the call produced before the next call
      // runs, which is what leaves a turn interrupted on its third iteration with its first two
      // on disk.
      options.RequirePerServiceCallChatHistoryPersistence = true;
    }

    ChatClientAgent agent = new(client, options);
    Configure(agent.GetService<FunctionInvokingChatClient>(), invoker);
    return agent;
  }

  /// <summary>Removes both of the pipeline's limits — the iteration count, so a long tool-using
  ///     turn is never cut short, and the consecutive-error count, so a turn is never ended by a
  ///     run of failed invocations — and installs the turn's invoker when it has one. Every
  ///     eThang tool returns its failures as text, so the error limit has nothing to count.
  ///     </summary>
  /// <param name="client">The runtime's function-invoking stage.</param>
  /// <param name="invoker">The per-invocation policy, or null for the runtime's own.</param>
  private static void Configure(
      FunctionInvokingChatClient? client,
      Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? invoker)
  {
    if (client is null)
    {
      return;
    }

    client.MaximumIterationsPerRequest = UnlimitedIterations;
    client.MaximumConsecutiveErrorsPerRequest = UnlimitedIterations;
    if (invoker is not null)
    {
      client.FunctionInvoker = invoker;
    }
  }
}
