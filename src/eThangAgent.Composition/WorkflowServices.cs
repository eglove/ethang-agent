using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain.Mcp;
using eThangAgent.Workflow.ACL;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition;

/// <summary>The workflow stack a container resolves: the store, the validator, the graph runner,
///     the session launcher, the change publisher and the capability provider the model calls.
///     <para>THE RUNNER IS RESOLVED THROUGH THE OWNER, NOT REGISTERED AS ONE. A container that
///     owns no run hands its commands over; the app installs a runner that performs them. Both
///     answer <see cref="IWorkflowGraphRunner"/>, so the capability provider is built once and
///     never learns which process it is in.</para>
///     <para>THE PROVIDER'S RUNNER IS A DELEGATE, NOT A RESOLVED INSTANCE. The owner is installed
///     after the container builds - a tab exists only once a session does - so a runner captured
///     at construction would be the handover forever.</para>
///     <para>THE AGENT PROVIDER IS BUILT PER RUN. It holds the run's concurrency gate and the
///     actions its document declares, so two runs of one workflow must not share one.</para>
///     </summary>
public static class WorkflowServices
{
  /// <summary>Registers the workflow stack on <paramref name="services"/>.</summary>
  /// <param name="services">The container being built.</param>
  public static IServiceCollection AddWorkflowServices(this IServiceCollection services)
  {
    ArgumentNullException.ThrowIfNull(services);
    return services
        .AddSingleton<IWorkflowStore>(sp => new SqliteWorkflowStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<IWorkflowReviewStore>(sp => new SqliteWorkflowReviewStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<IWorkflowYamlValidator, DeclarativeWorkflowYamlValidator>()
        .AddSingleton(sp => new SqliteWorkflowCheckpointStore(sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<WorkflowOwnerCarrier>()
        .AddSingleton(sp => new WorkflowHandoverRunner(
            sp.GetRequiredService<IWorkflowStore>(),
            sp.GetRequiredService<IAgentEvents>(),
            Author(sp)))
        .AddSingleton(sp => new DeclarativeWorkflowGraphRunner(
            sp.GetRequiredService<IWorkflowStore>(),
            sp.GetRequiredService<IWorkflowYamlValidator>(),
            sp.GetRequiredService<SqliteWorkflowCheckpointStore>(),
            (runId, definition) => AgentProvider(sp, runId, definition),
            new WorkflowToolInvoker(sp.GetRequiredService<IMcpServerAccess>())))
        // THE PUBLISHER DECORATES THE RUNNER, so every command and every fact passes through one
        // place: a publisher a caller had to remember to notify stops recording the first time a
        // new call site forgets it.
        .AddSingleton(sp => new WorkflowChangePublisher(
            sp.GetRequiredService<DeclarativeWorkflowGraphRunner>(),
            sp.GetRequiredService<IWorkflowStore>(),
            sp.GetRequiredService<IAgentEvents>(),
            Author(sp)))
        .AddSingleton(sp => new WorkflowSessionRunner(
            sp.GetRequiredService<IAgentLaunchCommand>(),
            sp.GetRequiredService<IAgentEvents>(),
            sp.GetRequiredService<IAgentStore>()))
        .AddSingleton<IWorkflowGraphRunner>(sp =>
        {
          WorkflowOwnerCarrier carrier = sp.GetRequiredService<WorkflowOwnerCarrier>();
          OwnedGraphRunner delegator = new(carrier, sp.GetRequiredService<WorkflowHandoverRunner>());
          carrier.DeclareDelegator(delegator);
          return delegator;
        })
        .AddSingleton<IWorkflowSessionRunner>(sp => new OwnedSessionRunner(
            sp.GetRequiredService<WorkflowOwnerCarrier>(),
            sp.GetRequiredService<WorkflowSessionRunner>()))
        .AddSingleton(sp => new WorkflowCapabilityProvider(
            sp.GetRequiredService<IWorkflowStore>(),
            sp.GetRequiredService<IWorkflowYamlValidator>(),
            sp.GetRequiredService<IWorkflowGraphRunner>(),
            sp.GetRequiredService<IWorkflowReviewStore>(),
            () => sp.GetRequiredService<RootSessionIdentity>().Id?.ToString(),
            () => DateTimeOffset.UtcNow));
  }

  /// <summary>The agent a workflow fact is attributed to: the ambient child run when one is
  ///     writing, else the root session.</summary>
  /// <param name="sp">The container.</param>
  private static Func<AgentId> Author(IServiceProvider sp) =>
      () => AgentRunLoop.RunningChild?.Id
          ?? sp.GetRequiredService<RootSessionIdentity>().Id
          ?? AgentId.NewId();

  /// <summary>The agent provider one run is built against: the run's own concurrency gate, the
  ///     actions its document declares, and the completion gate the host wired.
  ///     <para>THE DOCUMENT IS READ, NOT RE-PARSED. The validator produces the shape, and the
  ///     shape is what resolves an agent name back to the action id that declared it.</para>
  ///     <para>THE GATE IS OWNED BY THE PROVIDER for the run's lifetime, which is why it is
  ///     created here rather than resolved: one run, one limit.</para>
  ///     </summary>
  /// <param name="sp">The container.</param>
  /// <param name="runId">The run being built.</param>
  /// <param name="definition">The definition it executes.</param>
  private static SessionResponseAgentProvider AgentProvider(IServiceProvider sp, int runId,
      WorkflowDefinition definition)
  {
    ArgumentNullException.ThrowIfNull(definition);
    WorkflowShape shape = sp.GetRequiredService<IWorkflowYamlValidator>().Validate(definition.Yaml)
        is { IsSuccess: true } report ? report.Value.Shape : WorkflowShape.Empty;
    IReadOnlyList<DeclaredAction> actions = [.. shape.Nodes
        .Select(node => new DeclaredAction(node.ActionId, node.Kind, node.Position, node.AgentName,
            node.Reachable))];
    return new SessionResponseAgentProvider(
        sp.GetRequiredService<IWorkflowSessionRunner>(),
        null,
        definition.MaxConcurrency,
        actions,
        sp.GetService<IWorkflowCompletionGate>(),
        definition.Name,
        runId);
  }

  /// <summary>The graph runner a container uses: the installed owner's when one is installed, the
  ///     handover otherwise.
  ///     <para>RESOLVED PER CALL, because the owner is installed after the container builds.
  ///     </para></summary>
  /// <param name="carrier">The owner this container has, if any.</param>
  /// <param name="handover">The runner that publishes commands for the owner to perform.</param>
  private sealed class OwnedGraphRunner(WorkflowOwnerCarrier carrier,
      IWorkflowGraphRunner handover) : IWorkflowGraphRunner
  {
    private IWorkflowGraphRunner Current => carrier.Owner?.Runner ?? handover;

    public Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default) =>
        Current.StartAsync(runId, ct);

    public Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default) =>
        Current.ResumeAsync(runId, ct);

    public Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
        Current.PauseAsync(runId, ct);

    public Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
        Current.CancelAsync(runId, ct);

    public IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId, CancellationToken ct = default) =>
        Current.EventsAsync(runId, ct);
  }

  /// <summary>The session launcher a container uses: the installed owner's when one is installed,
  ///     this container's own session-request launcher otherwise.</summary>
  /// <param name="carrier">The owner this container has, if any.</param>
  /// <param name="fallback">The launcher this container uses when it owns no run.</param>
  private sealed class OwnedSessionRunner(WorkflowOwnerCarrier carrier,
      IWorkflowSessionRunner fallback) : IWorkflowSessionRunner
  {
    public Task<Result<WorkflowSessionOutcome>> RunAsync(WorkflowSessionRequest request,
        CancellationToken ct = default) =>
        (carrier.Owner?.Sessions ?? fallback).RunAsync(request, ct);
  }
}
