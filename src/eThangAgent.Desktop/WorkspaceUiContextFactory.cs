using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop;

/// <summary>Builds the seams a workspace's own UI is handed.
///     <para>THE SAME SERVICES THE DESKTOP'S OWN VIEWS READ. The context is resolved from
///     the workspace's own composition - the one built over the shared app database and the
///     workspace root before any agent exists - so a UI reads the workspace exactly as the
///     Files, Git, Ledger, Workflows and Database views do.</para>
///     <para>THE CONTAINER IS HANDED TO THE CONTEXT, which disposes it when the tab goes
///     away: a UI that closes takes the services it read with it.</para></summary>
internal static class WorkspaceUiContextFactory
{
  /// <summary>Resolves the seams for one workspace.</summary>
  /// <param name="settings">The host settings the vendor catalogs are wired from.</param>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="database">The shared app database.</param>
  /// <returns>The context, or why the workspace's services could not be built.</returns>
  internal static Result<WorkspaceUiContext> Create(AgentSettings settings, string workspaceRoot,
      AppDatabase database)
  {
    ArgumentNullException.ThrowIfNull(settings);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(database);

    try
    {
      WorkspaceServices services = WorkspaceComposition.CreateWorkspace(settings, workspaceRoot,
          database);
      IServiceProvider provider = services.Provider;
      // Named decision (CA2000): the context owns the container and the view-model disposes it
      // when the UI tab goes away.
#pragma warning disable CA2000 // the context owns the container it is handed
      return Result.Success(new WorkspaceUiContext
      {
        WorkspaceRoot = services.WorkspaceRoot,
        WorkspaceId = services.WorkspaceId,
        Git = provider.GetRequiredService<IGitRepositoryAccess>(),
        Ledger = provider.GetRequiredService<IExperimentLedgerAccess>(),
        Workflows = provider.GetRequiredService<IWorkflowStore>(),
        Database = provider.GetRequiredService<ISelfDatabaseAccess>(),
        State = provider.GetRequiredService<IStateStore>(),
        Usage = provider.GetRequiredService<IUsageQueries>(),
        Owner = services,
      });
#pragma warning restore CA2000
    }
    catch (InvalidOperationException ex)
    {
      return Result.Failure<WorkspaceUiContext>(new DomainError("UiServicesUnavailable",
          ex.Message));
    }
  }
}
