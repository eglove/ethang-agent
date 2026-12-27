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
///     <para>IT IS REGISTERED WITHOUT A CREDENTIAL, because it has none to check - but only once
///     an address is configured. A vendor nobody pointed at a server has no transport and no
///     catalog, so it reports <c>ProviderNotConfigured</c> instead of a connection fault.</para>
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

  /// <summary>Settings that carry a local server and NO OpenRouter key: a user who runs only a
  ///     local server and never signed in to a hosted vendor.</summary>
  private static AgentSettings LocalOnlySettings() => new(
      new OpenRouterSettings(null, UnreachableBaseUrl),
      new AgentRunOptions(null, 2),
      LocalServer: new LocalServerSettings("http://127.0.0.1:1234"));

  /// <summary>Settings with a local server named, which is what wires the vendor at all.
  ///     </summary>
  private static AgentSettings LocalSettings => Settings("http://127.0.0.1:1234");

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
    using ServiceProvider services = Build(dbservices, LocalSettings, Providers.OpenRouter);

    Result<IModelProvider> resolved = services.GetRequiredService<IModelProviderResolver>()
        .Resolve(Providers.Local, Config());

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    _ = Assert.IsType<LocalModelProvider>(resolved.Value);
  }

  [Fact]
  public void ALocalWiredContainer_ResolvesItsOwnProviderAndCatalog()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, LocalSettings, Providers.Local);

    _ = Assert.IsType<LocalModelProvider>(services.GetRequiredService<IModelProvider>());
    _ = Assert.IsType<LocalModelCatalog>(services.GetRequiredService<IModelCatalog>());
  }

  [Fact]
  public void TheLocalCatalog_IsRegistered_BesideTheHostedOnes_AndIsItsOwn()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, LocalSettings, Providers.OpenRouter);
    IModelProviderResolver resolver = services.GetRequiredService<IModelProviderResolver>();

    Result<IModelCatalog> local = resolver.Catalog(Providers.Local);
    Result<IModelCatalog> openRouter = resolver.Catalog(Providers.OpenRouter);

    Assert.True(local.IsSuccess, local.Error?.Message);
    Assert.True(openRouter.IsSuccess, openRouter.Error?.Message);
    _ = Assert.IsType<LocalModelCatalog>(local.Value);
    Assert.NotSame(openRouter.Value, local.Value);
  }

  [Fact]
  public void AnUnconfiguredLocalServer_IsNotWiredAtAll_SoItReportsTheSetupGap()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, Settings(), Providers.OpenRouter);

    Result<IModelProvider> provider = services.GetRequiredService<IModelProviderResolver>()
        .Resolve(Providers.Local, Config());
    Result<IModelCatalog> catalog = services.GetRequiredService<IModelProviderResolver>()
        .Catalog(Providers.Local);

    Assert.False(provider.IsSuccess);
    Assert.Equal("ProviderNotConfigured", provider.Error.Code);
    Assert.False(catalog.IsSuccess);
    Assert.Equal("ProviderNotConfigured", catalog.Error.Code);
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
  public void ALocalSession_Builds_WithoutAnOpenRouterKey()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, LocalOnlySettings(), Providers.Local);

    _ = Assert.IsType<LocalModelProvider>(services.GetRequiredService<IModelProvider>());
  }

  [Fact]
  public void AnOpenRouterSession_WithoutAKey_IsRefusedByName()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();

    InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
        () => Build(dbservices, LocalOnlySettings(), Providers.OpenRouter));

    Assert.Contains("API key is not configured", refused.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void AnUnstatedAddress_ConfiguresNoVendor_SoAConfigurationCannotBeResolved()
  {
    using TestAppDatabase dbservices = TestAppDatabase.Create();
    using ServiceProvider services = Build(dbservices, Settings(), Providers.OpenRouter);

    Assert.Null(services.GetService<LocalServerConfiguration>());
  }
}
