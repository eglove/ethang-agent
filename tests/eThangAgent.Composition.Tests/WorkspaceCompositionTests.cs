using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using eThangAgent.ToolDomain.Mcp;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The workspace container: the workspace's own seams, resolvable with no agent session
///     and no configured credential, reading the same rows a session's container reads.</summary>
[Trait("Category", "Process")]
public class WorkspaceCompositionTests
{
  private const string Root = @"C:\work\alpha";

  private static AgentSettings Settings(string? openRouterKey = null) => new(
      new OpenRouterSettings(openRouterKey, new Uri("https://openrouter.test")),
      new AgentRunOptions(null, 2));

  [Fact]
  public async Task Workspace_Services_Resolve_With_No_Agent_And_No_Credential()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    WorkspaceServices workspace = WorkspaceComposition.CreateWorkspace(Settings(), Root, db.Database);

    await using (workspace)
    {
      IServiceProvider services = workspace.Provider;
      Assert.NotNull(services.GetService<IWorkflowStore>());
      Assert.NotNull(services.GetService<IChangeSignal>());
      Assert.NotNull(services.GetService<IGitQueryAccess>());
      Assert.NotNull(services.GetService<IExperimentLedgerAccess>());
      Assert.NotNull(services.GetService<IMcpServerStore>());
      Assert.NotNull(services.GetService<IMcpServerAccess>());
      Assert.NotNull(services.GetService<IUsageQueries>());
      Assert.NotNull(services.GetService<WorkflowScriptLocator>());
      Assert.NotNull(services.GetService<IModelProviderResolver>());
      // The Files view reads before any agent exists: the workspace's own container answers the
      // file and document seams with no session open.
      Assert.NotNull(services.GetService<IFileSystemAccess>());
      Assert.NotNull(services.GetService<IFileSearchAccess>());
      Assert.NotNull(services.GetService<IContentSearchAccess>());
      Assert.NotNull(services.GetService<IDocxAccess>());
      Assert.NotNull(services.GetService<IPdfAccess>());
      Assert.NotNull(services.GetService<IPptxAccess>());
      // The Database view reads before any agent exists, over the same read-only seam the
      // db_query tool uses.
      Assert.NotNull(services.GetService<ISelfDatabaseAccess>());
      Assert.Equal(WorkspaceIdentity.For(Root), workspace.WorkspaceId);
      Assert.Equal(WorkspaceIdentity.For(Root),
          services.GetRequiredService<IWorkspaceContext>().WorkspaceId);
    }
  }

  /// <summary>The Files view reads before any agent exists: the workspace's container reads a
  ///     file's bytes and searches its contents with no session open.</summary>
  [Fact]
  public async Task Workspace_Services_Read_A_File_With_No_Agent_Open()
  {
    string root = Path.Combine(TestTempRoot.Root, "ethang-ws-" + Guid.NewGuid().ToString("N"));
    _ = Directory.CreateDirectory(root);
    try
    {
      string file = Path.Combine(root, "notes.txt");
      await File.WriteAllTextAsync(file, "hello from the workspace\n", TestContext.Current.CancellationToken);
      using TestAppDatabase db = TestAppDatabase.Create();
      WorkspaceServices workspace = WorkspaceComposition.CreateWorkspace(Settings(), root, db.Database);

      await using (workspace)
      {
        IFileSystemAccess files = workspace.Provider.GetRequiredService<IFileSystemAccess>();
        Result<byte[]> read = await files.ReadBytesAsync(file, TestContext.Current.CancellationToken);
        Assert.True(read.IsSuccess);
        Assert.Equal("hello from the workspace\n", System.Text.Encoding.UTF8.GetString(read.Value));

        IContentSearchAccess search = workspace.Provider.GetRequiredService<IContentSearchAccess>();
        Result<ContentSearchResult> found = await search.SearchAsync(
            root, "workspace", ContentSearchLimits.Default, TestContext.Current.CancellationToken);
        Assert.True(found.IsSuccess);
        _ = Assert.Single(found.Value.Matches);
      }
    }
    finally
    {
      try
      {
        Directory.Delete(root, true);
      }
      catch (IOException)
      {
        // best-effort temp cleanup
      }
      catch (UnauthorizedAccessException)
      {
        // best-effort temp cleanup
      }
    }
  }

  /// <summary>The Database view reads before any agent exists: the workspace's container
  ///     answers the schema over the app database with no session open.</summary>
  [Fact]
  public async Task Workspace_Services_Describe_The_App_Database_With_No_Agent_Open()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    WorkspaceServices workspace = WorkspaceComposition.CreateWorkspace(Settings(), Root, db.Database);

    await using (workspace)
    {
      ISelfDatabaseAccess database = workspace.Provider.GetRequiredService<ISelfDatabaseAccess>();
      Result<SelfDatabaseSchema> schema = await database.DescribeAsync(
          includeCounts: true, TestContext.Current.CancellationToken);

      Assert.True(schema.IsSuccess);
      Assert.Contains(schema.Value.Objects, o => o.Name == "state_keys");
    }
  }

  [Fact]
  public async Task ChangeSignal_Is_PerResolution_So_A_View_Owns_The_One_It_Disposes()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    WorkspaceServices workspace = WorkspaceComposition.CreateWorkspace(Settings(), Root, db.Database);

    await using (workspace)
    {
      IChangeSignal first = workspace.Provider.GetRequiredService<IChangeSignal>();
      IChangeSignal second = workspace.Provider.GetRequiredService<IChangeSignal>();

      Assert.NotSame(first, second);
    }
  }

  [Fact]
  public async Task Workspace_And_Session_Containers_Read_The_Same_Workspace_Rows()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = Settings("sk-or-test");
    WorkspaceServices workspace = WorkspaceComposition.CreateWorkspace(settings, Root, db.Database);

    await using (workspace)
    {
      IWorkflowStore workspaceStore = workspace.Provider.GetRequiredService<IWorkflowStore>();
      Result<WorkflowDefinition> created = await workspaceStore.CreateAsync(
          WorkflowDefinition.New("probe", "return 1;", null, null, null, DateTimeOffset.UtcNow),
          TestContext.Current.CancellationToken);
      Assert.True(created.IsSuccess, created.Error?.Message);

      using ServiceProvider session = new ServiceCollection()
          .AddEThangAgentCore(settings, Providers.OpenRouter,
              ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
              new AgentHostOptions(FixedWorkspaceContext.ForPath(Root), new UnrootedPathResolver()),
              db.Database)
          .BuildServiceProvider();
      Result<WorkflowCatalog> listed = await session.GetRequiredService<IWorkflowStore>()
          .ListAsync(null, TestContext.Current.CancellationToken);

      Assert.True(listed.IsSuccess, listed.Error?.Message);
      Assert.Contains(listed.Value.Workflows, workflow => workflow.Name == "probe");
    }
  }
}
