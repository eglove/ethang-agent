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
using eThangAgent.Hook.ACL;
using eThangAgent.HookDomain;
using eThangAgent.ImageComposition.ACL;
using eThangAgent.Local.ACL;
using eThangAgent.Markdown.ACL;
using eThangAgent.Mcp.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.OpenRouter.ACL;
using eThangAgent.PDF.ACL;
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
using eThangAgent.Windows.ACL;
using eThangAgent.WorkflowDomain;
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
    wired = AddModelServices(wired, settings, providerName);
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
        .AddSingleton<IContentSearchAccess, DirectContentSearchAccess>()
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
        // The git view's engine: libgit2 in-process, so a refresh costs no process spawn.
        .AddSingleton<LibGit2RepositoryAccess>()
        .AddSingleton<IGitRepositoryAccess>(sp => sp.GetRequiredService<LibGit2RepositoryAccess>())
        .AddSingleton<GitWorktreeAccess>()
        .AddSingleton<IGitWorktreeAccess>(sp => sp.GetRequiredService<GitWorktreeAccess>())
        .AddSingleton<IWorktreeProvisioner>(sp => new GitWorktreeProvisioner(sp.GetRequiredService<GitWorktreeAccess>()))
        .AddSingleton<IWorkspaceCleanlinessCheck>(sp => new WorkspaceCleanlinessCheck(sp.GetRequiredService<IGitQueryAccess>()))
        .AddSingleton(ExecOptions.Default)
        .AddSingleton<IExecActivitySink>(_ => NullExecActivitySink.Instance)
        .AddSingleton<IWebAccess, HttpWebAccess>()
        .AddSingleton<IHttpRequestAccess, HttpRequestAccess>()
        .AddSingleton<IWebSearchAccess, HttpWebSearchAccess>()
        .AddSingleton<ISkillRegistryAccess, GitSkillRegistryAccess>()
        .AddSingleton<ISkillsShAccess, HttpSkillsShAccess>()
        .AddSingleton<IHtmlToMarkdown, HtmlAgilityMarkdownConverter>()
        .AddSingleton<IMarkdownNormalizer, MarkdigMarkdownNormalizer>()
        .AddSingleton<IDocxAccess, DirectDocxAccess>()
        .AddSingleton<IStructuredDataAccess, StructuredDataAccess>()
        .AddSingleton<IPdfAccess, DirectPdfAccess>()
        .AddSingleton<IPptxAccess, DirectPptxAccess>()
        // The local rasterizer behind the compose_image tool: a scene document rendered to PNG
        // pixels inside this process. No provider, no model, no network.
        .AddSingleton<IImageCompositionAccess, SkiaImageCompositionAccess>()
        .AddSingleton<IImageTransformAccess, SkiaImageTransformAccess>();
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
      .. WorkspaceToolBindings(sp, settings),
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
              sp.GetRequiredService<IFileWriteAccess>(),
              sp.GetRequiredService<IMarkdownNormalizer>()),
          "Normalize markdown into well-formed markdown; return it or write it to a workspace file."),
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
          new GrepTool(ReadOnlyResolver(sp),
              sp.GetRequiredService<IContentSearchAccess>()),
          "Search the workspace's text files for lines matching a regular expression."),
      new AgentToolBinding(
          new ComposeImageTool(sp.GetRequiredService<IImageCompositionAccess>(),
              sp.GetRequiredService<IImageStore>(),
              new SessionImageInputCapability(sp)),
          "Draw an image from a list of shapes and save it as a PNG file."),
      new AgentToolBinding(
          new ImageTransformTool(Resolver(sp),
              sp.GetRequiredService<IFileSystemAccess>(),
              sp.GetRequiredService<IFileWriteAccess>(),
              sp.GetRequiredService<IImageStore>(),
              new SessionImageInputCapability(sp),
              sp.GetRequiredService<IImageTransformAccess>()),
          "Resize, crop, rotate, convert, or inspect one image (PNG or JPEG)."),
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
          new DataQueryTool(ReadOnlyResolver(sp),
              sp.GetRequiredService<IStructuredDataAccess>()),
          "Query, validate, or pretty-print a JSON or YAML file."),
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
      new AgentToolBinding(
          new SettingsTool(sp.GetRequiredService<ISettingsAccess>()),
          "Read and change session files, skill directories, and workflow directories."),
  ];

  /// <summary>Context and git tool bindings: the experiment ledger, context edit,
  ///     git status, diff, commit, and worktrees.</summary>
  private static IReadOnlyList<AgentToolBinding> ContextAndGitToolBindings(IServiceProvider sp) =>
  [
      new AgentToolBinding(
          new ExperimentTool(sp.GetRequiredService<IExperimentLedgerStore>(),
              sp.GetRequiredService<IRefutationStore>(), sp.GetRequiredService<IRefutationStampSource>(),
              sp.GetRequiredService<IVerificationLedger>(),
              sp.GetRequiredService<ISessionExperimentSlugs>()),
          "Record the scientific loop's hypotheses, predictions, verdicts, observations, conclusions, and skips."),
      new AgentToolBinding(
          new ContextEditTool(sp.GetRequiredService<IConversationContextService>()),
          "Manage this conversation's own context (list trimmable results, remove, shorten, trim)."),
      new AgentToolBinding(
          new GitStatusTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitQueryAccess>()),
          "Show branch and working-tree status."),
      new AgentToolBinding(
          new GitHistoryTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitRepositoryAccess>()),
          "Read git history: commits, one commit's files and patch, or file blame."),
      new AgentToolBinding(
          new WorkingDiffTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitQueryAccess>()),
          "Show staged/unstaged/all working-tree diff, bounded."),
      new AgentToolBinding(
          new GitCommitTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitCommitAccess>(),
              sp.GetRequiredService<ICommitStyleProvider>(),
              sp.GetRequiredService<VerificationGate>(),
              sp.GetRequiredService<ExperimentGate>()),
          "Commit the current index with a validated conventional or gitmoji message."),
      new AgentToolBinding(
          new WorktreeTool(sp.GetRequiredService<IPathResolver>(),
              sp.GetRequiredService<IGitWorktreeAccess>()),
          "List git worktrees, or create/remove one under .worktrees."),
  ];

  /// <summary>Workspace tool bindings: user-command read-back, web fetch, the OpenRouter
  ///     management surface, the pure-graph cycle check, and MCP dispatch.</summary>
  private static List<AgentToolBinding> WorkspaceToolBindings(IServiceProvider sp, AgentSettings settings)
  {
    List<AgentToolBinding> bindings =
    [
      new AgentToolBinding(
          new CommandOutputTool(sp.GetRequiredService<ICommandRunStore>()),
          "Read the stored output of a user command run (a ! command the user ran in chat)."),
      new AgentToolBinding(
          new WebFetchTool(sp.GetRequiredService<IWebAccess>(),
              sp.GetRequiredService<IHtmlToMarkdown>()),
          "Fetch a web page or resource over HTTP(S) and return readable text (HTML converted to markdown; other text verbatim)."),
      new AgentToolBinding(
          new HttpRequestTool(sp.GetRequiredService<IHttpRequestAccess>()),
          "Send one HTTP(S) request with an explicit method, headers, and optional body."),
      new AgentToolBinding(
          new WebSearchTool(sp.GetRequiredService<IWebSearchAccess>()),
          "Search the web and return ranked results (title, URL, snippet) through free engines with automatic failover."),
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

    // The management surface exists only when OpenRouter is configured: a container without a
    // key has no OpenRouter configuration to build the tool over.
    if (settings.HasOpenRouter)
    {
      bindings.Add(new AgentToolBinding(
          new OpenRouterManagementTool(sp.GetRequiredService<IOpenRouterManagementAccess>()),
          "Manage OpenRouter provisioning keys through the OpenRouter Management API (list, create, get, update, delete, current)."));
    }

    return bindings;
  }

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
        // The settings seam: the model's door to the preference lists the user edits in the
        // Settings dialogs, over the same store and the same keys those dialogs write.
        .AddSingleton<ISettingsAccess>(sp => new PreferenceSettingsAccess(
            sp.GetRequiredService<IAppPreferenceStore>(),
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot))
        .AddSingleton<ISkillInstallationStore>(sp => new SqliteSkillInstallationStore(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<ISelfDatabaseAccess, SqliteSelfDatabaseAccess>()
        .AddSingleton<ISqliteFileAccess, SqliteFileAccess>()
        // MCP dispatch (issue #104): the config store over the app database, the SDK
        // pool, and the per-workspace access provider. The 'mcp' capability action is
        // the model's single door to them; the definition budget stays flat (B1).
        // Secrets at rest: provider keys and MCP OAuth tokens are sealed to the current
        // Windows user, so a copied database carries no readable credential.
        .AddSingleton<IApiKeyProtector>(_ => OperatingSystem.IsWindows()
            ? new DpapiKeyProtector()
            : throw new PlatformNotSupportedException("stored secrets require Windows DPAPI"))
        .AddSingleton<IMcpServerStore>(sp => new SqliteMcpServerStore(
            sp.GetRequiredService<AppDatabase>(),
            sp.GetRequiredService<IApiKeyProtector>()))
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
        // The rollup link a background agent leaves behind: the write half of the statusline
        // rollup above, so a background agent's spend counts toward the requesting session's
        // statusline after a reopen.
        .AddSingleton<IBackgroundAgentLinks, SqliteBackgroundAgentLinks>()
        .AddSingleton<ICommitStyleProvider, AppPreferenceCommitStyleProvider>()
        // Content-true workspace snapshots (issue #283): the exec change report and the
        // completion gate's freshness check both ask 'is the tree the same as it was'.
        // Over the FILESYSTEM, never git - the harness does not assume the workspace is
        // a repository, and build output is gitignored anyway.
        .AddSingleton<IWorkspaceSnapshotAccess, DirectWorkspaceSnapshotAccess>()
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
        // when ANOTHER connection commits. Every production workflow write is made by
        // the ChildHost, so no in-process event can ever see it - this is the backstop that
        // re-reads the tables when the host commits. One instance per container: the signal
        // holds a live connection for its lifetime, and it is disposed with the container.
        .AddSingleton<IChangeSignal>(sp => new SqliteChangeSignal(
            sp.GetRequiredService<AppDatabase>()))
        .AddSingleton<IStateStore, SqliteStateStore>()
        .AddWorkflowServices()
        .AddLedgerViewServices()
        .AddRefutationServices()
        // Workspace identity: the store that maps an identity to the directory it is. Registered
        // UNSCOPED on purpose - the identity table DEFINES the scopes, so binding it to one
        // workspace would make it unable to answer the question it exists for.
        .AddSingleton<IWorkspaceIdentityStore>(sp =>
            new SqliteWorkspaceIdentityStore(sp.GetRequiredService<AppDatabase>()))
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
  ///     enforces - the same reason <c>AddWorkflowServices</c> and <c>AddChainServices</c> exist.
  ///     </para></summary>
  private static IServiceCollection AddRefutationServices(this IServiceCollection wired)
  {
    return wired
        .AddSingleton<IRefutationStore>(sp => new StateServiceRefutationStore(
            sp.GetRequiredService<IStateService>()))
        .AddSingleton<IRefutationStampSource>(sp => new GitRefutationStampSource(
            sp.GetRequiredService<IGitQueryAccess>(), sp.GetRequiredService<IWorkspaceContext>()));
  }

  /// <summary>The workbench's ledger read port (issue #318).
  ///     <para>READ-ONLY BY CONSTRUCTION (D1): the port exposes the two reads and nothing else, so
  ///     the rail view cannot write a ledger even by accident. The experiment tool keeps the
  ///     write side through <see cref="IExperimentLedgerStore"/>.</para>
  ///     <para>Its own method because <c>AddPersistenceServices</c> is at the length limit S138
  ///     enforces - the same reason <c>AddWorkflowServices</c> and <c>AddChainServices</c> exist.
  ///     </para></summary>
  private static IServiceCollection AddLedgerViewServices(this IServiceCollection wired)
  {
    return wired
        .AddSingleton<IExperimentLedgerAccess>(sp => new StateExperimentLedgerAccess(
            sp.GetRequiredService<IStateStore>(),
            sp.GetRequiredService<IWorkspaceContext>()));
  }

  /// <summary>Registers the composite skill catalog, its hot-reload watcher, the registry service
  ///     and tools, and the shared skill-invocation core.</summary>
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
        // The catalog's file-skill read is the agent runtime's discovery, so a skill the model
        // is told about and a skill skill_list reports are the same file read the same way.
        .AddSingleton<ISkillDirectorySource, MafSkillCatalogSource>()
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
        // root turn's session-request emitter. Two callers ride it - a model's own launch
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
            WorkspaceId: sp.GetRequiredService<IWorkspaceContext>().WorkspaceId,
            // A child sees the same skill surface its session does: the provider is resolved
            // per run, so a skill added mid-session is advertised on the next child's turn.
            ContextProviders: sp.GetRequiredService<
                Func<IReadOnlyList<Microsoft.Agents.AI.AIContextProvider>>>()))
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
         // THE STOP PORT: the channel a model's agent.cancel rides when the agent it names runs
         // in another container, which is every background agent the shell launched.
         .AddSingleton<IAgentStopCommand>(sp => new WireAgentStopPort(
             sp.GetRequiredService<SessionRequestChannel>()))
         .AddSingleton(sp => new AgentCapabilityProvider(new AgentProviderServices(
                 sp.GetRequiredService<IAgentQueries>(),
                 sp.GetRequiredService<IAgentRuntime>(),

                 Clock: TimeProvider.System,
                 Progress: sp.GetRequiredService<AgentProgressLedger>(),
                 Launcher: sp.GetRequiredService<IAgentLaunchCommand>(),
                 Stopper: sp.GetRequiredService<IAgentStopCommand>())))
        .AddSingleton(_ => EvidenceOptions.Default)
        .AddSingleton<IEvidenceRunner, CSharpEvidenceRunner>()
        // The state-change publisher (issue #318) is WIRED INSIDE THE SERVICE'S OWN FACTORY,
        // for the reason WorkflowChangePublisher is: DI is lazy and nothing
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
        .AddSingleton<StateCapabilityProvider>();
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
          // The plan-mode gate wraps each resolved surface once, so a memoized anchored surface
          // stays the same registry instance call over call.
          ConcurrentDictionary<ICapabilityRegistry, PlanModeCapabilityRegistry> planGated =
              new(ReferenceEqualityComparer.Instance);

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
            ICapabilityRegistry exposed = HandoffLedger.Current is { IsHandoffTurn: true }
                ? new SingleActionCapabilityRegistry(resolved,
                    AgentCapabilityProvider.ProviderId, AgentCapabilityProvider.LaunchActionName)
                : resolved;
            // PLAN MODE THEN WRAPS THE OUTERMOST SURFACE, read per dispatch: while the session is
            // in plan mode every action that is not read-only is refused in-band, and loading
            // the plan skill switches the mode on.
            PlanModeState planMode = sp.GetRequiredService<PlanModeState>();
            return planGated.GetOrAdd(exposed, inner => new PlanModeCapabilityRegistry(inner,
                () => planMode.Enabled,
                () => EnterPlanMode(sp, planMode)));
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
            // The context-handoff spawn refusal (plan #249): Shell is a script global, so the
            // narrowed capability registry does not reach it. Resolved per execution, so
            // concurrent sessions in one process each see their own turn.
            // The plan-mode gate rides the same resolution: Shell and mutating file or process
            // APIs are refused while the session is in plan mode.
            new ExecGates(
                HandoffTurn: () => HandoffLedger.Current is { IsHandoffTurn: true },
                PlanMode: () => sp.GetRequiredService<PlanModeState>().Enabled)))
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
                new StaticPromptProvider(
                    "You are eThang Agent, an AI coding agent for Windows. Work in the current " +
                    "workspace, prefer the provided tools over guessing, and keep responses tight."),
                // The voice guidance sits next to the identity it qualifies: it governs how
                // every answer is addressed, so it precedes the operating guidance below.
                new StakeholderVoicePromptProvider(),
                new ExecGuidePromptProvider(),
                new ContextHygienePromptProvider(),
                // What an @ reference is: a pointer the user wrote, never content the harness
                // fetched. The model decides whether to read it.
                new ReferencesPromptProvider(),
                // How a file the answer names becomes a link the reader can click.
                new FileLinksPromptProvider(),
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
            new VisionAccess(),
            sp.GetRequiredService<IChangeNarrator>()))
        // The narration seam over the session's own provider: the session model serves unless
        // a narration model is configured.
        .AddSingleton<WorkspaceModelCarrier>()
        .AddSingleton<IChangeNarrator>(sp => new ModelChangeNarrator(
            () => sp.GetService<RootAgentHolder>()?.CurrentConfig,
            sp.GetRequiredService<IModelProvider>(),
            sp.GetService<WorkspaceModelCarrier>()?.Narration ?? settings.NarrationModel,
            sp.GetService<IModelProviderResolver>()))
        .AddSingleton<SessionModelPreferences>()
        .AddSingleton<PlanModeState>()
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
                Trifecta: sp.GetRequiredService<TrifectaGate>(),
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
                WindowSource: sp.GetRequiredService<IContextWindowSource>(),
                // The session's skill surface: the provider advertises the configured skills in
                // the system prompt and names skill_view as the route to a body, so a skill
                // appears exactly once and the model has one way to read it.
                ContextProviders: sp.GetRequiredService<
                    Func<IReadOnlyList<Microsoft.Agents.AI.AIContextProvider>>>()),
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
        // Hooks: workspace-authored scripts in .ethang/hooks run at turn hook points.
        .AddSingleton(sp => new HookScriptLocator(
            sp.GetRequiredService<IWorkspaceContext>().WorkspaceRoot))
        .AddSingleton<IHookRunner>(sp => new HookScriptRunner(
            engine: sp.GetRequiredService<IExecEngine>(),
            locator: sp.GetRequiredService<HookScriptLocator>(),
            conversation: sp.GetRequiredService<Conversation>()))
        .AddSingleton(sp => new SendMessageCommandHandler(
            agent: null,
            sp.GetRequiredService<Conversation>(),
            sp.GetRequiredService<IAgentInbox>(),
            rootTurn: new RootTurnServices(
                sp.GetRequiredService<RootAgentHolder>(),
                sp.GetRequiredService<RootAgentResolver>()),
            verification: new VerificationCollaborators(
                sp.GetRequiredService<VerificationGate>(),
                ChangedFilesResolver(sp)),
            experimentGate: sp.GetRequiredService<ExperimentGate>(),
            hookRunner: sp.GetRequiredService<IHookRunner>()))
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
        .AddSingleton<ISessionExperimentSlugs, SessionExperimentSlugs>()
        .AddSingleton(sp => new ExperimentGate(
            sp.GetRequiredService<IExperimentLedgerStore>(),
            sp.GetRequiredService<ISessionExperimentSlugs>()))
        .AddSingleton<SkillDirectoriesCarrier>()
        .AddSingleton(_ => new ResolvedSkillDirectories(ResolveSkillDirectoriesFromSettings(settings)))
        // The agent runtime's skill surface: the configured directories, advertised in the
        // system prompt by the provider itself and loadable by name. ONE provider per container,
        // so a session's skills are read once and its advertisement cannot drift from the
        // catalog skill_list reads.
        .AddSingleton(sp => SkillProviders.Create(
            [.. sp.GetRequiredService<ResolvedSkillDirectories>().List.Select(directory => directory.Path)]))
        .AddSingleton<Func<IReadOnlyList<Microsoft.Agents.AI.AIContextProvider>>>(sp =>
            () => [sp.GetRequiredService<Microsoft.Agents.AI.AIContextProvider>()])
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
        .AddSingleton<TrifectaGate>();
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
               // The narration model is workspace-scoped, and the host runs the computer tool:
               // a choice that stayed in the app would leave the host narrating with the
               // session's own model.
               .WithNarrationModel(sp.GetRequiredService<WorkspaceModelCarrier>().Narration),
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
  ///     every vendor-unaware consumer (the root holder, the run loop) expects.
  ///     </para></summary>
  private static IServiceCollection AddProviderServices(
      IServiceCollection services, AgentSettings settings, string providerName)
  {
    if (!settings.HasCloudflare && providerName == Providers.Cloudflare)
    {
      throw new InvalidOperationException(
          $"Provider '{Providers.DisplayName(Providers.Cloudflare)}' is selected but its account id and API token are "
          + "not configured. Add them under Settings (gear icon) before opening a session with it.");
    }

    if (!settings.HasOpenRouter && providerName == Providers.OpenRouter)
    {
      throw new InvalidOperationException(
          $"Provider '{Providers.OpenRouter}' is selected but its API key is not configured. "
          + "Add the key under Settings (gear icon) before opening a session with it.");
    }

    // A session on another provider needs no OpenRouter key: the transport is registered only
    // when a key exists, and the resolver reports the vendor as unconfigured otherwise.
    IServiceCollection wired = settings.HasOpenRouter
        ? AddOpenRouterTransport(services, settings)
        : services;
    wired = AddCloudflareTransport(wired, settings);
    wired = AddLocalTransport(wired, settings);
    wired = wired.AddSingleton<IModelProviderResolver, ProviderResolver>();

    return providerName switch
    {
      // THE ROOT PROVIDER IS BUILT BY THE SAME SEAM SET AS EVERY OTHER ONE. The workspace id
      // it carries is what scopes the refusal ledger, and a container-activated provider is
      // constructed without it - so the Cheapest order silently stops dropping the endpoints
      // whose providers refused.
      Providers.OpenRouter => wired
          .AddSingleton<IModelProvider>(OpenRouterProvider),
      Providers.Cloudflare => wired
          .AddSingleton<IModelProvider>(sp => new CloudflareModelProvider(
              sp.GetRequiredService<IHttpClientFactory>().CreateClient(CloudflareHttpClientName),
              sp.GetRequiredService<CloudflareConfiguration>())),
      Providers.Local => wired
          .AddSingleton<IModelProvider>(sp => new LocalModelProvider(
              sp.GetRequiredService<IHttpClientFactory>().CreateClient(LocalHttpClientName),
              sp.GetRequiredService<LocalServerConfiguration>())),
      _ => throw new ArgumentOutOfRangeException(nameof(providerName), providerName, "Unknown provider id."),
    };
  }

  /// <summary>A local server's configuration and the named HttpClient every call goes through.
  ///     <para>NO CREDENTIAL IS REQUIRED, but an ADDRESS is: the transport is registered only
  ///     once the user has named a server under Settings. A server that is configured but not
  ///     running is still a connection fault on the turn, which is the distinction that matters -
  ///     the vendor is absent from every surface until it is configured, and present and
  ///     reachable-or-faulting once it is.</para></summary>
  internal static IServiceCollection AddLocalTransport(IServiceCollection services,
      AgentSettings settings)
  {
    if (!settings.HasLocalServer)
    {
      return services;
    }

    LocalServerConfiguration configuration = new(settings.LocalServer?.BaseUrl);
    return services
        .AddSingleton(configuration)
        .AddHttpClient(LocalHttpClientName, client => client.Timeout = TimeSpan.FromSeconds(600))
        .Services;
  }

  /// <summary>OpenRouter's configuration, its live key carriers, and the named HttpClient
  ///     every OpenRouter request goes through.</summary>
  internal static IServiceCollection AddOpenRouterTransport(IServiceCollection services, AgentSettings settings)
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
  internal static IServiceCollection AddCloudflareTransport(IServiceCollection services,
      AgentSettings settings)
  {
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
      AgentSettings settings, string providerName)
  {
    IServiceCollection wired = AddOpenRouterModelServices(services);
    wired = AddCloudflareModelServices(wired);
    wired = AddLocalModelServices(wired, settings);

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
      Providers.Local => wired
          .AddSingleton<IModelProviderFactory>(sp => new LocalModelProviderFactory(
              sp.GetRequiredService<LocalServerConfiguration>(),
              sp.GetRequiredService<IHttpClientFactory>().CreateClient(LocalHttpClientName)))
          .AddSingleton(sp => sp.GetRequiredKeyedService<IModelCatalog>(Providers.Local)),
      _ => throw new ArgumentOutOfRangeException(nameof(providerName), providerName, "Unknown provider id."),
    };
  }

  /// <summary>A local server's factory and catalog, keyed by its vendor id - registered only
  ///     when an address is configured, so a vendor the user never set up has no catalog to read
  ///     and reports <c>ProviderNotConfigured</c> rather than a connection fault.</summary>
  internal static IServiceCollection AddLocalModelServices(IServiceCollection services,
      AgentSettings settings)
  {
    return settings.HasLocalServer
        ? services
            .AddKeyedSingleton<IModelProviderFactory>(Providers.Local, (sp, _) =>
                new LocalModelProviderFactory(
                    sp.GetRequiredService<LocalServerConfiguration>(),
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient(LocalHttpClientName)))
            .AddKeyedSingleton<IModelCatalog>(Providers.Local, (sp, _) => LocalCatalog(sp))
        : services;
  }

  /// <summary>The local server's catalog client, over the same named client as its provider.
  ///     </summary>
  private static LocalModelCatalog LocalCatalog(IServiceProvider sp) =>
      new(sp.GetRequiredService<IHttpClientFactory>().CreateClient(LocalHttpClientName),
          sp.GetRequiredService<LocalServerConfiguration>(),
          sp.GetRequiredService<IModelCatalogCache>());

  /// <summary>OpenRouter's factory, management client, and catalog, keyed by its vendor id.
  ///     </summary>
  internal static IServiceCollection AddOpenRouterModelServices(IServiceCollection services)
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
  internal static IServiceCollection AddCloudflareModelServices(IServiceCollection services)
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
          sp.GetRequiredService<IUsageQueries>(),
          sp.GetRequiredService<IWorkspaceContext>().WorkspaceId);

  /// <summary>One OpenRouter provider over every seam this composition wires, bound to the
  ///     workspace it serves. The root session's provider and every provider the factory
  ///     creates are built from this same set, so no path can arrive without the workspace the
  ///     refusal ledger and the Cheapest order are both scoped by.</summary>
  private static OpenRouterModelProvider OpenRouterProvider(IServiceProvider sp) =>
      new(sp.GetRequiredService<IHttpClientFactory>().CreateClient(OpenRouterHttpClientName),
          sp.GetRequiredService<OpenRouterConfiguration>(),
          catalog: sp.GetRequiredKeyedService<IModelCatalog>(Providers.OpenRouter),
          keySource: sp.GetRequiredService<OpenRouterApiKeyCarrier>(),
          usageQueries: sp.GetRequiredService<IUsageQueries>())
      { WorkspaceId = sp.GetRequiredService<IWorkspaceContext>().WorkspaceId };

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
  internal const string OpenRouterHttpClientName = "OpenRouter";

  /// <summary>The named HttpClient every Cloudflare request goes through.</summary>
  internal const string CloudflareHttpClientName = "Cloudflare";

  /// <summary>The named HttpClient every local-server request goes through.
  ///     <para>ITS TIMEOUT IS LONG BECAUSE A LOCAL MODEL IS SLOW: a 35B model on a workstation
  ///     can take minutes to answer a long prompt, and a client timeout tuned to a hosted
  ///     provider would abandon a call that is working. The turn's own budget is what bounds
  ///     a genuinely stuck call.</para></summary>
  internal const string LocalHttpClientName = "Local";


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
        .Concat(sp.GetRequiredService<WorkflowCapabilityProvider>().Actions.Select(a => a.Name));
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

  /// <summary>Switches the session into plan mode and writes the flag to the root-agent row,
  ///     so a resumed session comes back read-only. The root id is read lazily: the factory
  ///     fills RootSessionIdentity after the container builds.</summary>
  private static void EnterPlanMode(IServiceProvider sp, PlanModeState planMode)
  {
    planMode.Enter();
    if (sp.GetRequiredService<RootSessionIdentity>().Id is { } id)
    {
      _ = sp.GetRequiredService<IAgentStore>()
          .SetPlanModeAsync(id, true, CancellationToken.None).GetAwaiter().GetResult();
    }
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
        sp.GetRequiredService<WorkflowCapabilityProvider>(),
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
          () => sp.GetRequiredService<ResolvedSkillDirectories>().List,
          sp.GetRequiredService<IMcpServerAccess>(),
          new SkillRegistryProvenance(
              sp.GetRequiredService<ISkillInstallationStore>(),
              sp.GetRequiredService<IWorkspaceContext>().WorkspaceId));
}
