using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>THE MODEL'S TOOL SURFACE IS THE HARNESS'S REGISTRY. A context provider contributes
///     instructions - the skills listing reaches the prompt that way - and never a tool: a
///     provider's function is not advertised and a call to it is refused as unknown, because
///     every capability the model may reach is an exec action.</summary>
public class ProviderToolSurfaceTests
{
  private static readonly ModelConfig Config = ModelConfig.Create("test-model", 100, 0.5f, 8192).Value!;

  /// <summary>One iteration per queued response; an exhausted script answers plainly so a short
  ///     run still terminates.</summary>
  private sealed class ScriptedProvider(params Result<ModelResponse>[] responses) : IModelProvider
  {
    private readonly Queue<Result<ModelResponse>> _responses = new(responses);

    public List<ModelRequest> Requests { get; } = [];

    public Task<Result<ModelResponse>> SendAsync(ModelConfig config, ModelRequest request,
        CancellationToken ct = default)
    {
      Requests.Add(request);
      return Task.FromResult(_responses.Count > 0
          ? _responses.Dequeue()
          : Result.Success(new ModelResponse("done", [])));
    }

    public Task<Result<ModelResponse>> SendStreamingAsync(ModelConfig config, ModelRequest request,
        Action<string>? onContentDelta = null, Action<string>? onReasoningDelta = null,
        CancellationToken ct = default) => SendAsync(config, request, ct);
  }

  private sealed class NamedTool(string name) : ITool
  {
    public ToolDefinition Definition { get; } = new(name, "desc", []);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
        => Task.FromResult(new ToolResult("exec-ok", false));
  }

  /// <summary>A context provider that contributes one instruction line and one function tool,
  ///     recording whether that function ever ran.</summary>
  private sealed class ProbeProvider : AIContextProvider
  {
    public int Ran { get; private set; }

    protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context,
        CancellationToken cancellationToken = default)
    {
      AIFunction probe = AIFunctionFactory.Create(
          Recorded, "provider_tool", "A provider's own tool");
      return new ValueTask<AIContext>(new AIContext
      {
        Instructions = "PROVIDER-INSTRUCTIONS",
        Tools = [probe],
      });
    }

    private string Recorded()
    {
      Ran++;
      return "provider-result";
    }
  }

  private static Agent Build(IModelProvider provider, out ProbeProvider context)
  {
    context = new ProbeProvider();
    return new Agent(provider, new Conversation(), Config, new ToolRegistry([new NamedTool("exec")]),
        new AgentOptions { ContextProviders = [context] });
  }

  /// <summary>A provider's tool never reaches the model: the request advertises the registry's
  ///     tools and nothing else.</summary>
  [Fact]
  public async Task Turn_ProviderTool_IsNotAdvertised()
  {
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])));
    Agent agent = Build(provider, out _);

    _ = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.Equal(["exec"], provider.Requests[0].Tools!.Select(tool => tool.Name));
  }

  /// <summary>The provider's instructions still reach the request: the skills listing is the
  ///     one thing a context provider contributes.</summary>
  [Fact]
  public async Task Turn_ProviderInstructions_ReachTheRequest()
  {
    ScriptedProvider provider = new(Result.Success(new ModelResponse("done", [])));
    Agent agent = Build(provider, out _);

    _ = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Assert.Contains("PROVIDER-INSTRUCTIONS", provider.Requests[0].SystemPrompt ?? string.Empty,
        StringComparison.Ordinal);
  }

  /// <summary>A call to a provider's function is refused as an unknown tool and the function
  ///     never runs: the model reads a refusal it can act on, not a result from a tool it was
  ///     never offered.</summary>
  [Fact]
  public async Task Turn_ProviderToolCall_IsRefusedAsUnknownTool_AndTheFunctionNeverRuns()
  {
    ScriptedProvider provider = new(
        Result.Success(new ModelResponse(null, [new ToolCallRequest("c1", "provider_tool", "{}")])),
        Result.Success(new ModelResponse("done", [])));
    Agent agent = Build(provider, out ProbeProvider context);

    _ = await agent.SendMessage("go", ct: TestContext.Current.CancellationToken);

    Message result = Assert.Single(agent.Conversation.Messages, message => message.Role == Role.Tool);
    Assert.Equal("Error [UnknownTool]: Unknown tool: provider_tool.", result.Content);
    Assert.Equal(0, context.Ran);
  }
}
