using System.Diagnostics;
using System.Globalization;
using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Roslyn.ACL.Tests;

/// <summary>Shell containment tests (2026-10-17 incident: 4 orphaned testhosts
///     sat 6 hours / ~625 MB, 24 dotnet build servers ~2.3 GB after children ran
///     dotnet test/build via Shell). Every Shell() spawn is assigned to a
///     kill-on-close Job Object (the MCP ACL's JobObject pattern): the spawned
///     tree dies with the exec call that created it, and an app exit reaps
///     everything. The build-server question is decided here: kill-on-close for
///     ALL spawns — a killed VBCSCompiler costs one cold rebuild next call
///     (its own idle timer would have reaped it ~15 min later anyway), while a
///     surviving orphan costs gigabytes for hours; correctness over speed.
///     The detached grandchild's pid is captured through the Shell stdout
///     (Start-Process -PassThru) — the only observation window, since the
///     reaping happens inside the Shell call.</summary>
[Trait("Category", "Process")]
public class ShellContainmentTests
{
  // The detached-grandchild shape: the direct child (node) exits after spawning a
  // grandchild that outlives it — the exact orphan shape the incident measured (a
  // testhost surviving its dotnet parent). The pid of the detached grandchild rides
  // the Shell stdout. The grandchild is named by ABSOLUTE path because this spawn is
  // detached and resolves its own PATH: a relative name would fail on a machine whose
  // PATH the child does not inherit, which is a fact about the fixture rather than
  // about containment.
  private const string SpawnDetachedChildAndPrintPid =
      "const { spawn } = require('child_process');"
      + "const child = spawn('C:\\\\Windows\\\\System32\\\\PING.EXE', ['-n', '60', '127.0.0.1'],"
      + " { detached: true, stdio: 'ignore' });"
      + "child.unref();"
      + "console.log(child.pid);";

  [Fact]
  public async Task Shell_TreeDies_WithTheExecCall()
  {
    ScriptGlobals globals = new(NoopRegistry(), TestTempRoot.Root, TestTempRoot.Root);

    ShellResult result = globals.Shell("node", "-e", SpawnDetachedChildAndPrintPid);

    Assert.Equal(0, result.ExitCode);
    int orphanPid = int.Parse(result.Stdout.Trim(), CultureInfo.InvariantCulture);
    Process? orphan = null;
    try
    {
      orphan = Process.GetProcessById(orphanPid);
    }
    catch (ArgumentException)
    {
      // Already reaped — the assertion below still holds.
    }

    // The job closes when the Shell call returns (the Process handle is
    // disposed in the using scope), so the kernel has already reaped the
    // detached grandchild by the time this runs.
    Assert.True(orphan is null || orphan.HasExited,
        $"the detached grandchild (pid {orphanPid}) must be reaped when the Shell call returns");
    if (orphan is not null)
    {
      Task exit = orphan.WaitForExitAsync(TestContext.Current.CancellationToken);
      _ = await Task.WhenAny(exit, Task.Delay(TestCeiling.Value,
          TestContext.Current.CancellationToken)).ConfigureAwait(true);
      Assert.True(orphan.HasExited,
          $"the detached grandchild (pid {orphanPid}) must be reaped when the Shell call returns");
    }
  }

  // Shell never resolves tools or invokes capabilities; an empty registry stub
  // satisfies ScriptTools' non-null contract.
  private static EmptyRegistry NoopRegistry() => new();

  private sealed class EmptyRegistry : ICapabilityRegistry
  {
    public Result<ResolvedCapability> Resolve(string nameOrRef) =>
        Result.Failure<ResolvedCapability>(new DomainError("NotFound", "unused"));

    public IReadOnlyList<ProviderCapabilities> Providers => [];

    public Task<CapabilityInvocationResult> InvokeAsync(
        ResolvedCapability capability, string jsonArguments, CancellationToken ct = default) =>
        throw new NotSupportedException("unused");
  }
}
