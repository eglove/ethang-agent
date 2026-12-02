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
///     reappear in the model's request.</para></summary>
public static class ChatClientAgentFactory
{
  /// <summary>The iteration cap a turn runs under: no cap. A turn is unbounded by design and
  ///     terminates when the model answers without a tool call.</summary>
  public const int UnlimitedIterations = int.MaxValue;

  /// <summary>Creates the agent for one turn. <paramref name="tools"/> is the whole advertised
  ///     surface; <paramref name="providers"/> is attached only when non-empty, so a turn with
  ///     no context providers sends a request with none.</summary>
  public static AIAgent Create(
      IChatClient client,
      string name,
      IReadOnlyList<ITool> tools,
      IReadOnlyList<AIContextProvider>? providers = null)
  {
    ArgumentNullException.ThrowIfNull(client);
    ArgumentException.ThrowIfNullOrWhiteSpace(name);
    ArgumentNullException.ThrowIfNull(tools);

    IChatClient pipeline = client.AsBuilder().UseFunctionInvocation(configure: LiftCaps).Build();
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

  /// <summary>Removes both of the pipeline's limits: the iteration count, so a long tool-using
  ///     turn is never cut short, and the consecutive-error count, so a turn is never ended by a
  ///     run of failed invocations. Every eThang tool returns its failures as text, so the error
  ///     limit has nothing to count.</summary>
  private static void LiftCaps(FunctionInvokingChatClient client)
  {
    client.MaximumIterationsPerRequest = UnlimitedIterations;
    client.MaximumConsecutiveErrorsPerRequest = UnlimitedIterations;
  }
}
