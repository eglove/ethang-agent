using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>Skill registry wiring (plan #29 task 11): service, adapters, and
///     both tools resolve in a container; a container with NO configured skill
///     directories still builds and the service reports NoTarget at use time —
///     never a composition failure.</summary>
[Trait("Category", "Process")]
public class SkillRegistryWiringTests
{
  private static ServiceProvider Build()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    return new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(
                FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()), db.Database)
        .BuildServiceProvider();
  }

  [Fact]
  public void Service_And_Adapters_Resolve()
  {
    using ServiceProvider services = Build();
    Assert.Same(services.GetRequiredService<SkillRegistryService>(), services.GetRequiredService<SkillRegistryService>());
    Assert.NotNull(services.GetRequiredService<ISkillRegistryAccess>());
    Assert.NotNull(services.GetRequiredService<ISkillsShAccess>());
  }

  [Fact]
  public void BothTools_Advertise()
  {
    using ServiceProvider services = Build();
    AgentToolsProvider tools = services.GetRequiredService<AgentToolsProvider>();
    Assert.Contains(tools.Actions, a => a.Name == "skill_search");
    Assert.Contains(tools.Actions, a => a.Name == "skill_registry");
  }

  [Fact]
  public async Task Container_WithoutDirectories_InstallReportsNoTarget()
  {
    using ServiceProvider services = Build();
    SkillRegistryService service = services.GetRequiredService<SkillRegistryService>();
    Result<SkillAddress> address = SkillAddress.Create(new Uri(FixtureRepo()).ToString());
    Assert.True(address.IsSuccess);
    Result<SkillInstallReport> r = await service.InstallAsync(address.Value, null, false, false, TestContext.Current.CancellationToken);
    Assert.False(r.IsSuccess);
    Assert.Equal("NoTarget", r.Error.Code);
  }

  /// <summary>A local repository carrying one skill, so the pipeline reaches the target
  ///     resolution instead of failing at the clone.</summary>
  private static string FixtureRepo()
  {
    string repo = TestTempRoot.CreateDirectory("ethang-wiring-repo").FullName;
    RunGit(repo, "init", "-b", "main");
    RunGit(repo, "config", "user.email", "test@example.com");
    RunGit(repo, "config", "user.name", "Test");
    _ = Directory.CreateDirectory(Path.Combine(repo, "skills", "deploy-helper"));
    File.WriteAllText(Path.Combine(repo, "skills", "deploy-helper", "SKILL.md"),
        "---\nname: deploy-helper\ndescription: Deploys the service.\n---\nUse when deploying.");
    RunGit(repo, "add", ".");
    RunGit(repo, "commit", "-m", "fixture");
    return repo;
  }

  private static void RunGit(string workdir, params string[] args)
  {
    System.Diagnostics.ProcessStartInfo psi = new("git")
    {
      WorkingDirectory = workdir,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    foreach (string a in args)
    {
      psi.ArgumentList.Add(a);
    }

    using System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi)!;
    _ = p.StandardOutput.ReadToEnd();
    _ = p.StandardError.ReadToEnd();
    _ = p.WaitForExit(TestCeiling.Value);
  }
}
