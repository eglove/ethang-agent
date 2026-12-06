using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>A session that has chosen no model says so, whatever vendor it is bound to.
///     <para>THE BOOTSTRAP ID IS NOT A MODEL, and the resolver must never ask a provider for
///     one. A local server has no universal model id at all - its models are whatever the user
///     loaded - so a bootstrap name that reached the wire would be a request for a model that
///     cannot exist, reported as the server's fault instead of as the user's missing choice.
///     </para></summary>
public class RootAgentResolverBootstrapTests
{
  private static async Task<AgentId> SeedRootAsync(FakeAgentStore store, string bootstrapModel)
  {
    AgentId rootId = AgentId.NewId();
    _ = await store.SaveAsync(AgentRecord.Root(rootId, DateTimeOffset.UtcNow, "C:/workspaces/demo",
        "local", modelUsed: bootstrapModel)).ConfigureAwait(false);
    return rootId;
  }

  /// <summary>A context whose window source knows NO model: the state a server is in when it
  ///     does not serve the model it was asked for.</summary>
  private static RootModelContext Ctx(FakeAgentStore store, AgentId rootId, string bootstrapModel) =>
      new(store, new RootSessionIdentity { Id = rootId }, bootstrapModel, 2048, 0.7f,
          new UnknownModelWindowSource(), VendorResolver.ForEveryVendor(new ListingCatalog()));

  /// <summary>A context whose window source knows every model, for the case where the user HAS
  ///     chosen one.</summary>
  private static RootModelContext KnownCtx(FakeAgentStore store, AgentId rootId, string bootstrapModel) =>
      new(store, new RootSessionIdentity { Id = rootId }, bootstrapModel, 2048, 0.7f,
          new FixedWindowSource(), VendorResolver.ForEveryVendor(new ListingCatalog()));

  [Fact]
  public async Task ALocalSessionWithNoChoice_FailsNoModelSelected_RatherThanAskingForTheBootstrapName()
  {
    const string bootstrap = "local:unselected";
    FakeAgentStore store = new();
    AgentId rootId = await SeedRootAsync(store, bootstrap);
    RootAgentResolver resolver = new(Ctx(store, rootId, bootstrap));

    Result<(ModelConfig Config, string? Notice)> resolution =
        await resolver.ResolveAsync(ct: TestContext.Current.CancellationToken);

    Assert.False(resolution.IsSuccess);
    Assert.Equal("NoModelSelected", resolution.Error.Code);
    Assert.DoesNotContain(bootstrap, resolution.Error.Message, StringComparison.Ordinal);
  }

  /// <summary>THE SHAPE THE APP ACTUALLY PRODUCES. The session view-model states the
  ///     bootstrap name as the live preference when the user has chosen nothing, so the resolver
  ///     sees a one-entry list naming a model that does not exist - and must report the missing
  ///     CHOICE, not a missing catalog window for a name no server was ever asked for.</summary>
  [Fact]
  public async Task ALocalSessionWhoseOnlyEntryIsTheBootstrapName_FailsNoModelSelected()
  {
    const string bootstrap = "local:unselected";
    FakeAgentStore store = new();
    AgentId rootId = await SeedRootAsync(store, bootstrap);
    SessionModelPreferences preferences = new()
    {
      Entries = [new ModelSelectionEntry(bootstrap, ModelVendors.Local)],
    };
    RootAgentResolver resolver = new(Ctx(store, rootId, bootstrap), preferences);

    Result<(ModelConfig Config, string? Notice)> resolution =
        await resolver.ResolveAsync(ct: TestContext.Current.CancellationToken);

    Assert.False(resolution.IsSuccess);
    Assert.Equal("NoModelSelected", resolution.Error.Code);
    Assert.DoesNotContain(bootstrap, resolution.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AChosenLocalModel_IsServed_EvenThoughTheBootstrapNameIsNotAModel()
  {
    const string bootstrap = "local:unselected";
    FakeAgentStore store = new();
    AgentId rootId = await SeedRootAsync(store, bootstrap);
    SessionModelPreferences preferences = new()
    {
      Entries = [new ModelSelectionEntry("qwen4-35b-a3b", ModelVendors.Local)],
    };
    RootAgentResolver resolver = new(KnownCtx(store, rootId, bootstrap), preferences);

    Result<(ModelConfig Config, string? Notice)> resolution =
        await resolver.ResolveAsync(ct: TestContext.Current.CancellationToken);

    Assert.True(resolution.IsSuccess, resolution.Error?.Message);
    Assert.Equal("qwen4-35b-a3b", resolution.Value.Config.ModelId);
  }
}
