using System.Diagnostics;
using System.Globalization;
using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Local.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Evals;

/// <summary>What one arm run cost: wall time, tool calls made, and the failure that stopped it.</summary>
/// <param name="WallSeconds">How long the run took.</param>
/// <param name="ToolCalls">How many tool calls the model made.</param>
/// <param name="Error">The run's failure, or null when it completed.</param>
internal sealed record ArmOutcome(double WallSeconds, int ToolCalls, string? Error);

/// <summary>The settings every arm of one run shares: the server, the model, the sampling, and
///     the deadline.</summary>
/// <param name="BaseUrl">The local model server's address.</param>
/// <param name="Model">The model under test.</param>
/// <param name="Temperature">The sampling temperature every arm shares.</param>
/// <param name="Seed">The sampling seed every arm shares.</param>
/// <param name="BudgetSeconds">The run's deadline.</param>
internal sealed record BenchRun(string BaseUrl, string Model, float Temperature, int Seed, int BudgetSeconds);

/// <summary>The three levels of harness a task is run under.
///     <para><see cref="ChatOnly"/> is the model alone: the prompt, no tools, one answer.
///     <see cref="Minimal"/> is a bare agent loop over the harness's own tool implementations -
///     read, write, edit, find_files and exec - with a one-line system prompt and none of the
///     harness's scaffolding: no skills, no gates, no context management, no state or
///     workflows. <see cref="Full"/> is the harness unchanged.</para></summary>
internal static class BenchArms
{
  /// <summary>The model alone, with no tools.</summary>
  public const string ChatOnly = "chat-only";

  /// <summary>A bare loop with the core tools and a one-line prompt.</summary>
  public const string Minimal = "minimal";

  /// <summary>The harness unchanged.</summary>
  public const string Full = "full";

  /// <summary>Every arm, in the order a run reports them.</summary>
  public static IReadOnlyList<string> All { get; } = [ChatOnly, Minimal, Full];

  /// <summary>The one line a minimal arm is told.</summary>
  private const string MinimalSystemPrompt =
      "You are a coding agent working in a workspace. Use the tools to complete the user's task.";

  /// <summary>The tools a minimal arm is given.</summary>
  private static readonly string[] MinimalTools = ["read", "write", "edit", "find_files", "exec"];

  /// <summary>Runs one arm on one task in <paramref name="workspacePath"/>.</summary>
  /// <param name="arm">The arm's name.</param>
  /// <param name="prompt">The task's prompt.</param>
  /// <param name="workspacePath">The seeded workspace.</param>
  /// <param name="settings">The eval settings, carrying the local server address.</param>
  /// <param name="database">The eval's own app database.</param>
  /// <param name="run">The settings every arm of this run shares.</param>
  public static Task<ArmOutcome> RunAsync(string arm, string prompt, string workspacePath,
      AgentSettings settings, AppDatabase database, BenchRun run) => arm switch
      {
        ChatOnly => ChatOnlyAsync(prompt, run),
        Minimal => MinimalAsync(prompt, workspacePath, settings, database, run),
        Full => FullAsync(prompt, workspacePath, settings, database, run),
        _ => throw new ArgumentOutOfRangeException(nameof(arm), arm, "Unknown arm."),
      };

  /// <summary>The model alone: one call, no tools.</summary>
  private static async Task<ArmOutcome> ChatOnlyAsync(string prompt, BenchRun run)
  {
    using HttpClient http = new();
    LocalModelProvider provider = new(http, new LocalServerConfiguration(run.BaseUrl));
    ModelConfig config = Config(run);
    ModelRequest request = new([new Message(Role.User, prompt, DateTimeOffset.UtcNow)]);
    using CancellationTokenSource budget = new(TimeSpan.FromSeconds(run.BudgetSeconds));
    Stopwatch clock = Stopwatch.StartNew();
    try
    {
      Result<ModelResponse> response = await provider.SendAsync(config, request, budget.Token).ConfigureAwait(false);
      return new ArmOutcome(clock.Elapsed.TotalSeconds, 0, response.IsSuccess ? null : response.Error.Message);
    }
    catch (OperationCanceledException)
    {
      return new ArmOutcome(clock.Elapsed.TotalSeconds, 0,
          string.Create(CultureInfo.InvariantCulture, $"budget exhausted after {run.BudgetSeconds}s"));
    }
  }

  /// <summary>A bare agent loop: the core tools, a one-line prompt, no scaffolding.</summary>
  private static async Task<ArmOutcome> MinimalAsync(string prompt, string workspacePath,
      AgentSettings settings, AppDatabase database, BenchRun run)
  {
    ModelConfig config = Config(run);
    AgentHostOptions host = new(
        new FixedWorkspaceContext(WorkspaceIdentity.For(workspacePath), workspacePath),
        new WorkspacePathResolver(workspacePath));
    ServiceCollection services = new();
    _ = services.AddEThangAgentCore(settings, Providers.Local, config, host, database);
    await using ServiceProvider provider = services.BuildServiceProvider();
    ICapabilityRegistry registry = provider.GetRequiredService<ICapabilityRegistry>();
    List<ITool> tools = [];
    foreach (string name in MinimalTools)
    {
      Result<ResolvedCapability> resolved = registry.Resolve(name);
      if (resolved.IsSuccess)
      {
        tools.Add(new CapabilityTool(registry, resolved.Value.Action));
      }
    }

    using ChatClientAdapter client = new(provider.GetRequiredService<IModelProvider>(), config);
    AIAgent agent = ChatClientAgentFactory.Create(client, "minimal", tools);
    using CancellationTokenSource budget = new(TimeSpan.FromSeconds(run.BudgetSeconds));
    Stopwatch clock = Stopwatch.StartNew();
    int toolCalls = 0;
    try
    {
      Microsoft.Agents.AI.AgentSession session = await agent.CreateSessionAsync(budget.Token).ConfigureAwait(false);
      await foreach (AgentResponseUpdate update in agent.RunStreamingAsync(
          [new ChatMessage(ChatRole.System, MinimalSystemPrompt), new ChatMessage(ChatRole.User, prompt)],
          session, cancellationToken: budget.Token).ConfigureAwait(false))
      {
        toolCalls += update.Contents.OfType<FunctionCallContent>().Count();
      }

      return new ArmOutcome(clock.Elapsed.TotalSeconds, toolCalls, null);
    }
    catch (OperationCanceledException)
    {
      return new ArmOutcome(clock.Elapsed.TotalSeconds, toolCalls,
          string.Create(CultureInfo.InvariantCulture, $"budget exhausted after {run.BudgetSeconds}s"));
    }
    // Named decision (CA1031): one arm's fault is a per-run report, never a run abort.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      return new ArmOutcome(clock.Elapsed.TotalSeconds, toolCalls, ex.Message);
    }
#pragma warning restore CA1031 // Do not catch general exception types
  }

  /// <summary>The harness unchanged.</summary>
  private static async Task<ArmOutcome> FullAsync(string prompt, string workspacePath,
      AgentSettings settings, AppDatabase database, BenchRun run)
  {
    SessionOutcome outcome = await SessionRunner.RunAsync(workspacePath, prompt, settings, database,
        new SessionRequest(run.Model, run.BudgetSeconds, run.Temperature, run.Seed)).ConfigureAwait(false);
    return new ArmOutcome(outcome.WallSeconds, outcome.ToolCalls, outcome.Error);
  }

  /// <summary>The model config every arm builds its request from.</summary>
  private static ModelConfig Config(BenchRun run)
  {
    Result<ModelConfig> created = ModelConfig.Create(run.Model, 1024, run.Temperature, contextWindow: null, seed: run.Seed);
    return created.IsSuccess
        ? created.Value
        : throw new InvalidOperationException($"the model config was refused: {created.Error.Message}");
  }
}
