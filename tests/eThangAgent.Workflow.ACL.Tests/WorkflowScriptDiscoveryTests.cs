using eThangAgent.CapabilityDomain;
using eThangAgent.FileSystem.ACL;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>Section 6's discovery contract: what a configured directory holds, how two directories
///     resolve one name, and what a script that does not compile says about itself.
///     <para>THE FILES ARE REAL. These cases write scripts to a temporary directory and scan it
///     through the production source, so a discovery rule is asserted against the file system
///     rather than against a fake that could agree with it.</para></summary>
public sealed class WorkflowScriptDiscoveryTests
{
  /// <summary>A directory with two scripts lists both, in name order, with the header each
  ///     declares.</summary>
  [Fact]
  public async Task ADirectory_ListsItsScriptsWithTheirHeaders()
  {
    string directory = NewDirectory();
    Write(directory, "alpha.cs", "// Alpha\n// Goal: the first one.\nreturn 1;");
    Write(directory, "beta.cs", "// Beta\n// Goal: the second one.\nreturn 2;");

    WorkflowScriptCatalog found = await ScanAsync(directory);

    Assert.Equal(["Alpha", "Beta"], [.. found.Scripts.Select(script => script.Name)]);
    Assert.Equal("the first one.", found.Scripts[0].Description);
  }

  /// <summary>A script whose header declares nothing is listed under its file name, because a
  ///     script that cannot be listed is a script nobody can start.</summary>
  [Fact]
  public async Task AScriptWithNoHeader_IsListedUnderItsFileName()
  {
    string directory = NewDirectory();
    Write(directory, "bare.cs", "return 1;");

    WorkflowScriptCatalog found = await ScanAsync(directory);

    Assert.Equal("bare", Assert.Single(found.Scripts).Name);
  }

  /// <summary>A script that does not compile is LISTED with its first error rather than omitted.
  ///     </summary>
  [Fact]
  public async Task AnUncompilableScript_IsListedWithItsFirstError()
  {
    string directory = NewDirectory();
    Write(directory, "broken.cs", "// Broken\nthis is not C# at all");

    WorkflowScriptCatalog found = await ScanAsync(directory);

    WorkflowScriptEntry entry = Assert.Single(found.Scripts);
    Assert.False(entry.Compiles);
    Assert.NotNull(entry.CompileError);
  }

  /// <summary>A name two directories both hold resolves to the WORKSPACE entry, and the shadowed
  ///     copy is named as a collision rather than silently dropped.</summary>
  [Fact]
  public async Task AWorkspaceScript_ShadowsAGlobalOneOfTheSameName()
  {
    string global = NewDirectory();
    string workspace = NewDirectory();
    Write(global, "shared.cs", "// Shared\n// Goal: the global copy.\nreturn 1;");
    Write(workspace, "shared.cs", "// Shared\n// Goal: the workspace copy.\nreturn 2;");

    WorkflowScriptCatalog found = await ScanAsync(
        new WorkflowDirectory(global, WorkflowDirectoryScope.Global),
        new WorkflowDirectory(workspace, WorkflowDirectoryScope.Workspace));

    WorkflowScriptEntry winner = Assert.Single(found.Scripts);
    Assert.Equal(WorkflowDirectoryScope.Workspace, winner.Scope);
    Assert.Equal("the workspace copy.", winner.Description);
    Assert.Contains(found.Diagnostics,
        line => line.Contains("collision", StringComparison.Ordinal)
            && line.Contains("global directory", StringComparison.Ordinal));
  }

  /// <summary>A configured directory that no longer exists is a diagnostic, not a failed
  ///     listing: the other directories still hold scripts worth starting.</summary>
  [Fact]
  public async Task AMissingDirectory_IsADiagnosticRatherThanAFailedListing()
  {
    string directory = NewDirectory();
    Write(directory, "alpha.cs", "// Alpha\nreturn 1;");
    string missing = Path.Combine(TestTempRoot.Root, "absent-" + Guid.NewGuid().ToString("N"));

    WorkflowScriptCatalog found = await ScanAsync(
        new WorkflowDirectory(missing, WorkflowDirectoryScope.Global),
        new WorkflowDirectory(directory, WorkflowDirectoryScope.Workspace));

    _ = Assert.Single(found.Scripts);
    Assert.Contains(found.Diagnostics,
        line => line.Contains(missing, StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>A script's fingerprint is its text's hash, so an edited script is a different
  ///     fingerprint.</summary>
  [Fact]
  public void AFingerprint_ChangesWhenTheTextDoes()
  {
    string original = WorkflowScriptFingerprint.Of("return 1;");

    Assert.Equal(original, WorkflowScriptFingerprint.Of("return 1;"));
    Assert.NotEqual(original, WorkflowScriptFingerprint.Of("return 2;"));
  }

  /// <summary>A script whose text differs from the fingerprint its last run recorded reads as
  ///     changed; one that never ran does not, because there is nothing to differ from.
  ///     </summary>
  [Fact]
  public void AScriptThatNeverRan_IsNotChanged()
  {
    WorkflowScriptEntry entry = new("C:\\wf\\a.cs", "A", null, WorkflowDirectoryScope.Global,
        WorkflowScriptFingerprint.Of("return 1;"));

    Assert.False(entry.ChangedSinceLastRun);
    Assert.Equal("never run", entry.RunState);

    WorkflowScriptEntry recorded = entry with { LastRunFingerprint = "0000000000000000" };
    Assert.True(recorded.ChangedSinceLastRun);
    Assert.Equal("changed", recorded.RunState);
  }

  /// <summary>Scans the given directories and asserts the scan succeeded, so a case fails on the
  ///     scan rather than on a null dereference.</summary>
  private static async Task<WorkflowScriptCatalog> ScanAsync(params WorkflowDirectory[] directories)
  {
    Result<WorkflowScriptCatalog> listed = await Catalog().ListAsync(directories,
        TestContext.Current.CancellationToken).ConfigureAwait(false);
    Assert.True(listed.IsSuccess, listed.Error?.Message ?? "expected a successful scan");
    return listed.Value;
  }

  /// <summary>Scans one directory as the only configured one.</summary>
  private static Task<WorkflowScriptCatalog> ScanAsync(string directory) =>
      ScanAsync(new WorkflowDirectory(directory, WorkflowDirectoryScope.Global));

  /// <summary>A catalog over the production source and the real compiler.</summary>
  private static WorkflowScriptCatalogService Catalog() =>
      new(new DirectoryWorkflowScriptSource(), new ScriptWorkflowValidator(
          new CSharpScriptExecEngine(() => CapabilityRegistry.Create([]),
              workspaceRoot: () => AppContext.BaseDirectory,
              globalsType: typeof(WorkflowScriptGlobals))));

  /// <summary>A fresh directory under the run's own scratch root.</summary>
  private static string NewDirectory() =>
      TestTempRoot.CreateDirectory("wf-discovery").FullName;

  /// <summary>Writes one script into <paramref name="directory"/>.</summary>
  private static void Write(string directory, string name, string text) =>
      File.WriteAllText(Path.Combine(directory, name), text);
}
