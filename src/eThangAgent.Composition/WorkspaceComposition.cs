using eThangAgent.AgentDomain;
using eThangAgent.AgentInfrastructure;
using eThangAgent.CapabilityDomain;
using eThangAgent.Documents.ACL;
using eThangAgent.FileSystem.ACL;
using eThangAgent.Mcp.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.PDF.ACL;
using eThangAgent.Presentation.ACL;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Mcp;
using eThangAgent.Windows.ACL;
using eThangAgent.Workflow.ACL;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition;

/// <summary>One workspace's own services, alive before any agent exists: the seams the shell's
///     workspace views and dialogs read (git, workflows, the ledger, MCP servers, usage,
///     model catalogs, preferences) over the shared app database and the workspace root.
///     <para>Nothing here belongs to an agent: no conversation, no host process, no tool
///     surface. Disposing it releases every singleton it built, the change signal's connection
///     included.</para></summary>
public sealed class WorkspaceServices(IServiceProvider provider, string workspaceId, string workspaceRoot)
    : IAsyncDisposable
{
  private readonly ServiceProvider _provider = provider as ServiceProvider
      ?? throw new ArgumentException("the workspace container must be a ServiceProvider", nameof(provider));

  /// <summary>The container the workspace's seams resolve from.</summary>
  public IServiceProvider Provider => _provider;

  /// <summary>The stable identity every durable row of this workspace keys on.</summary>
  public string WorkspaceId { get; } = workspaceId;

  /// <summary>The workspace directory the seams are rooted at.</summary>
  public string WorkspaceRoot { get; } = workspaceRoot;

  /// <inheritdoc />
  public ValueTask DisposeAsync() => _provider.DisposeAsync();
}

/// <summary>The composition of one workspace's services, without an agent session.
///     <para>THE SAME CONCRETE SEAMS THE SESSION CONTAINER REGISTERS, over the same shared
///     database and workspace identity, so a workspace view reads exactly what an agent's
///     session would read.</para>
///     <para>A VENDOR WITH NO CREDENTIAL HAS NO CATALOG: the model search offers only the
///     vendors the user configured, and the resolver reports the rest as not configured
///     rather than failing the container build.</para></summary>
public static class WorkspaceComposition
{
  /// <summary>Builds one workspace's services over the shared app database.</summary>
  /// <param name="settings">The host settings the vendor catalogs are wired from.</param>
  /// <param name="workspaceRoot">The workspace directory.</param>
  /// <param name="database">The shared app database, or null for the app-owned default.</param>
  public static WorkspaceServices CreateWorkspace(AgentSettings settings, string workspaceRoot,
      AppDatabase? database = null)
  {
    ArgumentNullException.ThrowIfNull(settings);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    string full = Path.GetFullPath(workspaceRoot);
    string workspaceId = WorkspaceIdentity.For(full);
    ServiceProvider provider = new ServiceCollection()
        .AddEThangAgentWorkspace(settings, workspaceId, full, database)
        .BuildServiceProvider();
    return new WorkspaceServices(provider, workspaceId, full);
  }

  /// <summary>Registers one workspace's services on <paramref name="services"/>.</summary>
  /// <param name="services">The collection being built.</param>
  /// <param name="settings">The host settings the vendor catalogs are wired from.</param>
  /// <param name="workspaceId">The stable workspace identity.</param>
  /// <param name="workspaceRoot">The workspace directory.</param>
  /// <param name="database">The shared app database, or null for the app-owned default.</param>
  public static IServiceCollection AddEThangAgentWorkspace(this IServiceCollection services,
      AgentSettings settings, string workspaceId, string workspaceRoot, AppDatabase? database = null)
  {
    ArgumentNullException.ThrowIfNull(services);
    ArgumentNullException.ThrowIfNull(settings);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

    AppDatabase db = database ?? new AppDatabase();
    IServiceCollection wired = services
        .AddSingleton(db)
        .AddSingleton<IWorkspaceContext>(new FixedWorkspaceContext(workspaceId, workspaceRoot))
        .AddSingleton<IAppPreferenceStore>(sp => new SqliteAppPreferenceStore(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<IApiKeyProtector>(_ => OperatingSystem.IsWindows()
            ? new DpapiKeyProtector()
            : throw new PlatformNotSupportedException("stored secrets require Windows DPAPI"))
        .AddSingleton<IModelCatalogCache>(sp => new SqliteModelCatalogCache(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<IStateStore, SqliteStateStore>()
        // PER VIEW, NOT PER CONTAINER: a view disposes the signal it owns, and the window rebuilds
        // its workbench over these same services when an agent opens or closes - a shared signal
        // would be disposed by the first workbench and leave every later one reading nothing.
        .AddTransient<IChangeSignal>(sp => new SqliteChangeSignal(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<IWorkflowStore>(sp => new SqliteWorkflowStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<IExperimentLedgerAccess>(sp => new StateExperimentLedgerAccess(
            sp.GetRequiredService<IStateStore>(),
            sp.GetRequiredService<IWorkspaceContext>()))
        .AddSingleton<DirectGitAccess>()
        .AddSingleton<IGitQueryAccess>(sp => sp.GetRequiredService<DirectGitAccess>())
        .AddSingleton<LibGit2RepositoryAccess>()
        .AddSingleton<IGitRepositoryAccess>(sp => sp.GetRequiredService<LibGit2RepositoryAccess>())
        // THE FILES VIEW READS BEFORE ANY AGENT EXISTS: the workspace's own services carry the
        // file-reading, search, and document seams, so the tree, the search box, and every
        // viewer work with no session open.
        .AddSingleton<ITextConventionPolicy>(sp =>
            new EditorConfigTextConventionPolicy(sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot))
        .AddSingleton(sp => new DirectFileSystemAccess(sp.GetRequiredService<ITextConventionPolicy>()))
        .AddSingleton<IFileSystemAccess>(sp => sp.GetRequiredService<DirectFileSystemAccess>())
        .AddSingleton<IFileWriteAccess>(sp => sp.GetRequiredService<DirectFileSystemAccess>())
        .AddSingleton<IFileEditAccess>(sp => sp.GetRequiredService<DirectFileSystemAccess>())
        .AddSingleton<IFileSearchAccess, DirectFileSearchAccess>()
        .AddSingleton<IContentSearchAccess, DirectContentSearchAccess>()
        .AddSingleton<IDocxAccess, DirectDocxAccess>()
        .AddSingleton<IPdfAccess, DirectPdfAccess>()
        .AddSingleton<IPptxAccess, DirectPptxAccess>()
        .AddSingleton<IMcpServerStore>(sp => new SqliteMcpServerStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IApiKeyProtector>()))
        .AddSingleton<IMcpClientSessionPool, SdkMcpClientSessionFactory>()
        .AddSingleton<IMcpServerAccessProvider, McpServerAccessProvider>()
        .AddSingleton(sp => sp.GetRequiredService<IMcpServerAccessProvider>()
            .ForWorkspace(sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<IUsageQueries, SqliteUsageQueries>()
        .AddSingleton<IBackgroundAgentLinks, SqliteBackgroundAgentLinks>()
        // The Database view reads the app's own database through the same read-only seam the
        // db_query tool uses, so the view works with no agent open and has no write path.
        .AddSingleton<ISelfDatabaseAccess, SqliteSelfDatabaseAccess>()
        .AddSingleton<IAgentEvents>(_ => new InProcessAgentEvents())
        .AddSingleton<SessionModelPreferences>()
        // The exec engine is the workflow script validator's compiler: validation reads the
        // compilation's diagnostics and never runs a script, so an empty capability registry
        // is all the engine needs here.
        .AddSingleton<IExecEngine>(sp => new CSharpScriptExecEngine(
            CapabilityRegistry.Create([]),
            () => sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot))
        .AddSingleton<IWorkflowScriptSource, DirectoryWorkflowScriptSource>()
        .AddSingleton<IWorkflowScriptValidator>(sp => new ScriptWorkflowValidator(
            sp.GetRequiredService<IExecEngine>()))
        .AddSingleton(new ResolvedWorkflowDirectories([]))
        .AddSingleton(sp => new WorkflowScriptCatalogService(
            sp.GetRequiredService<IWorkflowScriptSource>(),
            sp.GetRequiredService<IWorkflowScriptValidator>(),
            sp.GetRequiredService<IWorkflowStore>()))
        .AddSingleton(sp => new WorkflowScriptLocator(
            sp.GetRequiredService<WorkflowScriptCatalogService>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot,
            () => sp.GetRequiredService<ResolvedWorkflowDirectories>().List));

    // A vendor's transport and catalog exist only when its credential does: the model search
    // offers what the user configured and reports the rest as not configured.
    if (settings.HasOpenRouter)
    {
      wired = AgentComposition.AddOpenRouterModelServices(
          AgentComposition.AddOpenRouterTransport(wired, settings));
    }

    wired = AgentComposition.AddCloudflareModelServices(
        AgentComposition.AddCloudflareTransport(wired, settings));
    wired = AgentComposition.AddLocalModelServices(
        AgentComposition.AddLocalTransport(wired, settings), settings);
    return wired.AddSingleton<IModelProviderResolver, ProviderResolver>();
  }
}
