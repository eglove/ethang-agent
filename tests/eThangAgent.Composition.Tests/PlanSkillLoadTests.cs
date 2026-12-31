using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>Loading the plan skill at the composition seam: the skill is guidance only. The
///     session's capability surface stays whole - a mutating action after the skill loads
///     runs and writes its file, with no plan-mode refusal and no flag that could refuse it.
///     </summary>
[Collection("EnvironmentSensitive")]
[Trait("Category", "Process")]
public class PlanSkillLoadTests
{
  private static AgentSettings Settings() => new(
      new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
      new AgentRunOptions(null, 2));

  [Fact]
  public async Task LoadingPlanSkill_LeavesTheSessionSurfaceOpen()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    string workspace = TestTempRoot.CreateDirectory("ethang-plan-skill-ws").FullName;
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

      Result<ResolvedCapability> write = registry.Resolve("write");
      Assert.True(write.IsSuccess);
      CapabilityInvocationResult written = await registry
          .InvokeAsync(write.Value, /*lang=json,strict*/ "{\"path\":\"plan-notes.txt\",\"content\":\"hi\",\"timeoutSeconds\":30}", ct)
          .ConfigureAwait(true);
      Assert.False(written.IsError, written.Content);

      await created.Value.Services.DisposeAsync().ConfigureAwait(true);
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
