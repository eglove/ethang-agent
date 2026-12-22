using eThangAgent.CapabilityDomain;
using eThangAgent.FileSystem.ACL;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>The repository's own workflow scripts compile against the shipped script API.
///     <para>A SCRIPT THAT STOPS COMPILING IS A SCRIPT NOBODY CAN START, and the first place
///     that would surface is the catalog the moment someone opens the Workflows view. This
///     case moves that discovery into the build.</para></summary>
public sealed class RepositoryWorkflowScriptTests
{
  [Fact]
  public async Task EveryScriptInTheWorkspaceWorkflowDirectory_Compiles()
  {
    string directory = Path.Combine(RepoRoot(), ".ethang", "workflows");
    Assert.True(Directory.Exists(directory), "the workspace workflow directory is missing: " + directory);

    WorkflowScriptCatalogService catalog = new(new DirectoryWorkflowScriptSource(),
        new ScriptWorkflowValidator(new CSharpScriptExecEngine(
            () => CapabilityRegistry.Create([]),
            workspaceRoot: () => AppContext.BaseDirectory,
            globalsType: typeof(WorkflowScriptGlobals))));

    Result<WorkflowScriptCatalog> listed = await catalog.ListAsync(
        [new WorkflowDirectory(directory, WorkflowDirectoryScope.Workspace)],
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(listed.IsSuccess, listed.Error?.Message ?? "expected a successful scan");
    Assert.NotEmpty(listed.Value.Scripts);
    Assert.All(listed.Value.Scripts, script =>
        Assert.True(script.Compiles, script.Name + ": " + script.CompileError));
  }

  /// <summary>The repository root, found by walking up from the test assembly.</summary>
  private static string RepoRoot()
  {
    DirectoryInfo? dir = new(typeof(RepositoryWorkflowScriptTests).Assembly.Location);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "eThangAgent.slnx")))
    {
      dir = dir.Parent;
    }

    return dir!.FullName;
  }
}
