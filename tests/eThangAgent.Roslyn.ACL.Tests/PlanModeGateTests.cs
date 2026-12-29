using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Roslyn.ACL.Tests;

/// <summary>The plan-mode gate inside exec: a session in plan mode refuses Shell and refuses a
///     program that names a mutating file or process API at compile, while read-only calls
///     compile and run as before.</summary>
public class PlanModeGateTests
{
  private static CSharpScriptExecEngine Engine(bool planMode) =>
      new(() => CapabilityRegistry.Create([]), workspaceRoot: () => AppContext.BaseDirectory,
          gates: new ExecGates(PlanMode: () => planMode));

  private static async Task<IReadOnlyList<string>> ViolationsAsync(string program, bool planMode = true)
  {
    Result<IReadOnlyList<ExecParseError>> result = await Engine(planMode)
        .ValidateAsync(new ExecProgram(program), TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(result.IsSuccess, "validation itself must not fault");
    return [.. result.Value.Select(e => e.Message)];
  }

  [Fact]
  public async Task PlanMode_FileWrite_IsBlocked()
  {
    IReadOnlyList<string> violations = await ViolationsAsync(
        "File.WriteAllText(\"x.txt\", \"hi\"); return 0;").ConfigureAwait(true);

    Assert.NotEmpty(violations);
    Assert.Contains(PlanModeScriptPolicy.ErrorCode, string.Join("\n", violations), StringComparison.Ordinal);
  }

  [Fact]
  public async Task PlanMode_DirectoryCreate_IsBlocked()
  {
    IReadOnlyList<string> violations = await ViolationsAsync(
        "Directory.CreateDirectory(\"d\"); return 0;").ConfigureAwait(true);

    Assert.NotEmpty(violations);
  }

  [Fact]
  public async Task PlanMode_ProcessStart_IsBlocked()
  {
    IReadOnlyList<string> violations = await ViolationsAsync(
        "System.Diagnostics.Process.Start(\"cmd\"); return 0;").ConfigureAwait(true);

    Assert.NotEmpty(violations);
  }

  [Fact]
  public async Task PlanMode_FileStreamCreation_IsBlocked()
  {
    IReadOnlyList<string> violations = await ViolationsAsync(
        "using System.IO; new FileStream(\"x.bin\", FileMode.Create); return 0;").ConfigureAwait(true);

    Assert.NotEmpty(violations);
  }

  [Fact]
  public async Task PlanMode_FileRead_IsAllowed()
  {
    IReadOnlyList<string> violations = await ViolationsAsync(
        "return File.Exists(\"x.txt\");").ConfigureAwait(true);

    Assert.Empty(violations);
  }

  [Fact]
  public async Task OutsidePlanMode_FileWrite_IsNotBlocked()
  {
    IReadOnlyList<string> violations = await ViolationsAsync(
        "File.WriteAllText(\"x.txt\", \"hi\"); return 0;", planMode: false).ConfigureAwait(true);

    Assert.Empty(violations);
  }

  [Fact]
  [Trait("Category", "Process")]
  public void PlanMode_Shell_IsRefused()
  {
    ScriptGlobals globals = new(new EmptyRegistry(), TestTempRoot.Root, TestTempRoot.Root,
        planMode: () => true);

    ShellResult result = globals.Shell("git", "status");

    Assert.Equal(-1, result.ExitCode);
    Assert.Contains("Error [PlanMode]", result.Stderr, StringComparison.Ordinal);
  }

  [Fact]
  [Trait("Category", "Process")]
  public void OutsidePlanMode_Shell_IsNotRefusedByPlanMode()
  {
    ScriptGlobals globals = new(new EmptyRegistry(), TestTempRoot.Root, TestTempRoot.Root,
        planMode: () => false);

    Assert.DoesNotContain("PlanMode", globals.Shell("cmd", "/c", "exit 0").Stderr, StringComparison.Ordinal);
  }

  private sealed class EmptyRegistry : ICapabilityRegistry
  {
    public IReadOnlyList<ProviderCapabilities> Providers => [];

    public Result<ResolvedCapability> Resolve(string nameOrRef)
        => Result.Failure<ResolvedCapability>(new DomainError("UnknownAction", nameOrRef));

    public Task<CapabilityInvocationResult> InvokeAsync(
        ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
        => Task.FromResult(CapabilityInvocationResult.Fail("stub"));
  }
}
