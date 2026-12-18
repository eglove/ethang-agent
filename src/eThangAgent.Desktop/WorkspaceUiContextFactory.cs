using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.FileSystem.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Desktop;

/// <summary>The seams a workspace's own UI is handed.
///     <para>THE SAME SERVICES THE DESKTOP'S OWN VIEWS READ. The context is resolved from
///     the workspace's own composition - the one built over the shared app database and the
///     workspace root before any agent exists - so a UI reads and writes the workspace exactly
///     as the Files, Git, Ledger, Workflows and Database views do.</para>
///     <para>THE ACTING SEAMS COME FROM THE SHELL, NOT THE CONTAINER: only the window can
///     launch a session or drive a workflow run, so the host supplies them and the UI reaches
///     the desktop's own launch path with no HTTP surface between them.</para>
///     <para>THE CONTAINER IS HANDED TO THE CONTEXT, which disposes it when the tab goes
///     away: a UI that closes takes the services it read with it.</para></summary>
internal static class WorkspaceUiContextFactory
{
  /// <summary>Resolves the seams for one workspace.</summary>
  /// <param name="settings">The host settings the vendor catalogs are wired from.</param>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="database">The shared app database.</param>
  /// <param name="host">The shell's acting seams, or null when this host offers none.</param>
  /// <returns>The context, or why the workspace's services could not be built.</returns>
  internal static Result<WorkspaceUiContext> Create(AgentSettings settings, string workspaceRoot,
      AppDatabase database, IWorkspaceUiHost? host)
  {
    ArgumentNullException.ThrowIfNull(settings);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(database);

    if (host is null)
    {
      return Result.Failure<WorkspaceUiContext>(new DomainError("UiServicesUnavailable",
          "this host offers the workspace UI no agent or workflow seams."));
    }

    try
    {
      WorkspaceServices services = WorkspaceComposition.CreateWorkspace(settings, workspaceRoot,
          database);
      IServiceProvider provider = services.Provider;
      DirectFileSystemAccess files = provider.GetRequiredService<DirectFileSystemAccess>();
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
        WorkflowRuns = host.WorkflowRuns,
        Database = provider.GetRequiredService<ISelfDatabaseAccess>(),
        State = provider.GetRequiredService<IStateStore>(),
        Usage = provider.GetRequiredService<IUsageQueries>(),
        Files = files,
        FileWrites = files,
        FileEdits = files,
        Agents = host.Agents,
        AgentTurns = host.AgentTurns,
        Navigation = host.Navigation,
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

/// <summary>Where the shell installs its workspace UI host, and where the context factory reads
///     it.
///     <para>LATE-BOUND ON PURPOSE. The window builds the UI's view-model before the shell that
///     owns the launch path exists, and resolves the context only when the UI tab is first
///     opened - so the carrier is filled in between, and a UI that is never opened reads
///     nothing.</para></summary>
internal sealed class WorkspaceUiHostCarrier
{
  private volatile IWorkspaceUiHost? _host;

  /// <summary>The installed host, or null before the shell is built.</summary>
  internal IWorkspaceUiHost? Host => _host;

  /// <summary>Installs the shell's host.</summary>
  /// <param name="host">The seams the workspace UI acts through.</param>
  internal void Install(IWorkspaceUiHost host)
  {
    ArgumentNullException.ThrowIfNull(host);
    _host = host;
  }
}
