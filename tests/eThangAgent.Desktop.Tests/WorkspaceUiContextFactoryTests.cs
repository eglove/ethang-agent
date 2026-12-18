using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;
using eThangAgent.WorkspaceUi.ACL;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>The seams a workspace's own UI is handed: the shell's acting seams reach the UI
///     through the context, so a UI opens a file the same way a markdown link does.</summary>
public sealed class WorkspaceUiContextFactoryTests : IDisposable
{
  private readonly string _root =
      Path.Combine(TestTempRoot.Root, "ethang-ui-context-" + Guid.NewGuid().ToString("N"));

  public WorkspaceUiContextFactoryTests() => _ = Directory.CreateDirectory(_root);

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, true);
    }
    catch (IOException)
    {
      // best-effort temp cleanup
    }
    catch (UnauthorizedAccessException)
    {
      // best-effort temp cleanup
    }

    GC.SuppressFinalize(this);
  }

  private sealed class FakeHost : IWorkspaceUiHost
  {
    public IAgentLaunchCommand Agents => null!;

    public IWorkspaceUiAgentTurns AgentTurns => null!;

    public IWorkflowGraphRunner WorkflowRuns => null!;

    public IWorkspaceFileNavigation Navigation { get; } = new FakeNavigation();
  }

  private sealed class FakeNavigation : IWorkspaceFileNavigation
  {
    public Task<Result<bool>> OpenFileAsync(string path, int? line = null,
        CancellationToken ct = default) => Task.FromResult(Result.Success(true));
  }

  [Fact]
  public async Task Create_HandsTheUiTheShellsNavigationSeam()
  {
    using TestAppDatabase database = TestAppDatabase.Create();
    FakeHost host = new();
    AgentSettings settings = new(
        new OpenRouterSettings(null, new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));

    Result<WorkspaceUiContext> created = WorkspaceUiContextFactory.Create(settings, _root,
        database.Database, host);

    Assert.True(created.IsSuccess, created.IsSuccess ? string.Empty : created.Error.Message);
    WorkspaceUiContext context = created.Value;
    try
    {
      Assert.Same(host.Navigation, context.Navigation);
    }
    finally
    {
      await context.DisposeAsync().ConfigureAwait(true);
    }
  }
}
