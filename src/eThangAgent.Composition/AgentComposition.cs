using System.Collections.Concurrent;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.AgentInfrastructure;
using eThangAgent.CapabilityDomain;
using eThangAgent.Cloudflare.ACL;
using eThangAgent.ComputerUse.ACL;
using eThangAgent.ConversationDomain;
using eThangAgent.Documents.ACL;
using eThangAgent.FileSystem.ACL;
using eThangAgent.ImageComposition.ACL;
using eThangAgent.Mcp.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;
using eThangAgent.PDF.ACL;
using eThangAgent.PlanDomain;
using eThangAgent.Presentation.ACL;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.FileClaims;
using eThangAgent.ToolDomain.Lsp;
using eThangAgent.ToolDomain.Mcp;
using eThangAgent.ToolDomain.Verification;
using eThangAgent.Transport.ACL;
using eThangAgent.Vision.ACL;
using eThangAgent.Web.ACL;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using LspAdvisoryDiagnosticsAccess = eThangAgent.Lsp.ACL.LspAdvisoryDiagnosticsAccess;
using LspDaemonExePathOverride = eThangAgent.Lsp.ACL.LspDaemonExePathOverride;
using LspDaemonHost = eThangAgent.Lsp.ACL.LspDaemonHost;
using LspDaemonSymbolAccess = eThangAgent.Lsp.ACL.LspDaemonSymbolAccess;
using LspPipeClaimGate = eThangAgent.Lsp.ACL.LspPipeClaimGate;

namespace eThangAgent.Composition;

/// <summary>The optional per-container overrides a host may supply to
///     <see cref="AgentComposition.AddEThangAgentCore"/> beyond the shared database: a
///     conversation seed, a process-wide mailbox locator, and the computer-use access
///     provider. Grouped so the composition entry point keeps a readable parameter list;
///     every member is optional and its absence preserves the single-session default.</summary>
public sealed record CompositionOverrides
{
  /// <summary>Messages the session conversation starts from.</summary>
  public IEnumerable<Message>? ConversationSeed { get; init; }

  /// <summary>The computer-use access provider; null disables the computer tool.</summary>
  public IComputerAccessProvider? ComputerAccessProvider { get; init; }

  /// <summary>Where the out-of-process conversation host executable lives; null uses the
  ///     default resolution (the repo's live build output, else the copy shipped next to
  ///     the app). A host that cannot be started is a NAMED failure, and this seam is how
  ///     a host points the supervisor at a different executable - or a test points it at
  ///     a missing one to pin the named-failure contract.</summary>
  public Func<string>? HostExePath { get; init; }
}

public static class AgentComposition
{
  /// <summary>Registers every host-agnostic piece of the agent: the selected AI
  ///     provider's ACL, the platform ACLs, the agent loop, capability registry,
  ///     stores, nudge policy, system prompts, and session lifecycle. Frontends supply
  ///     exactly three decisions via AgentHostOptions. Registration order and lifetimes
  ///     mirror the CLI composition root this replaces.
  ///     <paramref name="database"/> lets multi-session hosts share ONE app database;
  ///     when omitted each container constructs its own (single-session hosts).
  ///     <paramref name="overrides"/> carries the remaining optional per-container knobs.</summary>
  /// <exception cref="ArgumentException">providerName is not a known provider id.</exception>
  /// <exception cref="InvalidOperationException">the selected provider has no configured API key.</exception>
  public static IServiceCollection AddEThangAgentCore(this IServiceCollection services,
      AgentSettings settings, string providerName, ModelConfig defaultModel, AgentHostOptions host,
      AppDatabase? database = null, CompositionOverrides? overrides = null)
  {
    CompositionOverrides knobs = overrides ?? new CompositionOverrides();
    IEnumerable<Message>? conversationSeed = knobs.ConversationSeed;
    IComputerAccessProvider? computerAccessProvider = knobs.ComputerAccessProvider;
    ArgumentNullException.ThrowIfNull(settings);
    ArgumentNullException.ThrowIfNull(defaultModel);
    ArgumentNullException.ThrowIfNull(host);
    // THE GUARD IS OVER THE PROVIDERS THIS COMPOSITION WIRES, not over every id the vendor
    // vocabulary knows: an id that is known but has no transport registered here would otherwise
    // pass this check and throw from a provider switch below, which reports the wrong fault.
    if (!WiredProviders.Contains(providerName))
    {
      throw new ArgumentException(
          $"Unknown provider '{providerName}'. Known providers: "
          + $"{string.Join(", ", WiredProviders)}.",
          nameof(providerName));
    }

    // Registration ORDER is the contract: each group below appends its registrations in
    // the exact sequence the single chain used, so DI resolution order and lifetimes stay
    // identical to the one-chain form this replaced.
    IServiceCollection wired = AddPlatformServices(services, settings, providerName, defaultModel, conversationSeed);
    wired = AddAgentTools(wired, settings);
    wired = AddPersistenceServices(wired, host, database);
    wired = AddSkillServices(wired, settings);
    wired = AddMailboxServices(wired);
    wired = AddModelServices(wired, providerName);
    wired = AddAgentRunServices(wired);
    wired = AddCapabilityServices(wired);
    wired = AddCapabilityRegistry(wired);
    wired = AddExecAndLoopRegistry(wired);
    wired = AddSystemPrompts(wired, host);
    wired = AddRootAgentServices(wired, settings, providerName, defaultModel, computerAccessProvider);
    wired = AddVerificationServices(wired, settings);

    // ONE way to run (spec D6/D7): every conversation gets its own out-of-process host,
    // supervised by RemoteHostSupervisor and driven through the wire runtime. There is no
    // in-process production path and no toggle — AddInProcessAgentRuntime exists only for
    // test hosts that drive this composition without a ChildHost.
    wired = AddRemoteHostServices(wired, settings, knobs.HostExePath);

    return wired;
  }

  /// <summary>The selected provider's transport, the conversation, and the platform ACLs
  ///     (file system, file search, git, worktrees, exec, web, skill registry, documents).
  ///     Registered first: every later group resolves these seams.</summary>
  private static IServiceCollection AddPlatformServices(IServiceCollection services, AgentSettings settings,
      string providerName, ModelConfig defaultModel, IEnumerable<Message>? conversationSeed)
  {
    IServiceCollection wired = AddProviderServices(services, settings, providerName)
        .AddSingleton(defaultModel)
        // Seed hydrates a resumed session's transcript; a fresh session passes null
        // and starts from an empty conversation.
        .AddSingleton(_ => new Conversation(conversationSeed))
        .AddSingleton<IConversationRepository, InMemoryConversationRepository>()
        // The line-ending policy is workspace-scoped: it resolves the project convention for
        // a write by walking outward from the file's own directory, and the workspace root is
        // the anchor (the same identity seam state keys and plans scope to).
        .AddSingleton<ITextConventionPolicy>(sp =>
            new EditorConfigTextConventionPolicy(sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot))
        .AddSingleton(sp => new DirectFileSystemAccess(sp.GetRequiredService<ITextConventionPolicy>()))
        .AddSingleton<IFileSystemAccess>(sp => sp.GetRequiredService<DirectFileSystemAccess>())
        .AddSingleton<IFileSearchAccess, DirectFileSearchAccess>()
        .AddSingleton<IFileWriteAccess>(sp => sp.GetRequiredService<DirectFileSystemAccess>())
        .AddSingleton<IFileEditAccess>(sp => sp.GetRequiredService<DirectFileSystemAccess>())
        // The session's one image store: an image any producer made - a server-side tool's
        // artifact, a computer screenshot - is persisted under the OS temp directory, one folder
        // per session, so the model can read_image it on a later turn. It is scratch, never a
        // workspace file and never a database row.
        .AddSingleton<IImageStore>(sp => new SessionImageStore(
            sp.GetRequiredService<RootSessionIdentity>().Id?.ToString()))

        .AddSingleton<DirectGitAccess>()
        .AddSingleton<IGitQueryAccess>(sp => sp.GetRequiredService<DirectGitAccess>())
        .AddSingleton<IGitCommitAccess>(sp => sp.GetRequiredService<DirectGitAccess>())
        // Issue #10 (design D6): GitHub access drives the gh CLI as a subprocess, so the
        // harness stores no GitHub credentials of its own. The exe resolvers are
        // process-cached lazily, so an uninstalled CLI costs one PATH probe, not one per poll.
        .AddSingleton<IGitHubAccess>(_ => GhCliAccess.CreateForProcess())
        .AddSingleton<GitWorktreeAccess>()
        .AddSingleton<IGitWorktreeAccess>(sp => sp.GetRequiredService<GitWorktreeAccess>())
        .AddSingleton<IWorktreeProvisioner>(sp => new GitWorktreeProvisioner(sp.GetRequiredService<GitWorktreeAccess>()))
        .AddSingleton<IWorkspaceCleanlinessCheck>(sp => new WorkspaceCleanlinessCheck(sp.GetRequiredService<IGitQueryAccess>()))
        .AddSingleton(ExecOptions.Default)
        .AddSingleton<IExecActivitySink>(_ => NullExecActivitySink.Instance)
        .AddSingleton<IWebAccess, HttpWebAccess>()
        .AddSingleton<ISkillRegistryAccess, GitSkillRegistryAccess>()
        .AddSingleton<ISkillsShAccess, HttpSkillsShAccess>()
        .AddSingleton<IHtmlToMarkdown, HtmlAgilityMarkdownConverter>()
        .AddSingleton<IDocxAccess, DirectDocxAccess>()
        .AddSingleton<IPdfAccess, DirectPdfAccess>()
        .AddSingleton<IPptxAccess, DirectPptxAccess>()
        // The local rasterizer behind the compose_image tool: a scene document rendered to PNG
        // pixels inside this process. No provider, no model, no network.
        .AddSingleton<IImageCompositionAccess, SkiaImageCompositionAccess>();
    return wired;
  }

  /// <summary>The agent's tool surface: every built-in tool binding plus the
  ///     settings-gated computer tool.</summary>
  private static IServiceCollection AddAgentTools(IServiceCollection wired, AgentSettings settings) =>
      wired.AddSingleton(sp => new AgentToolsProvider("agent", AgentToolBindings(sp, settings)));

  /// <summary>The full binding list in registration order: file and document tools, then
  ///     database and skill tools, context and git tools, workspace tools, and the
  ///     settings-gated computer tool.</summary>
  private static IReadOnlyList<AgentToolBinding> AgentToolBindings(IServiceProvider sp, AgentSettings settings) =>
  [
      .. FileToolBindings(sp),
      .. DataToolBindings(sp),
      .. ContextAndGitToolBindings(sp),
      .. WorkspaceToolBindings(sp),
      .. ComputerToolBindings(sp, settings),
  ];

  /// <summary>File and document tool bindings: read, image, docx, pdf, pptx, write,
  ///     write-markdown, edit, and file-name search.</summary>
  private static IReadOnlyList<AgentToolBinding> FileToolBindings(IServiceProvider sp) =>
  [
      new AgentToolBinding(
          new ReadTool(ReadOnlyResolver(sp),
              sp.GetRequiredService<IFileSystemAccess>()),
          "Read lines from a text file."),
      new AgentToolBinding(
          new ReadImageTool(ReadOnlyResolver(sp),
              sp.GetRequiredService<IFileSystemAccess>(),
              new SessionImageInputCapability(sp)),
          "Read one image file from the workspace and attach it to the result."),
      new AgentToolBinding(
          new DocxTool(Resolver(sp),
              sp.GetRequiredService<IDocxAccess>(),
              new SessionImageInputCapability(sp)),
          "Read, edit, create, and inspect .docx documents."),
      new AgentToolBinding(
          new PdfTool(Resolver(sp),
              sp.GetRequiredService<IPdfAccess>(),
              new SessionImageInputCapability(sp)),
          "Read, render, create, and manipulate PDF documents."),
      new AgentToolBinding(
          new PptxTool(Resolver(sp),
              sp.GetRequiredService<IPptxAccess>(),
              new SessionImageInputCapability(sp)),
          "Read, edit, create, and inspect .pptx presentations."),
      new AgentToolBinding(
          new WriteTool(Resolver(sp),
              sp.GetRequiredService<IFileWriteAccess>(),
              sp.GetRequiredService<LspAdvisoryDiagnosticsAccess>(),
              sp.GetRequiredService<SessionAdvisoryDiagnosticsLedger>(),
              ClaimGate(sp)),
          "Create or overwrite a workspace file."),
      new AgentToolBinding(
          new WriteMarkdownTool(Resolver(sp),
              sp.GetRequiredService<IFileWriteAccess>()),
          "Render a structured JSON document into markdown; return it or write it to a workspace file."),
      new AgentToolBinding(
          new EditTool(Resolver(sp),
              sp.GetRequiredService<IFileEditAccess>(),
              sp.GetRequiredService<LspAdvisoryDiagnosticsAccess>(),
              sp.GetRequiredService<SessionAdvisoryDiagnosticsLedger>(),
              ClaimGate(sp)),
          "Edit a file by exact literal replacement."),
      new AgentToolBinding(
          new FindFilesTool(ReadOnlyResolver(sp),
              sp.GetRequiredService<IFileSearchAccess>()),
          "Search the workspace for files by name pattern (Win32 glob: * and ?)."),
      new AgentToolBinding(
          new ComposeImageTool(sp.GetRequiredService<IImageCompositionAccess>(),
              sp.GetRequiredService<IImageStore>(),
              new SessionImageInputCapability(sp)),
          "Draw an image from a list of shapes and save it as a PNG file."),
  ];

  /// <summary>The file-claim gate for edit/write: session-bound over the workspace's
  ///     shared claim table, so every host in the workspace sees the same claims. The
  ///     session id is read lazily from RootSessionIdentity, which the factory fills after
  ///     the container builds; before that the gate is inert and the tool proceeds unclaimed
  ///     rather than refusing a session that has no id yet.
  ///     <para>The STORE is chosen by the daemon host's own language detection, so the gate
  ///     and the daemon can never disagree. A workspace holding a language this app serves
  ///     has a daemon that already holds the shared table; one holding none starts no daemon,
  ///     and a gate over a daemon that does not exist would grant every write, so it reads the
  ///     app database instead - the one store every host of such a workspace shares.</para></summary>
  private static IFileClaimGate? ClaimGate(IServiceProvider sp)
  {
    string? sessionId = sp.GetRequiredService<RootSessionIdentity>().Id?.ToString();
    if (string.IsNullOrWhiteSpace(sessionId))
    {
      return null;
    }

    IWorkspaceContext workspace = sp.GetRequiredService<IWorkspaceContext>();
    LspDaemonHost daemon = sp.GetRequiredService<LspDaemonHost>();
    return daemon.HasLanguages
        ? new LspPipeClaimGate(daemon.EnsureConnectedAsync, sessionId)
        : new FileClaimGate(
            new SqliteFileClaimStore(sp.GetRequiredService<AppDatabase>()),
            workspace.WorkspaceId,
            sessionId,
            sp.GetRequiredService<Func<DateTimeOffset>>());
  }

  /// <summary>The language-server daemon this container owns: one per workspace, started
  ///     at workspace start (see <see cref="StartLspDaemon"/>), so the language server is
  ///     already warming before the first query. A workspace holding no detected language
  ///     starts no daemon. Connecting also starts the workspace watcher's forwarding
  ///     subscription.
  ///     <para>DETECTION comes from the container's own detector seam, so the daemon, the
  ///     claim gate, and the settings page all read one answer about what this workspace
  ///     holds.</para></summary>
  private static LspDaemonHost DaemonHost(IServiceProvider sp)
  {
    IWorkspaceContext workspace = sp.GetRequiredService<IWorkspaceContext>();
    return new LspDaemonHost(
        workspace.WorkspaceId,
        workspace.WorkspaceRoot,
        Guid.NewGuid().ToString("N"),
        () => sp.GetRequiredService<LspDaemonExePathOverride>().Path,
        WatchWorkspace(sp),
        root => sp.GetRequiredService<IWorkspaceLanguageDetector>().Detect(root));
  }

  /// <summary>Hands the daemon host the workspace's shared watcher on first demand, so watcher
  ///     announcements reach the language server. A workspace whose daemon is never reached
  ///     never starts a watcher.
  ///     <para>The watcher belongs to the workspace root and is shared by every session over it;
  ///     what this container owns is its hold, which it gives back when it is disposed.</para>
  ///     </summary>
  private static Func<string, IFileWatcher?> WatchWorkspace(IServiceProvider sp)
  {
    WorkspaceWatcherLease? lease = null;
    return root =>
    {
      lease ??= sp.GetRequiredService<WorkspaceWatcherLease>();
      lease.EnsureStarted();
      return lease.Watcher;
    };
  }

  /// <summary>The trust-aware resolver every MUTATING file tool receives (issue #96): the
  ///     host-supplied resolver widened with the session's approved external roots, with
  ///     the per-root write permission ENFORCED. A container with nothing approved behaves
  ///     exactly as before - the decorator answers with its inner result verbatim - so this
  ///     is never a change for sessions that approve no root.</summary>
  private static TrustedDirectoryPathResolver Resolver(IServiceProvider sp) =>
      new(sp.GetRequiredService<IPathResolver>(),
          sp.GetRequiredService<ResolvedTrustedDirectories>().WithStoredImages().List,
          grants: sp.GetRequiredService<SessionPathGrants>());

  /// <summary>The READ view of <see cref="Resolver(IServiceProvider)"/>: the same roots with the write policy
  ///     switched off. Read-only tools pass here so an approved read-only root is
  ///     READABLE through them; enforcing the write permission on a read would refuse a
  ///     read the user approved, which is the opposite of what the approval meant.</summary>
  private static TrustedDirectoryPathResolver ReadOnlyResolver(IServiceProvider sp) =>
      Resolver(sp).AsReadOnlyResolver();

  /// <summary>Database and skill tool bindings: the agent's own database, workspace
  ///     SQLite files, the skill catalog tools, and skill invocation.</summary>
  private static IReadOnlyList<AgentToolBinding> DataToolBindings(IServiceProvider sp) =>
  [
      new AgentToolBinding(
          new DbSchemaTool(sp.GetRequiredService<ISelfDatabaseAccess>()),
          "List the tables, columns, and indexes of the agent's own app database."),
      new AgentToolBinding(
          new DbQueryTool(sp.GetRequiredService<ISelfDatabaseAccess>()),
          "Run one read-only SQL query against the agent's own app database."),
      new AgentToolBinding(
          new SqliteQueryTool(ReadOnlyResolver(sp),
              sp.GetRequiredService<ISqliteFileAccess>()),
          "Run one read-only SQL query against any SQLite file in the workspace."),
      new AgentToolBinding(
          new SkillListTool(sp.GetRequiredService<ISkillCatalog>()),
          "List available skills."),
      new AgentToolBinding(
          new SkillViewTool(sp.GetRequiredService<ISkillCatalog>()),
          "Load a skill's full content by name."),
      new AgentToolBinding(
          new SkillLintTool(sp.GetRequiredService<ISkillCatalog>()),
          "Check a skill's description against the documented trigger rules."),
      new AgentToolBinding(
          sp.GetRequiredService<SkillSearchTool>(),
          "Search the skills.sh directory for community skills."),
      new AgentToolBinding(
          sp.GetRequiredService<SkillRegistryTool>(),
          "Install, update, or uninstall community skills."),
      new AgentToolBinding(
          sp.GetRequiredService<SkillInvokeTool>(),
          "Invoke a named catalog skill on the user's behalf (including manual skills)."),
  ];

  /// <summary>Context and git tool bindings: the experiment ledger, context edit,
  ///     git status, diff, commit, and worktrees.</summary>
  private static IReadOnlyList<AgentToolBinding> ContextAndGitToolBindings(IServiceProvider sp) =>
  [
      new AgentToolBinding(
          new ExperimentTool(sp.GetRequiredService<IExperimentLedgerStore>(),
              sp.GetRequiredService<IRefutationStore>(), sp.GetRequiredService<IRefutationStampSource>()),
          "Record the scientific loop's hypotheses, predictions, verdicts, observations, conclusions, and skips."),
      new AgentToolBinding(
          new ContextEditTool(sp.GetRequiredService<IConversationContextService>()),
          "Manage this conversation's own context (list trimmable results, remove, shorten, trim)."),
      new AgentToolBinding(
          new GitStatusTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitQueryAccess>()),
          "Show branch and working-tree status."),
      new AgentToolBinding(
          new WorkingDiffTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitQueryAccess>()),
          "Show staged/unstaged/all working-tree diff, bounded."),
      new AgentToolBinding(
          new GitCommitTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitCommitAccess>(),
              sp.GetRequiredService<ICommitStyleProvider>(),
              sp.GetRequiredService<VerificationGate>(),
              sp.GetRequiredService<ICommitCompletionNotice>()),
          "Commit the current index with a validated conventional or gitmoji message."),
      new AgentToolBinding(
          new WorktreeTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitWorktreeAccess>()),
          "List git worktrees, or create/remove one under .worktrees."),
  ];

  /// <summary>Workspace tool bindings: user-command read-back, web fetch, the OpenRouter
  ///     management surface, the pure-graph cycle check, and MCP dispatch.</summary>
  private static IReadOnlyList<AgentToolBinding> WorkspaceToolBindings(IServiceProvider sp) =>
  [
      new AgentToolBinding(
          new CommandOutputTool(sp.GetRequiredService<ICommandRunStore>()),
          "Read the stored output of a user command run (a ! command the user ran in chat)."),
      new AgentToolBinding(
          new WebFetchTool(sp.GetRequiredService<IWebAccess>(),
              sp.GetRequiredService<IHtmlToMarkdown>()),
          "Fetch a web page or resource over HTTP(S) and return readable text (HTML converted to markdown; other text verbatim)."),
      new AgentToolBinding(
          new OpenRouterManagementTool(sp.GetRequiredService<IOpenRouterManagementAccess>()),
          "Manage OpenRouter provisioning keys through the OpenRouter Management API (list, create, get, update, delete, current)."),

      // Pure graph math, no external access: safe for sub-agents too.
      new AgentToolBinding(
          new CycleCheckTool(),
          "Detect dependency cycles in a supplied construction graph and classify deadlock risk."),
      // MCP dispatch (issue #104): the model's single door to configured MCP
      // servers; the definition budget stays flat (B1). The SHARED access
      // (issue #106): the loop tool and the Desktop status view see the same
      // pooled sessions.
      new AgentToolBinding(
          new McpTool(sp.GetRequiredService<IMcpServerAccess>(), new AmbientMcpGrantScopeAdapter()),
          "Call tools on configured MCP servers through one dispatch surface (list, call)."),
      // LSP symbol navigation (issue #357): single dispatch tool mirroring McpTool;
      // the ACL access is lazy (null service = Unavailable) so registration never
      // requires a language server to exist. The daemon itself starts at workspace
      // start (see StartLspDaemon), so the first query finds the server warming.
      new AgentToolBinding(
          new LspSymbolTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<LspDaemonSymbolAccess>(),
              sp.GetRequiredService<ILspRenameApplier>(),
              anchor => new LspRenameApplier(
                  sp.GetRequiredService<IFileSystemAccess>(),
                  sp.GetRequiredService<IFileWriteAccess>(),
                  anchor)),
          "Query language-server symbol navigation (definition, references, hover, document-symbols, workspace-symbols, implementation, rename)."),
  ];

  /// <summary>Host-supplied workspace identity, the app database, the storage-backed stores, the
  ///     context-window plumbing, and the shell and user-command surface.
  /// </summary>
  private static IServiceCollection AddPersistenceServices(IServiceCollection wired, AgentHostOptions host,
      AppDatabase? database)
  {
    return wired
        .AddSingleton(host.WorkspaceContext)
        .AddSingleton(host.PathResolver)
        // One app-owned database: hosts opening several sessions pass a shared
        // instance here so every session's stores hit the same SQLite file.
        .AddSingleton(_ => database ?? new AppDatabase())
        // The provider model catalog persists between app runs (stale-while-revalidate):
        // the model picker and smart-selection previews serve the last fetched catalog
        // instantly and refresh in the background. The ACL scopes keys by provider plus
        // API source, so configured proxies and mock servers cannot poison the live catalog.
        .AddSingleton<IModelCatalogCache>(sp => new SqliteModelCatalogCache(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<IAppPreferenceStore>(sp => new SqliteAppPreferenceStore(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<ISelfDatabaseAccess, SqliteSelfDatabaseAccess>()
        .AddSingleton<ISqliteFileAccess, SqliteFileAccess>()
        // MCP dispatch (issue #104): the config store over the app database, the SDK
        // pool, and the per-workspace access provider. The 'mcp' capability action is
        // the model's single door to them; the definition budget stays flat (B1).
        .AddSingleton<IMcpServerStore>(sp => new SqliteMcpServerStore(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<IMcpClientSessionPool, SdkMcpClientSessionFactory>()
        .AddSingleton<IMcpServerAccessProvider, McpServerAccessProvider>()
        // Issue #106: ONE access per container - the mcp tool's dispatches and the
        // Desktop status view share this workspace's pooled sessions.
        .AddSingleton(SharedMcpServerAccess)
        // The window and capability lookups are VENDOR-KEYED: a session's model list names the
        // vendor serving each entry, so one catalog held here would answer for whichever vendor
        // the session opened under and report every other vendor's models as unknown.
        .AddSingleton<IContextWindowSource, CatalogContextWindowSource>()
        // The prices stamped onto every usage row at write time (issue #23): ONE memoized
        // source per container, shared by the root loop and every child run. A session
        // whose catalog cannot answer stamps nulls rather than failing.
        .AddSingleton<IUsagePriceSource, CatalogUsagePriceSource>()
        // The usage ledger's READ model (issue #24): rollups over the usage rows the loop
        // writes, on the read-only connection. A session's spend is the rows carrying its
        // own agent id; cross-session attribution belongs to the chain's step session.
        .AddSingleton<IUsageQueries, SqliteUsageQueries>()
        .AddSingleton<ICommitStyleProvider, AppPreferenceCommitStyleProvider>()
        // Content-true workspace snapshots (issue #283): the exec change report and the
        // completion gate's freshness check both ask 'is the tree the same as it was'.
        // Over the FILESYSTEM, never git - the harness does not assume the workspace is
        // a repository, and build output is gitignored anyway.
        .AddSingleton<IWorkspaceSnapshotAccess, DirectWorkspaceSnapshotAccess>()
        .AddCompletionGatePorts()
        .AddSingleton<DirectShellAccess>()
        .AddSingleton<IShellCommandAccess>(sp => sp.GetRequiredService<DirectShellAccess>())
        .AddSingleton<ICommandRunStore>(sp => new SqliteCommandRunStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))

        .AddSingleton(sp => new UserCommandRunner(
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot,
            sp.GetRequiredService<IShellCommandAccess>(),
            sp.GetRequiredService<ICommandRunStore>(),
            sp.GetRequiredService<Conversation>()))
        .AddSingleton<IUserCommandRunner>(sp => sp.GetRequiredService<UserCommandRunner>())
        // The cross-process change signal (issue #8): SQLite's data_version, which moves
        // when ANOTHER connection commits. Every production plan write is made by
        // the ChildHost, so no in-process event can ever see it - this is the backstop that
        // re-reads the tables when the host commits. It was NEVER REGISTERED, so
        // MainViewModel's GetService<IChangeSignal>() returned null and the Plans view's
        // poller never started: the list stayed stale until the user switched workbench
        // views (the explicit refresh in WorkbenchViewModel.Select was the only path that
        // worked). One instance per container: the signal holds a live connection for its
        // lifetime, and it is disposed with the container.
        .AddSingleton<IChangeSignal>(sp => new SqliteChangeSignal(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<IStateStore, SqliteStateStore>()
        .AddPlanServices()
        .AddChainServices()
        .AddLedgerViewServices()
        .AddRefutationServices()
        // Workspace identity: the store that maps an identity to the directory it is. Registered
        // UNSCOPED on purpose - the identity table DEFINES the scopes, so binding it to one
        // workspace would make it unable to answer the question it exists for.
        .AddSingleton<IWorkspaceIdentityStore>(sp =>
            new SqliteWorkspaceIdentityStore(sp.GetRequiredService<AppDatabase>()))
        // The orphan check (issue #317 D7): a chain whose workspace directory is gone renders as
        // ORPHANED rather than vanishing. The read crosses workspace boundaries by definition -
        // that is the question - so it is its own read-only port, never a widening of IChainStore.
        // The chain RECORD's read-only views (issues #317, #309): the orphan check, and the
        // telemetry report with its four read ports and the model-facing action over them.
        // Grouped in one call because AddPersistenceServices is at the length limit S138
        // enforces, and because both are reads over the chain record rather than writes to it.
        .AddChainReadServices()
        // The workbench's Plans view and a waiting parent agent both need to know a plan
        // moved (issue #8 follow-up). ONE subscribable serves both: the Plan Domain's
        // in-process events become PlanChangedEvent facts on the session's stream, which
        // the ChildHost already forwards to the app over the wire.
        //
        // The publisher is WIRED HERE, inside the service's own factory, because DI is
        // lazy and nothing resolves PlanChangePublisher by name: a separate registration
        // would never be constructed, so it would subscribe to nothing and every plan
        // event would fire into no listener - the exact defect this closes. Wiring it as
        // PlanService is built makes the subscription a property of the service existing
        // at all, which is the only ordering that cannot be forgotten. The publisher needs
        // no field of its own: PlanService's event delegate list holds the strong
        // reference that keeps it alive.
        .AddSingleton(sp =>
        {
          PlanService service = new(sp.GetRequiredService<IPlanStore>());
          _ = new PlanChangePublisher(service, sp.GetRequiredService<IAgentEvents>(),
              () => AgentRunLoop.RunningChild?.Id
                  ?? sp.GetRequiredService<RootSessionIdentity>().Id
                  ?? AgentId.NewId());
          return service;
        })
        // The experiment ledger rides state keys (append-only): the tool resolves this
        // port, never IStateService.
        .AddSingleton<IExperimentLedgerStore>(sp => new StateServiceExperimentLedgerStore(sp.GetRequiredService<IStateService>()))
        // The store resolves the session's image store so a PAYLOAD at or above
        // ImageLimits.InlineThresholdBytes lands as a file the row names, not as bytes in the
        // row. Resolved lazily and per call, so the session identity the first line already
        // depends on can be filled after the container builds.
        .AddSingleton<IAgentStore>(sp => new SqliteAgentStore(
            sp.GetRequiredService<AppDatabase>(),
            imagesFor: sessionId => sp.GetRequiredService<IImageStore>()))
        // The append-only event log (issue #270): the SAME store instance backs both seams —
        // a usage row is an ordinary agent_events row, which keeps the cost ledger out of the
        // conversation (and out of every request).
        .AddSingleton<IAgentEventLog>(sp => (SqliteAgentStore)sp.GetRequiredService<IAgentStore>())
        .AddSingleton<IAgentHeartbeat>(_ => new InMemoryAgentHeartbeat(TimeProvider.System))
        .AddSingleton<IWatchdogEventStore>(sp => new SqliteWatchdogEventStore(
            sp.GetRequiredService<AppDatabase>()));
  }

  /// <summary>The workspace-visible refutation namespace (issue #315).
  ///     <para>ITS OWN PORT BESIDE THE LEDGER'S, because a refutation is an IDEMPOTENT WRITE
  ///     where the ledger is an append: recording one twice must land the same bytes rather
  ///     than duplicate a record whose whole purpose is to be found once. Folding an overwrite
  ///     into <see cref="IExperimentLedgerStore"/> would quietly withdraw the append-only
  ///     guarantee every ledger writer relies on.</para>
  ///     <para>THE STAMP IS RESOLVED LIVE, per call, so it names the commit this session's
  ///     workspace sits at rather than one captured at container build - a session whose root
  ///     moved would otherwise stamp its findings with another tree's commit.</para>
  ///     <para>Its own method because <c>AddPersistenceServices</c> is at the length limit S138
  ///     enforces - the same reason <c>AddPlanServices</c> and <c>AddChainServices</c> exist.
  ///     </para></summary>
  private static IServiceCollection AddRefutationServices(this IServiceCollection wired)
  {
    return wired
        // THE D5 WRITER (issue #304): a refutation marks the chain step whose conclusion it
        // disproved, and D5 says that marker is set BY THE FALSIFICATION - so it happens where
        // the refutation is written rather than at a second call site somebody can forget.
        .AddSingleton<IRefutationStore>(sp => new ChainInvalidatingRefutationStore(
            new StateServiceRefutationStore(sp.GetRequiredService<IStateService>()),
            // Resolved LAZILY and OPTIONALLY: a container with no chain machinery (a headless or
            // test host) shares the finding and invalidates nothing, exactly as before.
            () => sp.GetService<ChainService>(),
            () => sp.GetService<RootSessionIdentity>()?.Id?.ToString(),
            TimeProvider.System))
        .AddSingleton<IRefutationStampSource>(sp => new GitRefutationStampSource(
            sp.GetRequiredService<IGitQueryAccess>(), sp.GetRequiredService<IWorkspaceContext>()));
  }

  /// <summary>The workbench's ledger read port (issue #318).
  ///     <para>READ-ONLY BY CONSTRUCTION (D1): the port exposes the two reads and nothing else, so
  ///     the rail view cannot write a ledger even by accident. The experiment tool keeps the
  ///     write side through <see cref="IExperimentLedgerStore"/>.</para>
  ///     <para>Its own method because <c>AddPersistenceServices</c> is at the length limit S138
  ///     enforces - the same reason <c>AddPlanServices</c> and <c>AddChainServices</c> exist.
  ///     </para></summary>
  private static IServiceCollection AddLedgerViewServices(this IServiceCollection wired)
  {
    return wired
        .AddSingleton<IExperimentLedgerAccess>(sp => new StateExperimentLedgerAccess(
            sp.GetRequiredService<IStateStore>(),
            sp.GetRequiredService<IWorkspaceContext>()));
  }

  /// <summary>The plan record and its child, the plan REVIEW record (issue #216), registered
  ///     together because a review is a fact about a plan version and the two share one
  ///     workspace binding.
  ///     <para>ONE REVIEW RECORD, TWO READERS (D7): the chain cursor (#320) deciding whether to
  ///     advance and the telemetry report (#309) computing calibration both read it through
  ///     <see cref="IPlanReviewStore"/>, so a reported number and an advance decision cannot
  ///     disagree.</para>
  ///     <para>Its own method because <c>AddPersistenceServices</c> is already at the length
  ///     limit S138 enforces.</para></summary>
  private static IServiceCollection AddPlanServices(this IServiceCollection wired)
  {
    return wired
        .AddSingleton<IPlanStore>(sp => new SqlitePlanStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<IPlanReviewStore>(sp => new SqlitePlanReviewStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId));
  }

  /// <summary>The chain record (issue #300): the plan's SIBLING store and the application
  ///     service over it. Same database, same workspace scoping, same CAS contract as the
  ///     plan store - a different WRITER (the harness advancing a cursor), not a different
  ///     persistence idiom.</summary>
  private static IServiceCollection AddChainServices(this IServiceCollection wired)
  {
    return wired
        .AddSingleton<IChainStore>(sp => new SqliteChainStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        // The chain-change publisher is WIRED INSIDE THE SERVICE'S OWN FACTORY (issue #312),
        // for the reason PlanChangePublisher is wired inside PlanService's: DI is lazy and
        // nothing resolves the publisher by name, so a separate registration would never be
        // constructed - it would subscribe to nothing and every chain event would fire into no
        // listener. Wiring it as ChainService is built makes the subscription a property of the
        // service existing at all, which is the only ordering that cannot be forgotten.
        .AddSingleton(sp =>
        {
          ChainService service = new(sp.GetRequiredService<IChainStore>());
          _ = new ChainChangePublisher(service, sp.GetRequiredService<IAgentEvents>(),
              () => AgentRunLoop.RunningChild?.Id
                  ?? sp.GetRequiredService<RootSessionIdentity>().Id
                  ?? AgentId.NewId());
          return service;
        })
        // The ownership gate (issue #301 D3): what makes a completion the RIGHT one. The Plan
        // Domain reaches it through its own port, so it never references this assembly.
        .AddSingleton<IPlanStepOwnershipGate>(sp => new ChainStepOwnershipGate(
            sp.GetRequiredService<IChainStore>()))
        // The structure lock (2026-11-16): a plan a chain is executing may have its step TEXT
        // rewritten but not its step POSITIONS, because a chain binds to positions by number.
        .AddSingleton<IPlanExecutionLock>(sp => new ChainPlanExecutionLock(
            sp.GetRequiredService<IChainStore>()))
        // The brief (issue #302): the port is the Agent Domain's, so the renderer never learns
        // what a plan is; this adapter is the one place that knows both stores.
        .AddSingleton<IChainBriefSource>(sp => new CompositionChainBriefSource(
            sp.GetRequiredService<ChainService>(),
            sp.GetRequiredService<PlanService>(),
            // The reviewer's rubric is a SKILL (issue #306/#217), so the brief asks the same
            // catalog this session's skill listing is built from: the two cannot then disagree
            // about whether a rubric exists.
            sp.GetRequiredService<ISkillCatalog>(),
            // The reconciler is told the state of the workspace checkout it merges into, so the
            // brief reads the same git seam the status tool does, over the workspace directory.
            sp.GetRequiredService<IGitQueryAccess>(),
            sp.GetRequiredService<IWorkspaceContext>()))
        .AddSingleton<ChainBriefService>()
        // THE REVIEW RECORD: a review step's verdict lives in its own table, and this is the
        // writer the advance reads back. Registered beside the store it writes to rather than
        // as a separate adapter, because the port's implementation IS the table.
        .AddSingleton<IChainReviewSource>(sp => new SqliteChainReviewStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<ChainReviewService>()

        // The plan-to-execution transition (issue #313): the plan port the creation action
        // validates against, and the session-start port it launches step 1 through. The start
        // port rides the SAME session-request channel the compaction handoff uses - the act is
        // identical, and a second envelope kind would be a second codec for one behaviour.
        .AddSingleton<IChainPlanSource>(sp => new CompositionChainPlanSource(
            sp.GetRequiredService<PlanService>(),
            sp.GetRequiredService<IWorkspaceContext>()))
        .AddSingleton<IChainStartPort>(sp => new WireChainStartPort(
            sp.GetRequiredService<SessionRequestChannel>()))
        // THE RESUME'S LAUNCH (issue #303's exit): a container that runs a turn asks the app to
        // start the session, exactly as a chain creation does. The app's own container overrides
        // this with a direct shell call, because it IS the shell.
        .AddSingleton<IChainResumeLaunchPort>(sp => new WireChainResumeLaunch(
            sp.GetRequiredService<SessionRequestChannel>()))
        .AddSingleton<ChainResumeService>()
        // THE REPAIR PATH (issue #313): a chain that is Running with nothing running is the one
        // state neither the advance nor the resume can leave, and abandoning was the only exit.
        // IT ASKS THE AGENT STORE WHETHER A STEP'S SESSION IS STILL ALIVE, because a Running step
        // is not proof of progress: a session that died leaves the step Running forever, and
        // without this the repair refuses with ChainAlreadyMoving over a session that is gone.
        .AddSingleton(sp => new ChainRepairService(
            sp.GetRequiredService<ChainService>(),
            sp.GetRequiredService<IChainResumeLaunchPort>(),
            sessionId => SessionIsLive(sp, sessionId)))
        // THE VERDICT'S OWN ENACTMENT: recording a review verdict settles the review step and
        // moves the cursor, so a reviewer never has to close its own step after a denial - which
        // is the shape that froze a chain with its work finished.
        .AddSingleton<ChainVerdictService>()
        .AddSingleton<ChainRefineService>()
        .AddSingleton(sp => new ChainCapabilityProvider(
            sp.GetRequiredService<ChainService>(),
            sp.GetRequiredService<IChainPlanSource>(),
            sp.GetRequiredService<IChainStartPort>(),
            () => sp.GetRequiredService<RootSessionIdentity>().Id?.ToString(),
            TimeProvider.System,
            new ChainProviderHooks(
                // A group runs its members in worktrees, so creation asks the same git seam the
                // advance provisions them through whether the workspace is a repository at all.
                WorkspaceGit: new ChainWorkspaceGit(sp.GetRequiredService<IGitWorktreeAccess>(),
                    sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot,
                    // A group member's checkout is made by the same provisioner the advance uses,
                    // because creation starts a group's members itself.
                    sp.GetRequiredService<IWorktreeProvisioner>()),
                // THE TWO EXITS FROM A CHAIN NOTHING ELSE CAN MOVE (issues #303, #313): resume a
                // parked one, repair a stuck one. Both delegate to their service, which starts a
                // session through the launch port above - the Agent Domain cannot start one
                // itself, so the work is delegated rather than re-derived.
                Recovery: new ChainRecoveryActions(
                    chainId => ResumeChainAsync(sp, chainId),
                    chainId => RepairChainAsync(sp, chainId)),
                // A review step records its verdict through this, and the advance reads it back.
                Reviews: sp.GetRequiredService<ChainReviewService>(),
                // AND RECORDING IT MOVES THE CHAIN. A verdict the cursor only reads once the step
                // settles left the step Running whenever the reviewer obeyed the rule against
                // closing it after a denial, so the chain froze with its work done.
                Verdicts: new ChainVerdictActions((chainId, sessionId, ct) =>
                    EnactVerdictAsync(sp, chainId, sessionId, ct)),
                // AND A REFINE STEP COMPLETES THE SAME WAY. Its plan position carries implementation
                // work that a later step will do, so a plan Done written by the refiner claims work
                // nobody did - which is exactly what happened on chain #59.
                Refinements: new ChainRefineActions((chainId, sessionId, ct) =>
                    CompleteRefineAsync(sp, chainId, sessionId, ct)))));
  }

  /// <summary>True when <paramref name="sessionId"/> still names a session that could complete
  ///     its step. A session the store cannot read, or one whose row is terminal, is not live.
  ///     <para>A RUNNING OR QUEUED ROW IS LIVE. Those are the two non-terminal statuses, and a
  ///     queued session has been admitted and will run - reaping it would start a second session
  ///     for work the harness has already scheduled.</para>
  ///     <para>AN UNREADABLE ROW READS AS DEAD, deliberately: the probe exists so a stranded step
  ///     can be re-armed, and treating a store fault as 'alive' would leave the chain stuck on the
  ///     one state the repair exists to clear. The re-arm is safe - the old session is gone or it
  ///     is not, and a step claimed twice is caught by the ownership gate.</para></summary>
  /// <param name="sp">The container.</param>
  /// <param name="sessionId">The session the chain step records as its claimant.</param>
  private static bool SessionIsLive(IServiceProvider sp, string sessionId) =>
      sp.GetService<IAgentStore>() is { } store
      && Guid.TryParse(sessionId, out Guid parsed)
      && store.GetAsync(new AgentId(parsed)).ConfigureAwait(false).GetAwaiter().GetResult()
          is { IsSuccess: true } record
      && record.Value.Status is AgentStatus.Running or AgentStatus.Queued;

  /// <summary>The <c>chain.judge</c> action's second half: settle the review step and enact the
  ///     verdict it recorded.
  ///     <para>A CONTAINER WITH NO VERDICT SERVICE REFUSES BY NAME, never a success: reporting
  ///     'recorded' while moving nothing would leave the chain exactly where the verdict found it,
  ///     and the reviewer - told its verdict landed - would have no reason to look again.</para></summary>
  /// <param name="sp">The container.</param>
  /// <param name="chainId">The chain the verdict was recorded on.</param>
  /// <param name="sessionId">The reviewing session.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<CapabilityInvocationResult> EnactVerdictAsync(IServiceProvider sp,
      int chainId, string sessionId, CancellationToken ct)
  {
    if (sp.GetService<ChainVerdictService>() is not { } verdicts)
    {
      return CapabilityInvocationResult.Fail(
          "Error [ReviewUnsupported]: this host cannot act on a recorded verdict, so the review step "
          + "was NOT settled and the chain did not move. Mark the step done to let the cursor read it.");
    }

    Result<ChainVerdictOutcome> enacted = await verdicts
        .EnactAsync(chainId, sessionId, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
    return enacted.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderVerdict(enacted.Value))
        : CapabilityInvocationResult.Fail(
            $"Error [{enacted.Error.Code}]: {enacted.Error.Message}");
  }

  /// <summary>The <c>chain.refine</c> action's work: settle the refine step and advance, then
  ///     report what moved.
  ///     <para>A CONTAINER WITH NO REFINE SERVICE REFUSES BY NAME, never a success: reporting
  ///     'completed' while settling nothing would leave the step Running and the chain stopped,
  ///     and the refiner - told its work landed - would have no reason to look again.</para></summary>
  /// <param name="sp">The container.</param>
  /// <param name="chainId">The chain the refine step belongs to.</param>
  /// <param name="sessionId">The refining session.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<CapabilityInvocationResult> CompleteRefineAsync(IServiceProvider sp,
      int chainId, string sessionId, CancellationToken ct)
  {
    if (sp.GetService<ChainRefineService>() is not { } refinements)
    {
      return CapabilityInvocationResult.Fail(
          "Error [RefineUnsupported]: this host cannot complete a refine step, so the step is "
          + "still open and the chain did not move.");
    }

    Result<ChainRefineOutcome> completed = await refinements
        .CompleteAsync(chainId, sessionId, DateTimeOffset.UtcNow, ct).ConfigureAwait(false);
    return completed.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderRefine(completed.Value))
        : CapabilityInvocationResult.Fail(
            $"Error [{completed.Error.Code}]: {completed.Error.Message}");
  }

  /// <summary>What completing a refine step did, stated so the refiner knows the chain moved.
  ///     <para>EVERY SHAPE SAYS 'DO NOT COMPLETE YOUR STEP AGAIN', because the step is already
  ///     settled: a refiner that called this twice would be answered with 'already settled', and
  ///     one that went looking for the next step itself would race the session this call
  ///     started.</para></summary>
  /// <param name="outcome">What the completion produced.</param>
  private static string RenderRefine(ChainRefineOutcome outcome)
  {
    string next = outcome.StartedPosition is { } started && outcome.SessionId is { } session
        ? $"step {started} started as {session}"
        : outcome.Reason ?? "the chain is complete";
    return $"[chain] completed refine for chain #{outcome.ChainId}: step {outcome.Position} "
        + $"settled, and {next}. Do not mark a plan step done.";
  }

  /// <summary>What recording a verdict did, stated so the reviewer knows the chain already moved.
  ///     <para>EVERY SHAPE SAYS 'DO NOT COMPLETE YOUR STEP', because the step is already settled:
  ///     a reviewer that completed it again would be answered with 'already settled', and one that
  ///     went looking for the next step itself would race the session this call started.</para>
  ///     </summary>
  /// <param name="outcome">What the enactment produced.</param>
  private static string RenderVerdict(ChainVerdictOutcome outcome) =>
      outcome.Kind switch
      {
        ChainReviewDecisionKind.SendBack =>
            $"[chain] recorded review for chain #{outcome.ChainId}: fail, so step {outcome.Target} was reopened and a fix session started as {outcome.SessionId}. Your step is settled - do NOT mark it done.",
        ChainReviewDecisionKind.ParkAtCap =>
            $"[chain] recorded review for chain #{outcome.ChainId}: fail, and the round-trip cap is spent, so the chain is parked waiting for a human. {outcome.Reason}",
        ChainReviewDecisionKind.Advance when outcome.SessionId is { } started =>
            $"[chain] recorded review for chain #{outcome.ChainId}: pass, so step {outcome.Target ?? 0} was started as {started}. Your step is settled - do NOT mark it done.",
        ChainReviewDecisionKind.Advance or ChainReviewDecisionKind.Refused =>
            $"[chain] recorded review for chain #{outcome.ChainId}: pass, and the chain has nothing left to start. Your step is settled - do NOT mark it done.",
        _ =>
            $"[chain] recorded review for chain #{outcome.ChainId}: {outcome.Kind}. Your step is settled - do NOT mark it done.",
      };

  /// <summary>The <c>chain.repair</c> action's work: repair a chain that cannot move on its own,
  ///     and report what it did.
  ///     <para>A CONTAINER WITH NO REPAIR SERVICE REFUSES BY NAME, never a success: reporting
  ///     'repaired' while changing nothing would leave the chain exactly as stuck as it was, and
  ///     the caller with no way to tell.</para></summary>
  /// <param name="sp">The container.</param>
  /// <param name="chainId">The chain to repair.</param>
  private static async Task<CapabilityInvocationResult> RepairChainAsync(IServiceProvider sp,
      int chainId)
  {
    if (sp.GetService<ChainRepairService>() is not { } repairs)
    {
      return CapabilityInvocationResult.Fail(
          "Error [RepairUnsupported]: this host cannot repair a chain; the chain was NOT repaired.");
    }

    Result<ChainRepairOutcome> repaired = await repairs
        .RepairAsync(chainId, DateTimeOffset.UtcNow).ConfigureAwait(false);
    return repaired.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderRepair(repaired.Value))
        : CapabilityInvocationResult.Fail(
            $"Error [{repaired.Error.Code}]: {repaired.Error.Message}");
  }

  /// <summary>What the repair did, stated so the caller sees which of the three it was.
  ///     <para>EACH SHAPE NAMES ITS OWN OUTCOME, because they are not variations of one another:
  ///     a started step has a session to watch, a completed chain is finished, and a park is
  ///     waiting for a human with a reason worth reading.</para></summary>
  /// <param name="outcome">What the repair produced.</param>
  private static string RenderRepair(ChainRepairOutcome outcome) =>
      outcome.Kind switch
      {
        ChainRepairKind.StartStep => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"[chain] repaired #{outcome.ChainId}: started step {outcome.Position} as session "
            + $"{outcome.SessionId}"),
        ChainRepairKind.CompleteChain => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"[chain] repaired #{outcome.ChainId}: marked it Completed (every step had settled)"),
        ChainRepairKind.RearmStep => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"[chain] repaired #{outcome.ChainId}: step {outcome.Position} was stranded, so it was "
            + $"re-armed and started as session {outcome.SessionId}. {outcome.Reason}"),
        ChainRepairKind.ParkChain => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"[chain] repaired #{outcome.ChainId}: parked at step {outcome.Position} - "
            + $"{outcome.Reason}"),
        _ => string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"[chain] repaired #{outcome.ChainId}: {outcome.Kind}"),
      };

  /// <summary>The <c>chain.resume</c> action's work (issue #303's exit): resume the parked chain
  ///     and report what it did.
  ///     <para>A CONTAINER WITH NO RESUME SERVICE REFUSES BY NAME, never a success: reporting
  ///     'resumed' while starting nothing would leave the chain Running with an available step
  ///     and no session - indistinguishable from the stuck state the action removes.</para></summary>
  /// <param name="sp">The container.</param>
  /// <param name="chainId">The chain to resume.</param>
  private static async Task<CapabilityInvocationResult> ResumeChainAsync(IServiceProvider sp, int chainId)
  {
    if (sp.GetService<ChainResumeService>() is not { } resumes)
    {
      return CapabilityInvocationResult.Fail(
          "Error [ResumeUnsupported]: this host cannot resume a chain; the chain was NOT resumed.");
    }

    Result<ChainResumeOutcome> resumed = await resumes
        .ResumeAsync(chainId, ChainActor.User, DateTimeOffset.UtcNow).ConfigureAwait(false);
    return resumed.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderResume(resumed.Value))
        : CapabilityInvocationResult.Fail($"Error [{resumed.Error.Code}]: {resumed.Error.Message}");
  }

  /// <summary>What the resume did, stated so the caller sees both halves: which step was re-armed
  ///     and which step was started. Either may be absent, and the absence is reported rather
  ///     than left for a reader to infer from a record they cannot see.</summary>
  /// <param name="outcome">What the resume produced.</param>
  private static string RenderResume(ChainResumeOutcome outcome)
  {
    string rearmed = outcome.RearmedPosition is { } position
        ? $"re-armed step {position}"
        : "re-armed nothing (the park named no step)";
    string started = outcome.StartedPosition is { } startedPosition
        ? $"started step {startedPosition} as session {outcome.SessionId}"
        : "started nothing (no step was available)";
    return string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"[chain] resumed #{outcome.ChainId}: {rearmed}, {started}");
  }

  /// <summary>The reviewer-recording delegate <c>plan.review</c> writes through (issue #320):
  ///     the chain's own service, so the row a reviewer writes is the row the cursor reads.
  ///     <para>WHY IT DELEGATES RATHER THAN WRITING THE STORE DIRECTLY: the review service
  ///     resolves the chain a session holds, the plan version it STARTED at, and the reviewer's
  ///     model. A second write path would re-derive all three and could disagree with the one the
  ///     cursor reads - the silent-discard defect in a new coat.</para>
  ///     <para>A CONTAINER WITH NO CHAIN MACHINERY REFUSES with a typed error, never a success:
  ///     reporting 'recorded' while writing nothing is the failure this issue exists to
  ///     close.</para></summary>
  /// <param name="sp">The container, resolved lazily so this costs nothing until a review is
  ///     recorded.</param>
  /// <param name="draft">What the reviewer stated.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<Result<PlanReview>> RecordReviewAsync(IServiceProvider sp,
      PlanReviewDraft draft, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(draft);
    if (sp.GetService<IPlanReviewStore>() is not { } reviews
        || sp.GetService<RootSessionIdentity>()?.Id is not { } reviewer)
    {
      return Result.Failure<PlanReview>(new DomainError("ReviewUnsupported",
          "this container has no plan review store, so the verdict was NOT saved."));
    }

    // THE REVIEWER'S MODEL IS THE SESSION'S RESOLVED MODEL (issue #216 D6): a verdict's
    // provenance is part of the verdict, and the same session can be resumed on a different one.
    //
    // THE PLAN'S CURRENT VERSION IS WHAT IS JUDGED. This was the chain's recorded start version
    // while a review step lived inside a chain; with the review step gone, the reviewer is the
    // stakeholder reading the plan as it stands, so the version it saw is the version the store
    // holds now.
    Result<Plan> plan = await sp.GetRequiredService<PlanService>()
        .GetAsync(draft.PlanId, ct).ConfigureAwait(false);
    if (!plan.IsSuccess)
    {
      return Result.Failure<PlanReview>(plan.Error);
    }

    PlanReview review = new(0, draft.PlanId, plan.Value.Version, draft.Verdict,
        reviewer.ToString(), sp.GetService<ModelConfig>()?.ModelId, draft.Scores, draft.Findings,
        draft.Notes, DateTimeOffset.UtcNow);
    return await reviews.CreateAsync(review, ct).ConfigureAwait(false);
  }
  /// <summary>The completion gate's two domain ports and the floor's turn ledger (issues
  ///     #283, #304).
  ///     <para>WHY ITS OWN METHOD: <c>AddPersistenceServices</c> is at the length limit S138
  ///     enforces, and these are one subject - 'who may claim completion, and what may never be
  ///     claimed at all'. The Plan Domain asks through its own port, answered by the ONE Tool
  ///     Domain evaluator over the session's ONE shell ledger; the commit notice asks the same
  ///     port so the two attach points cannot disagree.</para>
  ///     <para>THE GATE IS REGISTERED HERE, not beside the verification ledger, because it reads
  ///     that ledger and the workspace snapshot together: one container is one session, and one
  ///     session is one ledger.</para>
  ///     <para>THE FLOOR LEDGER IS REGISTERED HERE TOO because it is the other half of the same
  ///     floor: one instance per container, because one container is one session's turn.
  ///     </para></summary>
  private static IServiceCollection AddCompletionGatePorts(this IServiceCollection wired)
  {
    return wired
        .AddSingleton(sp => new CompletionGate(
            sp.GetRequiredService<IVerificationLedger>(),
            sp.GetRequiredService<IWorkspaceSnapshotAccess>(),
            () => sp.GetRequiredService<IWorkspaceAnchorScope>().Current
                ?? sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot))
        .AddSingleton<IPlanCompletionGate>(sp => new StateServicePlanCompletionGate(
            sp.GetRequiredService<CompletionGate>()))
        .AddSingleton<ICommitCompletionNotice>(sp => new PlanCompletionGateCommitNotice(
            sp.GetRequiredService<IPlanCompletionGate>()))
        .AddSingleton<ChainFloorLedger>()
        // THE FLOOR'S ENACTMENT (issue #304 D4, wired by #323): the reader of the ledger the
        // exec engine trips. Registered HERE rather than constructed only by the Desktop's
        // factory because the turn that trips the floor runs in the ChildHost, and the host must
        // be able to resolve it from its own container - an app-only construction would leave the
        // host unable to read the ledger it filled.
        .AddSingleton<ChainFloorService>();
  }

  /// <summary>The chain record's READ-ONLY views: the orphan check (issue #317 D7) and the
  ///     telemetry report (issue #309), registered together because both answer questions
  ///     ABOUT chains rather than mutating one.
  ///     <para>THE ORPHAN CHECK answers 'which chains lost their workspace' across workspaces by
  ///     definition, so it is its own read-only port rather than a widening of
  ///     <c>IChainStore</c>. The telemetry report answers 'how did these chains actually run',
  ///     measured from persisted rows against thresholds fixed in advance.</para>
  ///     <para>Its own method for the reason every grouped registration here has one:
  ///     <c>AddPersistenceServices</c> is at the length limit S138 enforces.</para></summary>
  private static IServiceCollection AddChainReadServices(this IServiceCollection wired)
  {
    return wired
        .AddSingleton<IChainWorkspaceQuery, SqliteChainWorkspaceQuery>()
        .AddSingleton<ChainOrphanQuery>()
        .AddChainTelemetryServices();
  }

  /// <summary>Chain telemetry (issue #309): the report that measures how chains actually ran,
  ///     against thresholds fixed in a durable artifact before the first measurement.
  ///     <para>FOUR READ PORTS, ONE COMPUTATION. Each source answers one question the report needs
  ///     — the chain record's execution columns, the usage ledger's totals for the sessions a
  ///     chain started, the plan review record plus each plan's current version, and the
  ///     subagent-era baseline. The arithmetic itself is the Agent Domain's pure
  ///     <c>ChainTelemetry</c>, so it is testable with no database and the same rows always
  ///     produce the same numbers.</para>
  ///     <para>THE THRESHOLD SOURCE IS SEPARATE AND THAT IS THE POINT (D5): it reads workspace
  ///     state, and the report REFUSES without it — so 'the bounds were fixed before the
  ///     measurement' is enforced by the code path rather than asserted in a comment.</para>
  ///     <para>Its own method because <c>AddPersistenceServices</c> is at the length limit S138
  ///     enforces — the same reason <c>AddPlanServices</c>, <c>AddChainServices</c> and
  ///     <c>AddLedgerViewServices</c> exist.</para></summary>
  private static IServiceCollection AddChainTelemetryServices(this IServiceCollection wired)
  {
    return wired
        .AddSingleton<IChainTelemetrySource>(sp => new SqliteChainTelemetrySource(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<IChainSessionCostSource, SqliteChainSessionCostSource>()
        .AddSingleton<IChainReviewTelemetrySource>(sp => new SqliteChainReviewTelemetrySource(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<IChainBaselineSource>(sp => new SqliteChainBaselineSource(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton<IChainThresholdSource, StateChainThresholdSource>()
        .AddSingleton<ChainTelemetryService>()
        .AddSingleton(sp => new ChainTelemetryCapabilityProvider(
            sp.GetRequiredService<ChainTelemetryService>(),
            sp.GetRequiredService<IChainStore>()));
  }

  /// <summary>The composite skill catalog, its hot-reload watcher, the registry service and tools,
  ///     and the shared skill-invocation core.
  /// </summary>
  private static IServiceCollection AddSkillServices(IServiceCollection wired, AgentSettings settings)
  {
    return wired
        // Composite skill catalog (skill-routing Phase 1, Task 7): built-ins plus
        // file skills loaded through the directory-source ACL from the resolved
        // skill-directory configuration. When nothing is configured the composite
        // is behavior-identical to the bare embedded catalog it replaced. The
        // concrete registration stays so anything resolving the embedded catalog
        // directly keeps doing so; the skill tools and the bootstrap prompt
        // provider resolve ISkillCatalog and see the merged view.
        .AddSingleton<EmbeddedSkillCatalog>()
        .AddSingleton<ISkillDirectorySource, DirectorySkillSource>()
        .AddSingleton(sp => new CompositeSkillCatalog(
            sp.GetRequiredService<EmbeddedSkillCatalog>(),
            sp.GetRequiredService<ISkillDirectorySource>(),
            sp.GetRequiredService<ResolvedSkillDirectories>().List))
        .AddSingleton<ISkillCatalog>(sp => sp.GetRequiredService<CompositeSkillCatalog>())
        // Out-of-band notice seam (issue #269): the transcript sink belongs to the host
        // UI, but container services post to it from background paths. It used to be
        // resolved as AgentSession, which is registered NOWHERE - every post threw and
        // each caller swallowed it, so reload announcements never reached the transcript.
        // The session binds its own PostNotice to this carrier at construction, and a
        // container nobody attached to (a headless host) drops notices by contract.
        .AddSingleton<SessionNoticeSink>()
        // Hot reload (spec #26): ONE watcher + reloader per container. Every container that
        // registers the watcher STARTS it at its build site (AgentSessionFactory and
        // SessionHost both call AgentComposition.StartSkillHotReload): production turns run
        // in the ChildHost process, so an app-side-only start left every real session's
        // watcher inert and a skill added mid-session invisible forever (issue #269).
        .AddSingleton(sp => new SkillDirectoryReloader(
            () => sp.GetRequiredService<Conversation>(),
            notice => sp.GetRequiredService<SessionNoticeSink>().Post(notice)))
        .AddSingleton(sp => new SkillDirectoryWatcher(
            sp.GetRequiredService<CompositeSkillCatalog>(),
            diff => sp.GetRequiredService<SkillDirectoryReloader>().Announce(diff),
            sp.GetRequiredService<ResolvedSkillDirectories>().List))
        // Skill registry (plan #29): one service per container; the resolvers
        // read the same settings and resolved-directories the watcher uses.
        .AddSingleton(sp => CreateSkillRegistryService(sp, settings))
        .AddSingleton(sp => new SkillSearchTool(sp.GetRequiredService<SkillRegistryService>()))
        .AddSingleton(sp => new SkillRegistryTool(sp.GetRequiredService<SkillRegistryService>()))
        // Skill invocation channel (plan #30): ONE shared core — the Desktop's
        // slash input and the skill_invoke tool resolve through the same
        // SkillInvocationService; the tool reaches it through the port and
        // appends out-of-turn through the conversation sink (both seams live in
        // the Tool Domain; Conversation Domain references Tool Domain, never the
        // reverse).
        .AddSingleton<SkillInvocationService>()
        .AddSingleton<ISkillInvocationPort>(sp => new SkillInvocationPortAdapter(
            sp.GetRequiredService<SkillInvocationService>()))
        .AddSingleton<IConversationSink>(sp => new ConversationSinkAdapter(
            () => sp.GetRequiredService<Conversation>()))
        .AddSingleton(sp => new SkillInvokeTool(
            sp.GetRequiredService<ISkillInvocationPort>(),
            sp.GetRequiredService<IConversationSink>(),
            notice => sp.GetRequiredService<SessionNoticeSink>().Post(notice)))
        // The session-request channel (issue #234): the per-container carrier of the LIVE
        // root turn's session-request emitter. Two callers ride it - the compaction handoff
        // (RootRunHost) and the chain start port - because the act is identical: start a
        // session in this workspace and answer with its id.
        .AddSingleton<SessionRequestChannel>()
        .AddSingleton<Func<DateTimeOffset>>(_ => () => DateTimeOffset.UtcNow);
  }

  /// <summary>The root inbox, the mailbox stores, and the supervisor and mailbox registries.
  /// </summary>
  private static IServiceCollection AddMailboxServices(IServiceCollection wired)
  {
    return wired
        // The progress ledger (issue #93): the model-facing read surface for a running
        // child's mid-run activity. Constructed eagerly here: DI is lazy and NOTHING else
        // resolves it, so a plain registration would never subscribe. It feeds agent.status
        // only.
        .AddSingleton(sp =>
        {
          AgentProgressLedger ledger = new();
          _ = sp.GetRequiredService<IAgentEvents>().Subscribe(ledger);
          return ledger;
        })
        .AddSingleton<IStateChangeBus, InProcessStateChangeBus>()
        .AddSingleton<IAgentInbox>(_ => new BoundedAgentMailbox())
        .AddSingleton<IAgentEvents, InProcessAgentEvents>()

        .AddSingleton<AgentSupervisorRegistry>()
        .AddSingleton<AgentMailboxRegistry>();
  }

  /// <summary>The agent-run stack: the workspace anchor scope, the run services, and the run loop
  ///     that executes an agent's conversation. The runtime itself is registered elsewhere: the wire
  ///     runtime by the core (every conversation runs in its own host), the in-process one only by
  ///     hosts that opt in through <see cref="AddInProcessAgentRuntime"/>.
  /// </summary>
  private static IServiceCollection AddAgentRunServices(IServiceCollection wired)
  {
    return wired
        // The workspace anchor scope (worktree ladder, T7): one instance per session
        // container, written by the spawner around an anchored child's run and read
        // by the exec engine's workspace resolver. AsyncLocal-backed, so the anchor
        // flows down a child's async flow and never leaks into concurrent runs.
        .AddSingleton<IWorkspaceAnchorScope, SessionWorkspaceAnchorScope>()
        .AddSingleton(sp => new AgentRunServices(
            sp.GetRequiredService<IModelProviderFactory>(),
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<IToolRegistry>(),
            sp.GetRequiredService<ISystemPromptProvider>(),
            sp.GetRequiredService<AgentRunOptions>(),
            sp.GetRequiredService<IAgentHeartbeat>(),
            sp.GetRequiredService<IAgentEvents>(),
            sp.GetRequiredService<IWatchdogEventStore>(),
            InboxFor: id => sp.GetRequiredService<AgentMailboxRegistry>().InboxFor(id),
            AnchorScope: sp.GetRequiredService<IWorkspaceAnchorScope>(),
            Cleanliness: sp.GetRequiredService<IWorkspaceCleanlinessCheck>(),
            SupervisorFor: id => sp.GetRequiredService<AgentSupervisorRegistry>().Find(id),
            // A child's images land in its OWN session folder, so two runs never overwrite
            // each other's images.
            ImagesFor: sessionId => new SessionImageStore(sessionId),

            // Spawn-boundary invariant (issue #124): production wiring demands a provider
            // binding on every begin-run — an unbound record fails loudly (Failed + audit
            // row) instead of looping without model calls. The spawn stamp above always
            // supplies one; this is the second net under it.
            ProviderRequired: true,
            // Children record their usage rows to the same append-only log (issue #270),
            // keyed by their own agent id.
            EventLog: sp.GetRequiredService<IAgentEventLog>(),
            // Every run stamps the same prices and workspace as the root (issue #23);
            // a run's usage rows carry its own agent id, which is its session (#24).
            UsagePrices: sp.GetRequiredService<IUsagePriceSource>(),
            WorkspaceId: sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
        .AddSingleton(sp => new AgentRunLoop(
            sp.GetRequiredService<AgentRunServices>(),
            sp.GetRequiredService<SessionModelPreferences>(),
            sp.GetRequiredService<IContextWindowSource>(),
            sp.GetRequiredService<IModelProviderResolver>()));
  }

  /// <summary>The query handlers, the link registry, the spawn-graph handler, and the capability
  ///     providers every agent surface shares.
  /// </summary>
  private static IServiceCollection AddCapabilityServices(IServiceCollection wired)
  {
    return wired
        .AddSingleton<IAgentQueries, AgentQueries>()
         // THE LAUNCH PORT (issue #338): the third caller of the session-request channel, wired
         // beside the agent provider that asks through it. A container with no live turn still
         // resolves the port - the channel itself refuses an unreachable request with its own
         // typed code, which is the failure the caller must read rather than a registration-time
         // absence it cannot.
         .AddSingleton<IAgentLaunchCommand>(sp => new WireAgentLaunchPort(
             sp.GetRequiredService<SessionRequestChannel>(),
             sp.GetRequiredService<IWorkspaceContext>().WorkspaceId))
         .AddSingleton(sp => new AgentCapabilityProvider(new AgentProviderServices(
                 sp.GetRequiredService<IAgentQueries>(),
                 sp.GetRequiredService<IAgentRuntime>(),

                 Clock: TimeProvider.System,
                 Progress: sp.GetRequiredService<AgentProgressLedger>(),
                 Launcher: sp.GetRequiredService<IAgentLaunchCommand>(),
                 // A launch from a session holding a live chain step claim moves the claim
                 // to the successor: the handoff continues the same attempt.
                 Chains: sp.GetRequiredService<ChainService>(),
                 SessionId: () => sp.GetRequiredService<RootSessionIdentity>().Id?.ToString())))
        .AddSingleton(_ => EvidenceOptions.Default)
        .AddSingleton<IEvidenceRunner, CSharpEvidenceRunner>()
        // The state-change publisher (issue #318) is WIRED INSIDE THE SERVICE'S OWN FACTORY,
        // for the reason PlanChangePublisher and ChainChangePublisher are: DI is lazy and nothing
        // resolves the publisher by name, so a separate registration would never be constructed -
        // it would subscribe to nothing and every state change would fire into no listener.
        // Wiring it as StateService is built makes the subscription a property of the service
        // existing at all, which is the only ordering that cannot be forgotten.
        //
        // WHY A TRANSLATION IS NEEDED AT ALL: IStateChangeBus is IN-PROCESS, while every
        // production turn runs in the ChildHost process. A rail view subscribes the APP
        // container's stream, so without this the ledger view would listen to a bus nobody
        // publishes on and stay silently stale forever while every unit test passed.
        .AddSingleton<IStateService>(sp =>
        {
          StateService service = new(
              sp.GetRequiredService<IStateStore>(),
              sp.GetRequiredService<IEvidenceRunner>(),
              sp.GetRequiredService<IWorkspaceContext>(),
              sp.GetRequiredService<IStateChangeBus>());
          _ = new StateChangePublisher(sp.GetRequiredService<IStateChangeBus>(),
              sp.GetRequiredService<IAgentEvents>(),
              () => AgentRunLoop.RunningChild?.Id
                  ?? sp.GetRequiredService<RootSessionIdentity>().Id
                  ?? AgentId.NewId());
          return service;
        })
        .AddSingleton<StateCapabilityProvider>()
        .AddSingleton(sp => new PlanCapabilityProvider(
            sp.GetRequiredService<PlanService>(),
            () => sp.GetRequiredService<RootSessionIdentity>().Id?.ToString(),
            // The completion gate (issue #283): 'Completed' is a completion claim, so it
            // requires a gate that passed since the newest workspace change. Abandoned is
            // never gated - it is the named exit every refusal points at.
            sp.GetRequiredService<IPlanCompletionGate>(),
            // The ownership gate (issue #301 D3): a session executing a chain step may
            // complete only that step. A session outside a chain passes straight through,
            // so the ordinary way a plan is worked is untouched.
            sp.GetRequiredService<IPlanStepOwnershipGate>(),
            // THE REVIEW WRITER (issue #320): plan.review records a verdict into the review
            // store through the chain's own service, so the record it writes is the one the
            // cursor reads. Null in a container that wired no chain machinery at all.
            (draft, ct) => RecordReviewAsync(sp, draft, ct),
            // The structure lock (2026-11-16): inserting, moving, or removing a step under a
            // running chain renumbers the positions its sessions are holding.
            sp.GetRequiredService<IPlanExecutionLock>()));
  }

  /// <summary>The capability registry and its deferred factory - the deadlock-safe lazy resolution
  ///     the registration comments describe.
  /// </summary>
  private static IServiceCollection AddCapabilityRegistry(IServiceCollection wired)
  {
    return wired
        .AddSingleton<ICapabilityRegistry>(sp =>
            CapabilityRegistry.Create(AgentSurface(sp, sp.GetRequiredService<AgentToolsProvider>())))
        // MUST stay lazy inside this closure: the agent surface reaches back to
        // IExecEngine (agent -> spawn -> tool registry -> exec tool), so building any
        // registry eagerly here would re-enter this not-yet-finished singleton and
        // park forever on the container's in-progress slot (TLC-proven deadlock,
        // DiResolution.tla). Deferred like the Lazy<> wiring this replaced.
        .AddSingleton<Func<ICapabilityRegistry>>(sp =>
        {
          Lazy<ICapabilityRegistry> root = new(() => CapabilityRegistry.Create(
                  AgentSurface(sp, sp.GetRequiredService<AgentToolsProvider>())));
          AgentToolsProvider tools = sp.GetRequiredService<AgentToolsProvider>();
          ConcurrentDictionary<string, ICapabilityRegistry> anchored = new(StringComparer.Ordinal);

          // Dispatch-time resolution (R1 + capability-surface re-rooting): the ambient
          // running child's contract decides the surface. An anchored contract serves the
          // memoized ANCHORED provider registry - every IWorkspaceScopedTool re-rooted at
          // the anchor, advertisement untouched - so the child's exec scripts reach
          // read/write/edit/git AT THE ANCHOR. Grants then wrap outermost:
          // Filtered(Anchored(session)), the loop registry's documented order.
          ICapabilityRegistry ResolveSurface()
          {
            ICapabilityRegistry resolved = ResolveGrantedSurface();
            // A HANDOFF TURN EXPOSES ONE ACT, read HERE and not when the registry was
            // built: an ambient value captured at construction would narrow the surface for
            // the rest of the session, and the turn that asked for it would be the only one
            // that ever got it back.
            return HandoffLedger.Current is { IsHandoffTurn: true }
                ? new SingleActionCapabilityRegistry(resolved,
                    AgentCapabilityProvider.ProviderId, AgentCapabilityProvider.LaunchActionName)
                : resolved;
          }

          ICapabilityRegistry ResolveGrantedSurface()
          {
            AgentRecord? running = AgentRunLoop.RunningChild;
            if (running is null)
            {
              return root.Value;
            }

            // Decode once: the same contract feeds the anchor branch and the grant filter.
            SpawnContract contract = running.Contract is { } contractJson
                ? SpawnContract.Decode(contractJson)
                : new SpawnContract();

            ICapabilityRegistry surface = contract.WorkspaceRoot is { } anchor
                ? anchored.GetOrAdd(anchor, a => CapabilityRegistry.Create(AgentSurface(sp, tools.RootedAt(a))))
                : root.Value;

            if (contract.DecodedEffectiveTools is { } effective)
            {
              AgentId agentId = running.Id;
              surface = new FilteredCapabilityRegistry(surface, effective,
                  onDenial: name => AuditGrantDenial(sp, agentId, name));
            }

            return surface;
          }

          return () => ResolveSurface();
        });
  }

  /// <summary>The exec engine, the exec tool, and the loop's tool registry — which holds
  ///     exec and nothing else (issue #288).
  /// </summary>
  private static IServiceCollection AddExecAndLoopRegistry(IServiceCollection wired)
  {
    return wired
        .AddSingleton<IExecEngine>(sp => new CSharpScriptExecEngine(
            sp.GetRequiredService<Func<ICapabilityRegistry>>(),
            // Registry and workspace are both resolved per execution so concurrent
            // sessions in one process each see their own context, never a stale
            // construction-time value pinned to whichever container was built first.
            // An anchored child run lifts the workspace anchor scope around its loop
            // (T7), so its exec scripts resolve Workspace at the CHILD's anchor; the
            // session workspace is the fallback whenever no anchored run is ambient.
            () => sp.GetRequiredService<IWorkspaceAnchorScope>().Current
                ?? sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot,
            // Verification sink (spec #24): every completed Shell run lands in the
            // session's ledger; resolved per execution like the workspace.
            () => sp.GetRequiredService<IVerificationLedger>(),
            // The change report (issue #283): the engine snapshots the workspace before
            // and after every run and reports what actually changed. The ACL walks the
            // filesystem, never git - the harness does not assume a repository exists.
            sp.GetRequiredService<IWorkspaceSnapshotAccess>(),
            // The universal floor (issue #304): resolved per execution like the workspace and
            // the verification sink, so concurrent sessions in one process each refuse against
            // their own ledger and park their own chain.
            () => sp.GetRequiredService<ChainFloorLedger>(),
            // The context-handoff spawn refusal (plan #249): Shell is a script global, so the
            // narrowed capability registry does not reach it. Resolved per execution like the
            // floor, so concurrent sessions in one process each see their own turn.
            () => HandoffLedger.Current is { IsHandoffTurn: true }))
        .AddSingleton<ITool>(sp => new ExecTool(
            sp.GetRequiredService<IExecEngine>(),
            sp.GetRequiredService<ExecOptions>(),
            sp.GetRequiredService<IExecActivitySink>()))
        // EXEC IS THE ONLY TOP-LEVEL TOOL (issue #288). Every other capability — the
        // file, document, database, git, skill, MCP, computer and OpenRouter tools alike —
        // is reached as Tools.* INSIDE an exec program, through the capability registry
        // above. The split used to be arbitrary: six tools were reachable both ways and
        // twenty-two only inside exec, with nothing deciding which side a tool landed on,
        // and a model that read its tool list literally called 'read' at top level and got
        // Error [UnknownTool] for the most obvious verb in any coding task. One door, one
        // map (ExecGuide plus the rendered action reference), no ambiguity. The image
        // channel is what makes this possible: nested ToolResult.Images ride the exec run
        // result (ExecRunResult.Images) and out through ExecTool, so read_image, docx
        // extract, pdf render and computer screenshots still reach the model.
        //
        // The settings gate still governs: a disabled computer tool is not bound into the
        // capability surface, so moving it inside exec can never make it reachable.
        .AddSingleton<IToolRegistry>(sp =>
            new ToolRegistry([sp.GetRequiredService<ITool>()]));
  }

  /// <summary>The composite system prompt: skills bootstrap and listing, the static identity and
  ///     stakeholder-voice guidance, the exec guide, context hygiene, computed values, the
  ///     hardening rule, trusted directories, the chain contract, and any
  ///     frontend-appended providers.
  /// </summary>
  private static IServiceCollection AddSystemPrompts(IServiceCollection wired, AgentHostOptions host)
  {
    return wired
        .AddSingleton<ISystemPromptProvider>(sp => new CompositeSystemPromptProvider(
        [
            new SkillsBootstrapPromptProvider(sp.GetRequiredService<ISkillCatalog>(),
                sp.GetRequiredService<ICommitStyleProvider>()),
                new SkillsListingPromptProvider(sp.GetRequiredService<ISkillCatalog>(),
                    sp.GetRequiredService<ResolvedSkillDirectories>().List),
                new StaticPromptProvider(
                    "You are eThang Agent, an AI coding agent for Windows. Work in the current " +
                    "workspace, prefer the provided tools over guessing, and keep responses tight."),
                // The voice guidance sits next to the identity it qualifies: it governs how
                // every answer is addressed, so it precedes the operating guidance below.
                new StakeholderVoicePromptProvider(),
                new ExecGuidePromptProvider(
                    new Lazy<ICapabilityRegistry>(() => sp.GetRequiredService<ICapabilityRegistry>())),
                new ContextHygienePromptProvider(),
                // What an @ reference is: a pointer the user wrote, never content the harness
                // fetched. The model decides whether to read it.
                new ReferencesPromptProvider(),
                // Computed values and the hardening rule are operating rules like hygiene:
                // always on, for root and children alike.
                new ComputedValuesPromptProvider(),
                new HardeningPromptProvider(),
                 // Trusted directories (issue #96): renders EMPTY when nothing is approved,
                 // so a session with no approvals keeps a byte-identical prompt.
                 new TrustedDirectoriesPromptProvider(
                     sp.GetRequiredService<ResolvedTrustedDirectories>().List),
                 // The PATH tools the user ticked (plan #209): renders EMPTY when nothing is
                 // ticked or nothing ticked resolves, so a user who never opens the Tools page
                 // keeps a byte-identical prompt. Every name it announces resolved against the
                 // PATH at container build, so the model is never told about a tool it cannot run.
                 new AvailableToolsPromptProvider(
                     sp.GetRequiredService<ResolvedAvailableTools>().List),
                 // The chain contract (issue #311): renders EMPTY for a session that is not a
                 // chain step, so the ordinary way a user begins work keeps a byte-identical
                 // prompt. The contract is read from the CARRIER rather than built here because
                 // only a launcher knows which chain step a session is - and the carrier is
                 // filled before the container hands the session out.
                 new ChainContractPromptProvider(
                     sp.GetRequiredService<ChainContractCarrier>().Contract),
                ..host.ExtraPromptProviders,
        ]));
  }

  /// <summary>The root agent's collaborators: child options, the image capability, the computer
  ///     access provider, model preferences, the lazy root holder and resolver, and the root turn handler.
  /// </summary>
  private static IServiceCollection AddRootAgentServices(IServiceCollection wired, AgentSettings settings,
      string providerName, ModelConfig defaultModel, IComputerAccessProvider? computerAccessProvider)
  {
    return wired
        .AddSingleton(subAgents(settings, defaultModel.ModelId))
        // Root agent is built lazily on the first turn (and rebuilt on every model
        // change) by RootAgentHolder; the root is NOT known at container build time.
        // The holder reuses the shared
        // Conversation/provider/tools/system-prompt so a rebuild preserves all message history.
        .AddSingleton<SessionImageInputCapability>()
        // F4 (fix round 5): the registry + provider are PROCESS-level. A host either
        // supplies one (the session factory mints it once) or the first container
        // builds it - but never one per session container, or each session would own
        // its own ObservationLedger/FrameRegistry/lease over one broker connection.
        .AddSingleton(sp => computerAccessProvider ?? new BrokerComputerAccessProvider(
            new BrokerRegistry(
                () => Path.Combine(AppContext.BaseDirectory, "eThangAgent.ComputerUse.Host.exe"),
                BrokerRegistry.DefaultPipeNameFor),
            new VisionAccess()))
        .AddSingleton<SessionModelPreferences>()
        // The vision fact an image-bearing surface answers from when no turn runs in this
        // container: the app hands every turn to a conversation host, so the root agent here is
        // never built and the session's own selection is what states the capability.
        .AddSingleton<SessionVisionCache>()
        .AddSingleton<RootSessionIdentity>()
        // Spec D9: ONE continuous transcript sink per container, shared by the root agent
        // (which subscribes it to the conversation) and the end-of-turn lifecycle (which
        // reads its flushed baseline so nothing is appended twice). The root id is read
        // through the carrier LAZILY: the factory fills RootSessionIdentity only after the
        // container builds, and the sink is constructed before that.
        .AddSingleton(sp => new RootTranscriptSink(
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<Conversation>(),
            () => sp.GetRequiredService<RootSessionIdentity>().Id))
        .AddSingleton(sp => new RootAgentHolder(
            sp.GetRequiredService<IModelProvider>(),
            sp.GetRequiredService<Conversation>(),
            sp.GetRequiredService<IToolRegistry>(),
            dependencies: new RootDependencies(
                SystemPrompt: sp.GetRequiredService<ISystemPromptProvider>(),
                TranscriptSink: sp.GetRequiredService<RootTranscriptSink>(),
                // The session's one image store: a server-side image tool's artifact is
                // persisted and NAMED by its absolute path, so the user sees the picture and
                // the model can read_image it later. Without this hand-off the loop takes its
                // null-store branch and writes nothing at all.
                Images: sp.GetRequiredService<IImageStore>(),
                EventLog: sp.GetRequiredService<IAgentEventLog>(),
                // The root loop's mailbox facts (issue #253 B3): the drain naming which
                // steering messages it consumed is what releases the app's pinned echo.
                Events: sp.GetRequiredService<IAgentEvents>(),
                // The usage ledger's write-time prices and workspace (issue #23): the
                // same price source the children stamp with, so a session's rows and its
                // subagents' rows are priced on one basis.
                UsagePrices: sp.GetRequiredService<IUsagePriceSource>(),
                WorkspaceId: sp.GetRequiredService<IWorkspaceContext>().WorkspaceId,
                // The session's ordered model list, walked one entry at a time with each entry
                // resolved to the vendor that serves it.
                ModelWalk: new ModelWalkSource(
                    sp.GetRequiredService<SessionModelPreferences>(),
                    providerName,
                    sp.GetRequiredService<IModelProviderResolver>()),
                // The catalog lookup the pressure phase plans a prune against, so a backup
                // model that serves an attempt is pruned against ITS window.
                WindowSource: sp.GetRequiredService<IContextWindowSource>()),
            // The persisted root session id keys OpenRouter sticky sessions (prompt
            // caching): read lazily — the factory sets RootSessionIdentity AFTER the
            // container builds, so a raw value here would always be null.
            sessionIdSource: () => sp.GetRequiredService<RootSessionIdentity>().Id?.ToString()))
        .AddSingleton(sp => new RootAgentResolver(
            new RootModelContext(
                sp.GetRequiredService<IAgentStore>(),
                sp.GetRequiredService<RootSessionIdentity>(),
                Providers.FallbackModelId(providerName),
                defaultModel.MaxTokens,
                defaultModel.Temperature,
                sp.GetRequiredService<IContextWindowSource>(),
                sp.GetRequiredService<IModelProviderResolver>()),
            sp.GetRequiredService<SessionModelPreferences>()))
        .AddSingleton(sp => new SendMessageCommandHandler(
            agent: null,
            sp.GetRequiredService<Conversation>(),
            sp.GetRequiredService<IAgentInbox>(),
            rootTurn: new RootTurnServices(
                sp.GetRequiredService<RootAgentHolder>(),
                sp.GetRequiredService<RootAgentResolver>()),
            verification: new VerificationCollaborators(
                sp.GetRequiredService<VerificationGate>(),
                ChangedFilesResolver(sp))))
        .AddSingleton<IConversationContextService>(sp => new ConversationContextServiceAdapter(sp.GetRequiredService<Conversation>()))
        // The end-of-turn append shares the container's sink, so its skip boundary IS what
        // the continuous write already persisted.
        .AddSingleton(sp => new RootSessionLifecycle(
            sp.GetRequiredService<IAgentStore>(),
            sp.GetRequiredService<RootTranscriptSink>()));
  }

  /// <summary>The verification ledger, its specifications and gate, and the skill-directory carriers
  ///     every container resolves.
  /// </summary>
  private static IServiceCollection AddVerificationServices(IServiceCollection wired, AgentSettings settings)
  {
    return wired
        // Skill-directory config rides EVERY container (skill-routing Phase 1): the
        // factory fills the carrier at open/resume, and the RemoteHost block below
        // overlays the values onto the settings JSON - so BOTH containers (the app's
        // and the remote ChildHost's) resolve the same config shape from
        // AgentSettings. Unconditional registration: not remote resolves nulls, the
        // empty directory list, and nothing else changes.
        .AddSingleton<IVerificationLedger, SessionVerificationLedger>()
        .AddSingleton<SessionAdvisoryDiagnosticsLedger>()
        .AddSingleton<LspDaemonExePathOverride>()
        // The workspace watcher belongs to the workspace root, shared by every session over it.
        // This container owns a HOLD on it, so container disposal gives the hold back and the
        // watcher stops once no session over that root is left.
        .AddSingleton(sp => WorkspaceWatcherRegistry.Acquire(
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot,
            sp.GetRequiredService<IWorkspaceSnapshotAccess>()))
        // The daemon host resolves the SAME lease: its forwarding subscription is one
        // subscriber among the workspace's, never the watcher's owner.
        .AddSingleton(DaemonHost)
        // The two pipe accessors over that one host: the symbol tool's navigation and the
        // advisory diagnostics an edit consults. Singletons, so every tool in the container
        // reaches the same connection the claim gate uses.
        .AddSingleton(sp => LspDaemonSymbolAccess.Create(sp.GetRequiredService<LspDaemonHost>()))
        .AddSingleton(sp => LspAdvisoryDiagnosticsAccess.Create(sp.GetRequiredService<LspDaemonHost>()))
        // The language-servers page's three seams: the catalog the page lists, the installer
        // that places a server on this machine, and the workspace detection a prompt reads.
        // All three resolve in a container with no language server installed, because none
        // of them touches the disk until a caller asks it to.
        .AddSingleton<ILanguageServerCatalog, LanguageServerCatalog>()
        .AddSingleton<IWorkspaceLanguageDetector, WorkspaceLanguageDetector>()
        .AddSingleton<ILanguageServerInstaller>(sp => new LanguageServerInstaller(
            sp.GetRequiredService<ILanguageServerCatalog>(),
            sp.GetRequiredService<IAppPreferenceStore>(),
            Lsp.ACL.LspServerInstaller.DefaultRoot))
        // The rename action's write half: the same file seams and workspace root every other
        // mutating tool uses, so a computed rename is applied by the edit machinery rather than
        // by the model. One applier per container; it holds no per-call state.
        .AddSingleton<ILspRenameApplier>(sp => new LspRenameApplier(
            sp.GetRequiredService<IFileSystemAccess>(),
            sp.GetRequiredService<IFileWriteAccess>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot))
        .AddSingleton(sp => new VerificationGate(
            sp.GetRequiredService<IVerificationLedger>(),
            settings.VerificationGateEnabled))
        .AddSingleton<SkillDirectoriesCarrier>()
        .AddSingleton(_ => new ResolvedSkillDirectories(ResolveSkillDirectoriesFromSettings(settings)))
        // Trusted directories (issue #96) ride EVERY container the same way skill
        // directories do: the factory fills the carrier from the workspace preference at
        // open/resume, and the RemoteHost block overlays that raw value onto the settings
        // JSON - so BOTH containers (the app's and the host that actually runs the turns)
        // resolve the same approved external roots. Unconditional registration: not
        // remote resolves nulls, an empty root list, and nothing else changes.
        .AddSingleton<TrustedDirectoriesCarrier>()
        .AddSingleton(_ => new ResolvedTrustedDirectories(ResolveTrustedDirectoriesFromSettings(settings)))
        // The ticked PATH tools (plan #209) ride every container the same way: the factory
        // fills the carrier from the app preference at open/resume, and the RemoteHost block
        // overlays that raw value onto the settings JSON - so BOTH containers (the app's and
        // the host that actually runs the turns) announce the same tools. Unconditional
        // registration: a container with nothing ticked resolves an empty list and renders
        // nothing. Resolution reads the PATH, never a version, so it costs one file probe per
        // ticked name and no process spawn.
        .AddSingleton<PathToolsCarrier>()
        .AddSingleton(sp => ResolvedAvailableTools.Resolve(
            sp.GetRequiredService<PathToolsCarrier>().Stored))
        // Quoted-path grants: the second source of reach, filled when the app parses a message
        // that names an external path as @"...". It rides every container because the tools
        // resolve paths in the HOST, so the host needs the same set the app filled - which is
        // why the app carries it on the turn rather than leaving it behind.
        .AddSingleton<SessionPathGrants>()
        // The chain contract (issue #311) rides every container the same way: the launcher
        // fills the carrier when it starts a session FOR a chain step, and the RemoteHost
        // block overlays the value onto the settings JSON - because the HOST runs every
        // production turn, and a contract that did not travel would leave the prompt silent
        // in the only process that serves the model. Unconditional registration: a session
        // outside a chain resolves null and renders nothing.
        .AddSingleton<ChainContractCarrier>()
    // The stranded-claim repair: a session that opens on a chain step adopts a placeholder claim,
    // because opening is the first moment the real id exists and the only moment the repair can
    // run. Registered beside the carrier it reads, and unconditionally: a container with no chain
    // machinery resolves the service and the service refuses by name rather than doing nothing.
    .AddSingleton(sp => new ChainClaimAdoptionService(
        sp.GetRequiredService<IChainStore>(), sp.GetRequiredService<ChainService>()));
  }

  /// <summary>Registers the IN-PROCESS runtime as this container's <see cref="IAgentRuntime"/>.
  ///     PRODUCTION NEVER CALLS THIS FOR ITS ORCHESTRATION: every conversation runs in its own
  ///     host process (spec D6/D7), and the app's runtime is the wire runtime. Two kinds of
  ///     container do call it, both deliberately in-process — the ChildHost itself (its session
  ///     host runs the one agent it was handed, and a second remote hop would have no supervisor
  ///     and fail every start HostUnavailable) and test hosts that drive this composition
  ///     without a ChildHost. Last registration wins, so call it AFTER
  ///     <see cref="AddEThangAgentCore"/>.
  ///     <para>THE CONCRETE RUNNER IS REGISTERED EITHER WAY (issue #330 review F3): a host that
  ///     passes <paramref name="asOrchestrationRuntime"/> false still gets the
  ///     <see cref="InProcessAgentRuntime"/> it runs its OWN agent through, and only stops
  ///     claiming the orchestration seam. That is the shape <c>SessionHost.Create</c> needs: it
  ///     registers the host-launching runtime as the orchestration mechanism (D1/D2) and keeps
  ///     this one as the leaf executor. Passing true everywhere would leave the LAST
  ///     registration in charge, so a spawned agent would run in the conversation host and never
  ///     reach a host of its own.</para></summary>
  /// <param name="services">The container being built.</param>
  /// <param name="settings">The settings the runner's cap comes from.</param>
  /// <param name="asOrchestrationRuntime">True to also register this runner as the container's
  ///     <see cref="IAgentRuntime"/> — the pre-#330 behaviour every in-process test host relies
  ///     on. False keeps it reachable as the concrete leaf executor only.</param>
  public static IServiceCollection AddInProcessAgentRuntime(this IServiceCollection services,
      AgentSettings settings, bool asOrchestrationRuntime = true)
  {
    ArgumentNullException.ThrowIfNull(services);
    ArgumentNullException.ThrowIfNull(settings);
    // The channel is REMOVED, not merely shadowed: last-registration-wins only covers
    // IAgentRuntime, so a container that opts into the in-process runtime would otherwise
    // keep a RemoteRootTurnChannel wrapping a DISCONNECTED wire runtime - every turn would
    // travel to a transport with no connection and produce no delta, no settle, and no
    // error. The channel's presence IS the thin-client decision (see IRootTurnChannel), so
    // an in-process container must have none: the app then runs the turn locally.
    _ = services.RemoveAll<IRootTurnChannel>();
    IServiceCollection wired = services
          .AddSingleton(sp => new InProcessAgentRuntime(
              sp.GetRequiredService<AgentRunLoop>(),
              sp.GetRequiredService<IAgentStore>(),
              settings.SubAgents.MaxConcurrentAgents,
              sp.GetRequiredService<IAgentEvents>(),
              sp.GetRequiredService<AgentSupervisorRegistry>(),
              sp.GetRequiredService<AgentMailboxRegistry>()));
    return asOrchestrationRuntime
        ? wired.AddSingleton<IAgentRuntime>(sp => sp.GetRequiredService<InProcessAgentRuntime>())
        : wired;
  }

  /// <summary>Registers the HOST's orchestration runtime (issue #305 D1/D2): the
  ///     <see cref="IAgentRuntime"/> a conversation host resolves, which runs each agent in its
  ///     OWN host process instead of sharing this one. PRODUCTION HOSTS CALL THIS —
  ///     <c>SessionHost.Create</c> — because D1 retires the in-process child runtime as the
  ///     orchestration mechanism rather than keeping two ways to run an agent. Test hosts that
  ///     drive this composition without a ChildHost keep <see cref="AddInProcessAgentRuntime"/>.
  ///     <para>The cap comes from <see cref="HostCapacity.ForMachine"/> over
  ///     <see cref="IMachineResources"/> — a MEASUREMENT, never a setting (D2). A failed probe
  ///     yields the floor and the host still runs one agent.</para>
  ///     <para>Last registration wins, so call it AFTER <see cref="AddEThangAgentCore"/>; the
  ///     root-turn channel is removed for the same reason <see cref="AddInProcessAgentRuntime"/>
  ///     removes it — this container runs the turn locally.</para></summary>
  public static IServiceCollection AddHostLaunchingAgentRuntime(this IServiceCollection services,
      AgentSettings settings, string databasePath)
  {
    ArgumentNullException.ThrowIfNull(services);
    ArgumentNullException.ThrowIfNull(settings);
    ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
    _ = services.RemoveAll<IRootTurnChannel>();
    return services
        .AddSingleton(_ =>
        {
          // The machine probe is best-effort: an unreadable machine is a NAMED condition the
          // cap reports by falling to its floor, never an exception that kills the host build.
          Result<long> physical = new MachineResources().TotalPhysicalBytes();
          int cap = HostCapacity.ForProbe(physical.IsSuccess, physical.IsSuccess ? physical.Value : 0);
          return new HostAdmissionGate(cap);
        })
        .AddSingleton(sp =>
        {
          HostLaunchingRuntime runtime = new(
              settings,
              databasePath,
              sp.GetRequiredService<HostAdmissionGate>(),
              notice => sp.GetRequiredService<SessionNoticeSink>().Post(notice),
              // A launched host forwards its agent's agent events; the container that
              // launched it is what observes them, so they republish onto its own stream.
              sp.GetRequiredService<IAgentEvents>())
          {
            // Assigned after construction because the store is a sibling registration and the
            // runtime must not capture a provider that may be disposed under it.
            Store = sp.GetRequiredService<IAgentStore>(),
          };
          return runtime;
        })
        .AddSingleton<IAgentRuntime>(sp => sp.GetRequiredService<HostLaunchingRuntime>());
  }

  /// <summary>The out-of-process host supervisor and the wire runtime that IS this
  ///     container's <see cref="IAgentRuntime"/> (spec D6/D7): one supervisor per
  ///     conversation, keyed by the root session id, so two conversations in one workspace
  ///     get two hosts and two budgets.
  /// </summary>
  private static IServiceCollection AddRemoteHostServices(IServiceCollection wired, AgentSettings settings,
      Func<string>? hostExePath)
  {
    return wired
          .AddSingleton<SessionFilesCarrier>()
          .AddSingleton(sp => new RemoteHostSupervisor(
              ConversationIdOf(sp),
              Path.Combine(Path.GetTempPath(), "ethang-agent", RemoteHostSupervisor.ScratchFolderForConversation(ConversationIdOf(sp))),
              settings.WithWorkspaceRoot(sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot)
                  // The IDENTITY rides beside the root (issue #317 D5): the host scopes its
                  // durable rows to the id, and a host given only the path would fork a moved
                  // workspace's records.
                  .WithWorkspaceId(sp.GetRequiredService<IWorkspaceContext>().WorkspaceId)
                  .WithSessionFiles(
                  sp.GetRequiredService<SessionFilesCarrier>().Global,
                  sp.GetRequiredService<SessionFilesCarrier>().Workspace)
               .WithSkillDirectories(
                  sp.GetRequiredService<SkillDirectoriesCarrier>().Global,
                  sp.GetRequiredService<SkillDirectoriesCarrier>().Workspace)
               // Trusted directories (issue #96): the host runs every production turn, so
               // an approval that did not travel with the settings would be invisible to
               // the process that resolves the tool paths.
               .WithTrustedDirectories(sp.GetRequiredService<TrustedDirectoriesCarrier>().Stored)
               // The ticked PATH tools (plan #209) travel for the same reason: the prompt is
               // built host-side, so a list that stayed in the app would leave the announced
               // tools silent in the only process that serves the model.
               .WithPathTools(sp.GetRequiredService<PathToolsCarrier>().Stored)
               // The chain contract (issue #311) travels for the same reason: the prompt is
               // built host-side, so a contract that stayed in the app would leave the system
               // prompt silent in the only process that serves the model.
               .WithChainContract(sp.GetRequiredService<ChainContractCarrier>().Contract),
              sp.GetRequiredService<AppDatabase>().DatabasePath,
              // Host-health notices surface on the session transcript when the host UI
              // has attached its notice sink; headless hosts drop them.
              notice => sp.GetRequiredService<SessionNoticeSink>().Post(notice),
              // null keeps the default resolution (the repo's live build output, else
              // the copy shipped next to the app).
              hostExePath))
          // The runtime starts DISCONNECTED: RepairOrphansAsync -> AttachAsync owns
          // connecting (once), starting the pump, and reading the declared live set.
          // A connection attempt at registration would race the host's single accept.
          .AddSingleton(sp => new RemoteAgentRuntime(
               transport: null,
               settings.SubAgents.RootTurnBudget ?? RootTurnBudget.Default,
               // Agent-event forwarding (issue #245): the runtime republishes the host's
               // forwarded agent-event envelopes onto THIS session's stream, so the
               // Desktop's cell view, unread badge, and wake adapters observe remote
               // agents exactly like in-process ones.
               sp.GetRequiredService<IAgentEvents>()))
          .AddSingleton<IAgentRuntime>(sp => sp.GetRequiredService<RemoteAgentRuntime>())
          // Spec D6: the app-facing root-turn port. It rides the SAME runtime the
          // container's IAgentRuntime resolves, so a turn and the child operations share
          // one connection, one ownership set, and one set of bounds.
          // THE SUPERVISOR RIDES ALONG so a reconnect is a reconnect: this is the only
          // port that may reattach, and it does so through the one attach path that
          // launches a host. It is resolved on the first reconnect, not here: resolving it
          // eagerly would demand the published session id from every container that holds
          // this port, including one that never reconnects.
          .AddSingleton<IRootTurnChannel>(sp => new RemoteRootTurnChannel(
              sp.GetRequiredService<RemoteAgentRuntime>(),
              () => sp.GetRequiredService<RemoteHostSupervisor>()));
  }

  /// <summary>The conversation this container serves: the persisted root session id. The
  ///     supervisor keys its pipe name, scratch folder, and settings JSON on it, so it must
  ///     be published BEFORE anything resolves the supervisor — the factory sets it ahead of
  ///     orphan repair for exactly that reason.</summary>
  private static string ConversationIdOf(IServiceProvider sp) =>
      sp.GetRequiredService<RootSessionIdentity>().Id?.ToString()
      ?? throw new InvalidOperationException(
          "the root session id must be published before the host supervisor is resolved.");


  /// <summary>Starts this container's skill hot-reload watcher (issue #269).
  ///     <para>EVERY container that registers the watcher must call this after building,
  ///     because the watcher is inert until Start and the composite catalog memoizes its
  ///     first load - an unstarted watcher means a skill added while the session is open
  ///     stays invisible for the session's whole lifetime. The previous single call site
  ///     was the app factory, which production never reaches: every conversation runs its
  ///     turns in a ChildHost process that builds its own container.</para>
  ///     <para>Idempotent (the watcher's own Start is), and a container without the skill
  ///     registrations (a headless test stub) skips silently.</para></summary>
  public static void StartSkillHotReload(IServiceProvider services)
  {
    ArgumentNullException.ThrowIfNull(services);
    if (services.GetService(typeof(SkillDirectoryWatcher)) is SkillDirectoryWatcher watcher)
    {
      watcher.Start();
    }
  }

  /// <summary>Starts this container's language server at workspace start (issue #269
  ///     pattern): the daemon process and the language server begin warming when the
  ///     workspace starts, not on the first advisory query, symbol query, or edit.
  ///     <para>EVERY container that registers the daemon host must call this after
  ///     building, because the host connects lazily on the first query - an unstarted
  ///     host means the first query pays the full daemon + server start. The previous
  ///     single call site was the app factory, which production never reaches: every
  ///     conversation runs its turns in a ChildHost process that builds its own
  ///     container.</para>
  ///     <para>Idempotent (the host's own Start is), and a container without the daemon
  ///     registrations (a headless test stub) skips silently. A workspace holding no
  ///     detected language starts no daemon and is left unstarted, so a document workspace
  ///     pays nothing for a language server it cannot use.</para></summary>
  public static void StartLspDaemon(IServiceProvider services)
  {
    ArgumentNullException.ThrowIfNull(services);
    if (services.GetService(typeof(LspDaemonHost)) is LspDaemonHost daemon && daemon.HasLanguages)
    {
      _ = daemon.StartAsync();
    }
  }

  /// <summary>Resolves skill directories from the settings-carried stored lists - the
  ///     config shape a host built from serialized AgentSettings (the remote
  ///     ChildHost) resolves through. App-side containers REPLACE the
  ///     core's settings-sourced registration in AgentSessionFactory.BuildContainer,
  ///     where the raw preference values were just read from the store; the host
  ///     replaces it too - SessionHost calls this same resolver (shared composition
  ///     glue, public for the cross-assembly call; ref assemblies drop internals),
  ///     so remote children render the identical listing. The duplicate-path
  ///     rule matches the factory's resolution: parse validates shape only; a workspace
  ///     path equal (case-insensitive, full-path normalized) to an already-included
  ///     global path is skipped with no error - the global entry wins.</summary>
  /// <summary>Resolves the trusted directories from the settings-carried stored list -
  ///     the config shape a host built from serialized AgentSettings (the remote
  ///     ChildHost) resolves through. App-side containers REPLACE the core's
  ///     settings-sourced registration in AgentSessionFactory.BuildContainer with the
  ///     value they just read from the store; the host takes this path, so a remote
  ///     child and a host-run root turn see the identical approved roots.</summary>
  /// <summary>Resolves the settings-carried ticked-tool list - the config shape a host built
  ///     from serialized <see cref="AgentSettings" /> (the remote ChildHost) resolves through.
  ///     App-side containers REPLACE the core's settings-sourced registration in
  ///     AgentSessionFactory.BuildContainer with the value they just read from the store; the
  ///     host takes this path, so a remote child and a host-run root turn announce the
  ///     identical tools.</summary>
  public static ResolvedAvailableTools ResolveAvailableToolsFromSettings(AgentSettings settings)
  {
    ArgumentNullException.ThrowIfNull(settings);

    return ResolvedAvailableTools.Resolve(settings.PathTools);
  }

  public static IReadOnlyList<TrustedDirectory> ResolveTrustedDirectoriesFromSettings(AgentSettings settings)
  {
    ArgumentNullException.ThrowIfNull(settings);

    return TrustedDirectoryPreferences.Resolve(settings.TrustedDirectories);
  }

  public static IReadOnlyList<SkillDirectory> ResolveSkillDirectoriesFromSettings(AgentSettings settings)
  {
    ArgumentNullException.ThrowIfNull(settings);

    return AgentSessionFactory.ResolveSkillDirectories(
        settings.SkillDirectoriesGlobal, settings.SkillDirectoriesWorkspace,
        settings.WorkspaceRoot ?? string.Empty);
  }

  /// <summary>The provider ids this composition registers a transport for, in the order a
  ///     refusal names them. An id outside this set has no configuration, no transport, and no
  ///     catalog, so the composition refuses it rather than throwing from a switch.
  ///     </summary>
  private static IReadOnlyList<string> WiredProviders { get; } = ModelVendors.All;

  /// <summary>Wires every provider transport this settings value can serve: configuration,
  ///     a named HttpClient, and the typed IModelProvider client.
  ///     <para>BOTH VENDORS LIVE IN ONE CONTAINER, each behind its vendor id, so a session
  ///     whose recorded binding names one vendor still serves a model the other provides.
  ///     The recorded binding is the session's identity; it no longer decides which provider
  ///     exists.</para>
  ///     <para>CLOUDFLARE IS REGISTERED ONLY WHEN A CREDENTIAL EXISTS. A container without one
  ///     has no Cloudflare transport and no Cloudflare catalog, so the vendor is absent from
  ///     what a surface can offer rather than present and failing on every call.</para>
  ///     <para>THE NAMED PROVIDER'S REGISTRATIONS COME LAST, so a single resolve of
  ///     <see cref="IModelProvider"/> answers for the session's own vendor - which is what
  ///     every vendor-unaware consumer (the root holder, the run loop, the compactor) expects.
  ///     </para></summary>
  private static IServiceCollection AddProviderServices(
      IServiceCollection services, AgentSettings settings, string providerName)
  {
    IServiceCollection wired = AddOpenRouterTransport(services, settings);
    wired = AddCloudflareTransport(wired, settings, providerName);
    wired = wired.AddSingleton<IModelProviderResolver, ProviderResolver>();

    return providerName switch
    {
      Providers.OpenRouter => wired
          .AddHttpClient<IModelProvider, OpenRouterModelProvider>(client =>
          {
            client.Timeout = TimeSpan.FromSeconds(120);
            OpenRouterAppAttribution.Apply(client);
          })
          .Services,
      Providers.Cloudflare => wired
          .AddSingleton<IModelProvider>(sp => new CloudflareModelProvider(
              sp.GetRequiredService<IHttpClientFactory>().CreateClient(CloudflareHttpClientName),
              sp.GetRequiredService<CloudflareConfiguration>())),
      _ => throw new ArgumentOutOfRangeException(nameof(providerName), providerName, "Unknown provider id."),
    };
  }

  /// <summary>OpenRouter's configuration, its live key carriers, and the named HttpClient
  ///     every OpenRouter request goes through.</summary>
  private static IServiceCollection AddOpenRouterTransport(IServiceCollection services, AgentSettings settings)
  {
    string apiKey = settings.OpenRouter.ApiKey ?? throw new InvalidOperationException(
        $"Provider '{Providers.OpenRouter}' is selected but its API key is not configured. " +
        "Add the key under Settings (gear icon) before opening a session with it.");

    return services
        .AddSingleton(new OpenRouterConfiguration(apiKey, settings.OpenRouter.BaseUrl,
            ManagementKey: settings.OpenRouter.ManagementKey)
        {
          Retry = settings.OpenRouter.Retry ?? RetryPolicy.Default,
        })
        // The management key rides a LIVE carrier read at dispatch (the frozen
        // snapshot forced a session restart to pick a saved key up, 2026-10-08):
        // seeded from settings at build, pushed live by the host on save.
        .AddSingleton(new OpenRouterManagementKeyCarrier
        {
          Current = settings.OpenRouter.ManagementKey,
        })
        // The model key rides the same kind of LIVE carrier: a key saved mid-session
        // is pushed by the host and the next request presents it, instead of the
        // snapshot this container was built with.
        .AddSingleton(new OpenRouterApiKeyCarrier
        {
          Current = settings.OpenRouter.ApiKey,
        })
        // App attribution (openrouter.ai/docs/app-attribution): every request the
        // shared client sends — model calls and catalog fetches alike — identifies
        // the app. One Apply point covers the root and every remote child host,
        // which builds its container through this same composition.
        .AddHttpClient(OpenRouterHttpClientName, client =>
        {
          client.Timeout = TimeSpan.FromSeconds(120);
          OpenRouterAppAttribution.Apply(client);
        })
        .Services;
  }

  /// <summary>Cloudflare's configuration, its live credential carrier, and the named HttpClient
  ///     every Cloudflare request goes through.
  ///     <para>THE TRANSPORT IS REGISTERED WHETHER OR NOT A CREDENTIAL EXISTS. A credential can be
  ///     entered after a session is open, and a container that registered nothing for the vendor
  ///     could never serve the models that credential unlocks - the user would have to restart the
  ///     app for them to appear. The carrier is what makes the credential live: the catalog and
  ///     the provider read it at dispatch, and the host pushes a saved credential onto it.
  ///     </para>
  ///     <para>OPENING A SESSION ON THE VENDOR STILL REQUIRES THE CREDENTIAL, which is a
  ///     different question from whether the vendor's models can be listed.</para>
  ///     </summary>
  private static IServiceCollection AddCloudflareTransport(IServiceCollection services,
      AgentSettings settings, string providerName)
  {
    if (!settings.HasCloudflare && providerName == Providers.Cloudflare)
    {
      throw new InvalidOperationException(
          $"Provider '{Providers.DisplayName(Providers.Cloudflare)}' is selected but its account id and API token are "
          + "not configured. Add them under Settings (gear icon) before opening a session with it.");
    }

    CloudflareCredentialCarrier carrier = new();
    carrier.Set(settings.Cloudflare?.AccountId, settings.Cloudflare?.ApiToken,
        settings.Cloudflare?.GatewayId);

    CloudflareConfiguration configuration = new(
        settings.Cloudflare?.AccountId,
        settings.Cloudflare?.ApiToken,
        new Uri(CloudflareSettings.ApiBaseUrl),
        carrier,
        settings.Cloudflare?.GatewayId);

    return services
        .AddSingleton(carrier)
        .AddSingleton(configuration)
        .AddHttpClient(CloudflareHttpClientName, client => client.Timeout = TimeSpan.FromSeconds(120))
        .Services;
  }

  /// <summary>Wires every provider's model factory and catalog, keyed by vendor id, and then
  ///     the named provider's own registrations so a single resolve answers for it.
  ///     <para>A VENDOR'S CATALOG FAILURE IS ITS OWN: each catalog is a separate object behind
  ///     its own key, so a Cloudflare read that fails leaves the OpenRouter catalog intact and
  ///     the reverse.</para></summary>
  private static IServiceCollection AddModelServices(IServiceCollection services,
      string providerName)
  {
    IServiceCollection wired = AddOpenRouterModelServices(services);
    wired = AddCloudflareModelServices(wired);

    return providerName switch
    {
      // THE UNKEYED CATALOG IS THE SESSION'S OWN VENDOR'S KEYED ONE, not a second object over
      // the same cache: two instances revalidate independently, so a read through one leaves the
      // other serving a snapshot that is stale while reporting itself fresh.
      Providers.OpenRouter => wired
          .AddSingleton<IModelProviderFactory>(OpenRouterFactory)
          .AddSingleton(sp => sp.GetRequiredKeyedService<IModelCatalog>(Providers.OpenRouter)),
      Providers.Cloudflare => wired
          .AddSingleton<IModelProviderFactory>(sp => new CloudflareModelProviderFactory(
              sp.GetRequiredService<CloudflareConfiguration>(),
              sp.GetRequiredService<IHttpClientFactory>().CreateClient(CloudflareHttpClientName)))
          .AddSingleton(sp => sp.GetRequiredKeyedService<IModelCatalog>(Providers.Cloudflare)),
      _ => throw new ArgumentOutOfRangeException(nameof(providerName), providerName, "Unknown provider id."),
    };
  }

  /// <summary>OpenRouter's factory, management client, and catalog, keyed by its vendor id.
  ///     </summary>
  private static IServiceCollection AddOpenRouterModelServices(IServiceCollection services)
  {
    return services
        // The usage ledger rides along so the Cheapest variant can price its order at this
        // workspace's measured shape. Optional at the seam, so a container that wires no ledger
        // still builds a provider and the variant prices at the documented default.
        .AddKeyedSingleton<IModelProviderFactory>(Providers.OpenRouter, (sp, _) => OpenRouterFactory(sp))
        // Management API client (the 'openrouter_management' tool's seam): the SAME
        // named HttpClient (attribution + timeouts) and the SAME configuration - the
        // management key rides OpenRouterConfiguration.ManagementKey.
        .AddSingleton<IOpenRouterManagementAccess>(sp => new OpenRouterManagementClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(OpenRouterHttpClientName),
            sp.GetRequiredService<OpenRouterConfiguration>(),
            managementKeySource: () => sp.GetRequiredService<OpenRouterManagementKeyCarrier>().Current))
        .AddKeyedSingleton<IModelCatalog>(Providers.OpenRouter, (sp, _) => OpenRouterCatalog(sp));
  }

  /// <summary>Cloudflare's factory and catalog, keyed by its vendor id.
  ///     <para>REGISTERED WHETHER OR NOT A CREDENTIAL EXISTS, for the same reason its transport
  ///     is: the credential can arrive after the container was built, and a vendor with no
  ///     registration can never serve the models it unlocks. A read without a credential is a
  ///     named <c>ProviderNotConfigured</c> failure from the catalog itself.</para></summary>
  private static IServiceCollection AddCloudflareModelServices(IServiceCollection services)
  {
    return services
        .AddKeyedSingleton<IModelProviderFactory>(Providers.Cloudflare, (sp, _) =>
            new CloudflareModelProviderFactory(
                sp.GetRequiredService<CloudflareConfiguration>(),
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(CloudflareHttpClientName)))
        .AddKeyedSingleton<IModelCatalog>(Providers.Cloudflare, (sp, _) => CloudflareCatalog(sp));
  }

  /// <summary>The OpenRouter provider factory. It is given the OpenRouter catalog BY NAME: the
  ///     unkeyed catalog in a container that also holds Cloudflare's would otherwise hand
  ///     OpenRouter a catalog of another vendor's models.</summary>
  private static OpenRouterModelProviderFactory OpenRouterFactory(IServiceProvider sp) =>
      new(sp.GetRequiredService<OpenRouterConfiguration>(),
          sp.GetRequiredService<IHttpClientFactory>().CreateClient(OpenRouterHttpClientName),
          sp.GetRequiredKeyedService<IModelCatalog>(Providers.OpenRouter),
          sp.GetRequiredService<OpenRouterApiKeyCarrier>(),
          sp.GetRequiredService<IUsageQueries>());

  /// <summary>The OpenRouter catalog client.</summary>
  private static OpenRouterCatalogClient OpenRouterCatalog(IServiceProvider sp) =>
      new(sp.GetRequiredService<IHttpClientFactory>().CreateClient(OpenRouterHttpClientName),
          sp.GetRequiredService<OpenRouterConfiguration>(),
          sp.GetRequiredService<IModelCatalogCache>(),
          Providers.OpenRouter,
          keySource: sp.GetRequiredService<OpenRouterApiKeyCarrier>());

  /// <summary>The Cloudflare catalog client, over the same named client as its provider.
  ///     </summary>
  private static CloudflareModelCatalog CloudflareCatalog(IServiceProvider sp) =>
      new(sp.GetRequiredService<IHttpClientFactory>().CreateClient(CloudflareHttpClientName),
          sp.GetRequiredService<CloudflareConfiguration>(),
          sp.GetRequiredService<IModelCatalogCache>());

  /// <summary>The named HttpClient every OpenRouter request goes through.</summary>
  private const string OpenRouterHttpClientName = "OpenRouter";

  /// <summary>The named HttpClient every Cloudflare request goes through.</summary>
  private const string CloudflareHttpClientName = "Cloudflare";


  /// <summary>Best-effort exec-path grant audit (R1.4): a denied dispatch lands as a
  ///     GrantViolation watchdog row; a failing write never blocks the denial.</summary>
  private static void AuditGrantDenial(IServiceProvider sp, AgentId agentId, string actionName)
  {
    _ = Task.Run(async () =>
    {
      try
      {
        _ = await sp.GetRequiredService<IWatchdogEventStore>().AppendAsync(new WatchdogEvent(
            Guid.NewGuid(), agentId, WatchdogEventKind.GrantViolation,
            "action '" + actionName + "' denied at exec dispatch", 0, null, DateTimeOffset.UtcNow)).ConfigureAwait(false);
      }
      // Named decision (CA1031): audit is best-effort by contract — a failed event
      // write never blocks the dispatch refusal it records.
#pragma warning disable CA1031 // Do not catch general exception types
      catch
      {
        // Swallowed deliberately: see the named decision above.
      }
#pragma warning restore CA1031
    });
  }

  /// <summary>The session's child tool surface (R1): the action ids a default child can
  ///     dispatch — the loop registry's tools plus every child-surface capability action
  ///     (agent tools minus human-facing, agent.* actions, state).
  ///     Built lazily: the surface reaches IExecEngine through the capability closure,
  ///     so eager construction re-enters the container (see the registry-factory
  ///     registration comment).</summary>
  /// <summary>Internal for tests only: Composition.Tests pins the surface the spawn path
  ///     actually grants from.</summary>
  internal static HashSet<string> ChildToolSurface(IServiceProvider sp)
  {
    // Deliberately resolves NO capability provider here: the SpawnOptions factory runs
    // inside AgentCapabilityProvider's own construction, so resolving it (or the
    // capability registry) would re-enter the singleton in flight. The agent actions
    // are the provider's fixed set, named literally; everything else is provider-level.
    AgentToolsProvider childTools = sp.GetRequiredService<AgentToolsProvider>();
    IEnumerable<string> names = childTools.Actions.Select(a => a.Name)
        .Concat(AgentCapabilityProvider.ActionNames)
        .Concat(sp.GetRequiredService<StateCapabilityProvider>().Actions.Select(a => a.Name))
        .Concat(sp.GetRequiredService<PlanCapabilityProvider>().Actions.Select(a => a.Name))
        .Concat(sp.GetRequiredService<ChainCapabilityProvider>().Actions.Select(a => a.Name));
    // THE DOOR (issue #288): exec is the only top-level tool, so it rides the surface the
    // spawn path grants from. Without it a narrowed child would hold a grant set it cannot
    // reach - every capability lives behind a door the filter had closed.
    names = names.Append(ToolGrantPolicy.DoorTool);
    return [.. names];
  }

  /// <summary>The verification gate's changed-files resolver: git status over the session
  ///     workspace, an empty list when the status query fails. Extracted verbatim from the
  ///     handler registration lambda so the registration reads as data, not plumbing.</summary>
  private static Func<IReadOnlyList<(string Path, DateTimeOffset ModifiedUtc)>> ChangedFilesResolver(IServiceProvider sp) => () =>
  {
    Result<IReadOnlyList<(string Path, DateTimeOffset ModifiedUtc)>> status =
        sp.GetRequiredService<IGitCommitAccess>().StatusAsync(
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot)
            .GetAwaiter().GetResult();
    return status.IsSuccess ? status.Value : [];
  };

  /// <summary>The 'computer' tool, bound only when the host's settings enable computer use
  ///     (settings.ComputerUse from the computer_use_enabled preference). The access instance is
  ///     the per-workspace BrokerRegistry entry; the vision capability resolves the session's
  ///     CURRENT ModelConfig at call time, so a model-picker change applies from the next turn.</summary>
  /// <summary>The container's ONE MCP server access (issue #106): the mcp tool's
  ///     dispatches and the Desktop status view share this workspace's pooled
  ///     sessions. Extracted so the registration reads as a method group (IDE0001
  ///     flags the inline factory's generic).</summary>
  private static IMcpServerAccess SharedMcpServerAccess(IServiceProvider sp) =>
      sp.GetRequiredService<IMcpServerAccessProvider>().ForWorkspace(
          sp.GetRequiredService<IWorkspaceContext>().WorkspaceId);

  private static IEnumerable<AgentToolBinding> ComputerToolBindings(IServiceProvider sp, AgentSettings settings)
  {
    if (!settings.ComputerUse)
    {
      yield break;
    }

    yield return new AgentToolBinding(
        new ComputerTool(
            sp.GetRequiredService<IComputerAccessProvider>().ForWorkspace(
                sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot)!,
            new SessionImageInputCapability(sp)),
        "Control the desktop (computer use): observe, click, type, and paste in apps.");
  }


  /// <summary>The capability providers every agent surface shares, parameterized by the
  ///     agent-tools provider so root and child surfaces differ only in human actions.</summary>
  private static IReadOnlyList<ICapabilityProvider> AgentSurface(
      IServiceProvider sp, AgentToolsProvider tools) =>
  [
      new MergedCapabilityProvider("agent",
        [
            tools,
            sp.GetRequiredService<AgentCapabilityProvider>(),
        ]),
        sp.GetRequiredService<StateCapabilityProvider>(),
        sp.GetRequiredService<PlanCapabilityProvider>(),
        sp.GetRequiredService<ChainCapabilityProvider>(),
        // The telemetry report (issue #309): a READ over every chain in the workspace, beside
        // the chain provider's write action so a reader can tell which one measures.
        sp.GetRequiredService<ChainTelemetryCapabilityProvider>(),
  ];

  /// <summary>Child-agent options with the default-model fallback applied: when
  ///     configuration omits the SubAgent DefaultModel key, children inherit the host's
  ///     root model rather than failing every spawn with MissingModel. A configured
  ///     value always wins; empty config values are still rejected upstream at bind time.</summary>
  private static AgentRunOptions subAgents(AgentSettings settings, string rootModelId)
      => string.IsNullOrWhiteSpace(settings.SubAgents.DefaultModel)
          ? new AgentRunOptions(rootModelId,
              settings.SubAgents.MaxConcurrentAgents)
          : settings.SubAgents;
  /// <summary>Skill registry (plan #29): one service per container; the resolvers
  ///     read the same settings and resolved-directories the watcher uses.</summary>
  private static SkillRegistryService CreateSkillRegistryService(IServiceProvider sp, AgentSettings settings) =>
      new(
          sp.GetRequiredService<ISkillRegistryAccess>(),
          sp.GetRequiredService<ISkillsShAccess>(),
          sp.GetRequiredService<ISkillCatalog>(),
          () => settings.SkillRegistryDefaultTarget,
          () => [.. sp.GetRequiredService<ResolvedSkillDirectories>().List.Select(d => d.Path)]);
}
