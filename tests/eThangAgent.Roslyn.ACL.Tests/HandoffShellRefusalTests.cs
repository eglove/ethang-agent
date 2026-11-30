using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Roslyn.ACL.Tests;

/// <summary>The handoff turn's spawn refusal (plan #249). Shell is a script global rather than
///     a capability, so narrowing the capability registry does not reach it: without this
///     guard a model told to hand the work off keeps working through Shell. The refusal is a
///     readable ShellResult with a non-zero exit, never a throw, so the program keeps running
///     and reads why.</summary>
[Trait("Category", "Process")]
public class HandoffShellRefusalTests
{
  private static ScriptGlobals Globals(Func<bool>? handoffTurn) =>
      new(new EmptyRegistry(), TestTempRoot.Root, TestTempRoot.Root, handoffTurn: handoffTurn);

  [Fact]
  public void HandoffTurn_Shell_IsRefused_AndNothingSpawns()
  {
    ScriptGlobals globals = Globals(() => true);

    ShellResult result = globals.Shell("git", "status");

    Assert.Equal(-1, result.ExitCode);
    Assert.Contains("Error [HandoffTurn]", result.Stderr, StringComparison.Ordinal);
    Assert.Contains("agent.launch", result.Stderr, StringComparison.Ordinal);
    Assert.Equal(string.Empty, result.Stdout);
  }

  [Fact]
  public void HandoffTurn_RefusesEveryCommand_NotJustTheFirst()
  {
    ScriptGlobals globals = Globals(() => true);

    Assert.Equal(-1, globals.Shell("dotnet", "build").ExitCode);
    Assert.Equal(-1, globals.Shell("echo", "hello").ExitCode);
  }

  [Fact]
  public void OrdinaryTurn_SpawnsExactlyAsBefore()
  {
    ScriptGlobals globals = Globals(() => false);

    ShellResult result = globals.Shell("cmd", "/c", "exit 0");

    Assert.Equal(0, result.ExitCode);
  }

  [Fact]
  public void NoPredicateWired_RefusesNothing()
  {
    ScriptGlobals globals = Globals(null);

    Assert.Equal(0, globals.Shell("cmd", "/c", "exit 0").ExitCode);
  }

  // Shell never resolves tools or invokes capabilities; an empty registry stub satisfies
  // ScriptTools' non-null contract.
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
