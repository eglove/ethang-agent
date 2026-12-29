using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>Plan mode at the composition seam: loading the plan skill through the session's
///     capability surface enters plan mode, mutating actions are then refused in-band while
///     read-only ones pass, the flag persists onto the root row so a resumed session comes
///     back read-only, and the session's exec engine refuses Shell and file-writing scripts.
///     </summary>
[Collection("EnvironmentSensitive")]
[Trait("Category", "Process")]
public class PlanModeWiringTests
{
  private static AgentSettings Settings() => new(
      new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
      new AgentRunOptions(null, 2));

  [Fact]
  public async Task PlanSkillLoad_GatesTheSurface_AndPersistsAcrossResume()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    string workspace = TestTempRoot.CreateDirectory("ethang-plan-mode-ws").FullName;
    AgentSession? open = null;
    bool disposed = false;
    try
    {
      AgentSessionFactory factory = new(Settings(), db.Database);
      Result<AgentSession> created = await factory.CreateAsync(
          workspace, Providers.OpenRouter, ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(created.IsSuccess, created.Error?.Message);
      open = created.Value;
      ICapabilityRegistry registry = created.Value.Services
          .GetRequiredService<Func<ICapabilityRegistry>>()();
      CancellationToken ct = TestContext.Current.CancellationToken;

      Result<ResolvedCapability> view = registry.Resolve("skill_view");
      Assert.True(view.IsSuccess);
      CapabilityInvocationResult loaded = await registry
          .InvokeAsync(view.Value, /*lang=json,strict*/ "{\"name\":\"plan\",\"timeoutSeconds\":30}", ct).ConfigureAwait(true);
      Assert.False(loaded.IsError, loaded.Content);
      PlanModeState state = created.Value.Services.GetRequiredService<PlanModeState>();
      Assert.True(state.Enabled);

      Result<ResolvedCapability> write = registry.Resolve("write");
      Assert.True(write.IsSuccess);
      CapabilityInvocationResult refused = await registry
          .InvokeAsync(write.Value, /*lang=json,strict*/ "{\"path\":\"x.txt\",\"content\":\"hi\",\"timeoutSeconds\":30}", ct)
          .ConfigureAwait(true);
      Assert.True(refused.IsError);
      Assert.StartsWith("Error [PlanMode]:", refused.Content, StringComparison.Ordinal);

      Result<ResolvedCapability> read = registry.Resolve("read");
      Assert.True(read.IsSuccess);
      CapabilityInvocationResult readResult = await registry.InvokeAsync(read.Value,
                               /*lang=json,strict*/
                               "{\"path\":\"missing.txt\",\"startLine\":1,\"endLine\":1,\"timeoutSeconds\":30}", ct).ConfigureAwait(true);
      Assert.DoesNotContain("PlanMode", readResult.Content, StringComparison.Ordinal);

      IExecEngine engine = created.Value.Services.GetRequiredService<IExecEngine>();
      Result<IReadOnlyList<ExecParseError>> validation = await engine
          .ValidateAsync(new ExecProgram("File.WriteAllText(\"x.txt\", \"hi\"); return 0;"), ct)
          .ConfigureAwait(true);
      Assert.True(validation.IsSuccess);
      Assert.Contains(validation.Value, e => e.Message.Contains(
          PlanModeScriptPolicy.ErrorCode, StringComparison.Ordinal));
      ExecRunResult shellRun = await engine
          .ExecuteAsync(new ExecProgram("return Shell(\"git\", \"status\").Stderr;"), ct)
          .ConfigureAwait(true);
      Assert.Contains(PlanModePolicy.ShellRefusal, shellRun.Output, StringComparison.Ordinal);

      await created.Value.Services.DisposeAsync().ConfigureAwait(true);
      disposed = true;
      Result<AgentSession> resumed = await factory
          .ResumeAsync(created.Value.RootId, ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(resumed.IsSuccess, resumed.Error?.Message);
      open = resumed.Value;
      Assert.True(resumed.Value.Services.GetRequiredService<PlanModeState>().Enabled);
      await resumed.Value.Services.DisposeAsync().ConfigureAwait(true);
      disposed = true;
    }
    finally
    {
      if (!disposed && open is not null)
      {
        await open.Services.DisposeAsync().ConfigureAwait(true);
      }

      // Named decision (CA1031): temp cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
      try
      {
        Directory.Delete(workspace, true);
      }
      catch { }
#pragma warning restore CA1031, S108
    }
  }
}
