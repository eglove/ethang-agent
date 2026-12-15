using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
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
      Assert.NotNull(services.GetService<IGitHubAccess>());
      Assert.NotNull(services.GetService<IExperimentLedgerAccess>());
      Assert.NotNull(services.GetService<IMcpServerStore>());
      Assert.NotNull(services.GetService<IMcpServerAccess>());
      Assert.NotNull(services.GetService<IUsageQueries>());
      Assert.NotNull(services.GetService<WorkflowScriptLocator>());
      Assert.NotNull(services.GetService<IModelProviderResolver>());
      Assert.Equal(WorkspaceIdentity.For(Root), workspace.WorkspaceId);
      Assert.Equal(WorkspaceIdentity.For(Root),
          services.GetRequiredService<IWorkspaceContext>().WorkspaceId);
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
