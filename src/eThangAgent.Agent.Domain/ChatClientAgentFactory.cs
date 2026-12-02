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
///     the failure contract live. Without one, the pipeline's own invocation applies.</para></summary>
public static class ChatClientAgentFactory
{
  /// <summary>The iteration cap a turn runs under: no cap. A turn is unbounded by design and
  ///     terminates when the model answers without a tool call.</summary>
  public const int UnlimitedIterations = int.MaxValue;

  /// <summary>Creates the agent for one turn. <paramref name="tools"/> is the whole advertised
  ///     surface; <paramref name="providers"/> is attached only when non-empty, so a turn with
  ///     no context providers sends a request with none; <paramref name="invoker"/> is installed
  ///     as the pipeline's per-invocation policy when supplied.</summary>
  public static AIAgent Create(
      IChatClient client,
      string name,
      IReadOnlyList<ITool> tools,
      IReadOnlyList<AIContextProvider>? providers = null,
      Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? invoker = null)
  {
    ArgumentNullException.ThrowIfNull(client);
    ArgumentException.ThrowIfNullOrWhiteSpace(name);
    ArgumentNullException.ThrowIfNull(tools);

    IChatClient pipeline = client.AsBuilder()
        .UseFunctionInvocation(configure: configuration => Configure(configuration, invoker))
        .Build();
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

    return new ChatClientAgent(pipeline, options);
  }

  /// <summary>Removes both of the pipeline's limits — the iteration count, so a long tool-using
  ///     turn is never cut short, and the consecutive-error count, so a turn is never ended by a
  ///     run of failed invocations — and installs the turn's invoker when it has one. Every
  ///     eThang tool returns its failures as text, so the error limit has nothing to count.
  ///     </summary>
  private static void Configure(
      FunctionInvokingChatClient client,
      Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>>? invoker)
  {
    client.MaximumIterationsPerRequest = UnlimitedIterations;
    client.MaximumConsecutiveErrorsPerRequest = UnlimitedIterations;
    if (invoker is not null)
    {
      client.FunctionInvoker = invoker;
    }
  }
}
