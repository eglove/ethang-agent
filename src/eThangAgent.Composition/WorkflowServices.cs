using eThangAgent.AgentDomain;
using eThangAgent.FileSystem.ACL;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.Workflow.ACL;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition;

/// <summary>The workflow stack a container resolves: the store, the script validator, the script
///     runner, the session launcher, the change publisher and the capability provider the model
///     calls.
///     <para>THE RUNNER IS RESOLVED THROUGH THE OWNER, NOT REGISTERED AS ONE. A container that
///     owns no run hands its commands over; the app installs a runner that performs them. Both
///     answer <see cref="IWorkflowGraphRunner"/>, so the capability provider is built once and
///     never learns which process it is in.</para>
///     <para>THE PROVIDER'S RUNNER IS A DELEGATE, NOT A RESOLVED INSTANCE. The owner is installed
///     after the container builds - a tab exists only once a session does - so a runner captured
///     at construction would be the handover forever.</para>
///     <para>THE SCRIPT RUNNER IS BUILT PER RESOLUTION, NOT AS A SINGLETON. It holds no run state
///     of its own that a second resolution would duplicate: its driven-run map is per instance,
///     so a singleton is what keeps two drivers of one run from both believing they are the
///     first.</para></summary>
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
        // THE VALIDATOR COMPILES AGAINST THE WORKFLOW GLOBALS, so a script calling Workflow
        // validates against the same surface its execution provides. The container's engine is
        // the exec tool's, whose globals carry no Workflow member, so it is widened here rather
        // than handed over as-is.
        .AddSingleton<IWorkflowScriptValidator>(sp => new ScriptWorkflowValidator(
            sp.GetRequiredService<IExecEngine>() is CSharpScriptExecEngine engine
                ? engine.WithGlobals(static context => context.Default(), typeof(WorkflowScriptGlobals))
                : sp.GetRequiredService<IExecEngine>()))
        .AddSingleton<WorkflowOwnerCarrier>()
        .AddSingleton<IWorkflowScriptSource, DirectoryWorkflowScriptSource>()
        .AddSingleton(new ResolvedWorkflowDirectories([]))
        .AddSingleton(sp => new WorkflowHandoverRunner(
            sp.GetRequiredService<IWorkflowStore>(),
            sp.GetRequiredService<IAgentEvents>(),
            Author(sp)))
        .AddSingleton(sp => new WorkflowScriptRunner(
            sp.GetRequiredService<IWorkflowStore>(),
            sp.GetRequiredService<IExecEngine>(),
            sp.GetRequiredService<IWorkflowSessionRunner>()))
        // THE PUBLISHER DECORATES THE RUNNER, so every command and every fact passes through one
        // place: a publisher a caller had to remember to notify stops recording the first time a
        // new call site forgets it.
        .AddSingleton(sp => new WorkflowChangePublisher(
            sp.GetRequiredService<WorkflowScriptRunner>(),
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
        // THE SCRIPT LOCATOR ANSWERS TWO QUESTIONS FOR THE PROVIDER: what the configured
        // directories hold, and whether a path may be started. Both read the workspace's own
        // root and its resolved directory list PER CALL, so a settings change takes effect on
        // the next scan rather than at the next restart.
        .AddSingleton(sp => new WorkflowScriptCatalogService(
            sp.GetRequiredService<IWorkflowScriptSource>(),
            sp.GetRequiredService<IWorkflowScriptValidator>(),
            sp.GetRequiredService<IWorkflowStore>()))
        .AddSingleton(sp => new WorkflowScriptLocator(
            sp.GetRequiredService<WorkflowScriptCatalogService>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot,
            () => sp.GetRequiredService<ResolvedWorkflowDirectories>().List))
        .AddSingleton(sp => new WorkflowCapabilityProvider(
            sp.GetRequiredService<IWorkflowStore>(),
            sp.GetRequiredService<IWorkflowScriptValidator>(),
            sp.GetRequiredService<IWorkflowGraphRunner>(),
            sp.GetRequiredService<IWorkflowReviewStore>(),
            () => sp.GetRequiredService<RootSessionIdentity>().Id?.ToString(),
            () => DateTimeOffset.UtcNow,
            sp.GetRequiredService<WorkflowScriptLocator>(),
            // LIVENESS IS THE RUNNER'S OWN ANSWER, not a status column's: only the process that
            // would drive a run knows whether anything is driving it.
            sp.GetRequiredService<WorkflowScriptRunner>()));
  }

  /// <summary>The agent a workflow fact is attributed to: the ambient child run when one is
  ///     writing, else the root session.</summary>
  /// <param name="sp">The container.</param>
  private static Func<AgentId> Author(IServiceProvider sp) =>
      () => AgentRunLoop.RunningChild?.Id
          ?? sp.GetRequiredService<RootSessionIdentity>().Id
          ?? AgentId.NewId();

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
