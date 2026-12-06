using eThangAgent.AgentDomain;
using eThangAgent.Local.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The local provider is wired into the same container as the hosted ones, behind its
///     own vendor id, so a session whose recorded binding names another vendor still serves a
///     model this one provides.
///     <para>IT IS REGISTERED WITHOUT A CREDENTIAL, because it has none to check: a server the
///     user has not started yet must still be offerable, or the vendor would be absent on
///     exactly the machine where it is about to work.</para>
///     <para>Nothing here makes a network call: every assertion is about a registration or a
///     resolved type.</para></summary>
[Trait("Category", "Process")]
public class LocalServerWiringTests
{
  private static readonly Uri UnreachableBaseUrl = new("http://127.0.0.1:1");

  private static AgentSettings Settings(string? localAddress = null) => new(
      new OpenRouterSettings("sk-or-test", UnreachableBaseUrl),
      new AgentRunOptions(null, 2),
      LocalServer: localAddress is null ? null : new LocalServerSettings(localAddress));

  private static ServiceProvider Build(TestAppDatabase database, AgentSettings settings,
      string providerName) =>
      new ServiceCollection()
          .AddEThangAgentCore(settings, providerName,
              ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
              new AgentHostOptions(
                  FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()),
              database.Database)
          .BuildServiceProvider();

  private static ModelConfig Config() => ModelConfig.Create("qwen4-35b-a3b", 512, 0.5f, 8192).Value!;

  [Fact]
  public void AnOpenRouterWiredContainer_ResolvesALocalProviderForALocalEntry()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, Settings(), Providers.OpenRouter);

    Result<IModelProvider> resolved = services.GetRequiredService<IModelProviderResolver>()
        .Resolve(Providers.Local, Config());

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    _ = Assert.IsType<LocalModelProvider>(resolved.Value);
  }

  [Fact]
  public void ALocalWiredContainer_ResolvesItsOwnProviderAndCatalog()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, Settings(), Providers.Local);

    _ = Assert.IsType<LocalModelProvider>(services.GetRequiredService<IModelProvider>());
    _ = Assert.IsType<LocalModelCatalog>(services.GetRequiredService<IModelCatalog>());
  }

  [Fact]
  public void TheLocalCatalog_IsRegistered_BesideTheHostedOnes_AndIsItsOwn()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, Settings(), Providers.OpenRouter);
    IModelProviderResolver resolver = services.GetRequiredService<IModelProviderResolver>();

    Result<IModelCatalog> local = resolver.Catalog(Providers.Local);
    Result<IModelCatalog> openRouter = resolver.Catalog(Providers.OpenRouter);

    Assert.True(local.IsSuccess, local.Error?.Message);
    Assert.True(openRouter.IsSuccess, openRouter.Error?.Message);
    _ = Assert.IsType<LocalModelCatalog>(local.Value);
    Assert.NotSame(openRouter.Value, local.Value);
  }

  [Fact]
  public void AConfiguredAddress_IsWhatTheResolvedConfigurationCarries()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices,
        Settings("http://192.168.1.9:8080"), Providers.Local);

    LocalServerConfiguration configuration = services.GetRequiredService<LocalServerConfiguration>();

    Assert.Equal("http://192.168.1.9:8080/", configuration.BaseUrl.AbsoluteUri);
  }

  [Fact]
  public void AnUnstatedAddress_IsTheDefault_SoTheVendorWorksOnAFreshMachine()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, Settings(), Providers.Local);

    LocalServerConfiguration configuration = services.GetRequiredService<LocalServerConfiguration>();

    Assert.Equal(LocalServerConfiguration.DefaultBaseUrl, configuration.BaseUrl.AbsoluteUri);
  }
}
