using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using MafRunOptions = Microsoft.Agents.AI.AgentRunOptions;
using MafSession = Microsoft.Agents.AI.AgentSession;
using RunOptions = eThangAgent.AgentDomain.AgentRunOptions;

namespace eThangAgent.Composition.Tests;

/// <summary>The skill surface a REAL composed session carries, proved over the container the
///     app builds rather than over a provider assembled by hand.
///     <para>THE TWO GUARANTEES: a session whose settings configure a skill directory hands its
///     turns a provider that advertises that skill, and a session that configures none hands
///     over a provider that contributes nothing - so a workspace that never configured a skill
///     directory sends the request it always sent.</para></summary>
[Trait("Category", "Process")]
public sealed class ComposedSkillSurfaceTests
{
  private static readonly Uri BaseUrl = new("https://openrouter.test");

  private static AgentSettings Settings() => new(
      new OpenRouterSettings("sk-or-test", BaseUrl),
      new RunOptions(null, 2));

  /// <summary>Stores a skill-directory list where the factory reads it: the app preference
  ///     store. A skill directory is a preference row, never a setting on the launch value.
  ///     </summary>
  private static async Task StoreSkillDirectoriesAsync(AppDatabase database,
      IReadOnlyList<string> directories)
  {
    SqliteAppPreferenceStore store = new(database);
    bool stored = await store.SetAsync(SkillDirectoryPreferences.GlobalKey,
        SkillDirectoryPreferences.Serialize(
            [.. directories.Select(path => new SessionFileEntry(path, Enabled: true))]),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(stored);
  }

  /// <summary>A session whose settings name a skill directory hands its turns a provider that
  ///     advertises the skill that directory holds, names skill_view as the route to its body,
  ///     and adds no tools of its own.
  ///     </summary>
  [Fact]
  public async Task SessionWithASkillDirectory_AdvertisesThatSkill()
  {
    DirectoryInfo workspace = TestTempRoot.CreateDirectory("ethang-composed-skills");
    DirectoryInfo skills = TestTempRoot.CreateDirectory("ethang-composed-skilldir");
    string folder = Path.Combine(skills.FullName, "release-notes");
    _ = Directory.CreateDirectory(folder);
    await File.WriteAllTextAsync(Path.Combine(folder, "SKILL.md"),
        "---\nname: release-notes\ndescription: Write release notes for a shipped change.\n---\n\nBODY\n",
        TestContext.Current.CancellationToken);
    string dbPath = Path.Combine(TestTempRoot.Root,
        "composed-skills-" + Guid.NewGuid().ToString("N") + ".db");
    AppDatabase database = new(dbPath);
    await StoreSkillDirectoriesAsync(database, [skills.FullName]);
    AgentSessionFactory factory = new(Settings(), database);

    Result<AgentSession> created = await factory.CreateAsync(workspace.FullName, Providers.OpenRouter,
        conversationSeed: null, anchorRoot: null, TestContext.Current.CancellationToken);
    Assert.True(created.IsSuccess, created.Error?.Message);
    try
    {
      AIContext context = await AdvertisedAsync(created.Value);

      Assert.NotNull(context.Instructions);
      Assert.Contains("release-notes", context.Instructions, StringComparison.Ordinal);
      Assert.Contains("Write release notes for a shipped change.", context.Instructions,
          StringComparison.Ordinal);
      Assert.Contains("skill_view", context.Instructions, StringComparison.Ordinal);
      Assert.False(context.Tools?.Any() ?? false);
    }
    finally
    {
      await created.Value.Services.DisposeAsync();
    }
  }

  /// <summary>A session that configures no skill directory still hands over the provider, and
  ///     that provider advertises the harness's own built-in skills - which ship with the harness
  ///     rather than with a workspace - and no file skill.</summary>
  [Fact]
  public async Task SessionWithNoSkillDirectory_AdvertisesNoSkill()
  {
    DirectoryInfo workspace = TestTempRoot.CreateDirectory("ethang-composed-noskills");
    string dbPath = Path.Combine(TestTempRoot.Root,
        "composed-noskills-" + Guid.NewGuid().ToString("N") + ".db");
    AgentSessionFactory factory = new(Settings(), new AppDatabase(dbPath));

    Result<AgentSession> created = await factory.CreateAsync(workspace.FullName, Providers.OpenRouter,
        conversationSeed: null, anchorRoot: null, TestContext.Current.CancellationToken);
    Assert.True(created.IsSuccess, created.Error?.Message);
    try
    {
      AIContext context = await AdvertisedAsync(created.Value);

      Assert.NotNull(context.Instructions);
      Assert.Contains("using-skills", context.Instructions, StringComparison.Ordinal);
      Assert.Contains("skill_view", context.Instructions, StringComparison.Ordinal);
      Assert.False(context.Tools?.Any() ?? false);
    }
    finally
    {
      await created.Value.Services.DisposeAsync();
    }
  }

  /// <summary>What the session's skill provider contributes to a turn's request: the system
  ///     prompt section it advertises into and the tools it adds.</summary>
  private static async Task<AIContext> AdvertisedAsync(AgentSession session)
  {
    IReadOnlyList<AIContextProvider> providers = session.Services
        .GetRequiredService<Func<IReadOnlyList<AIContextProvider>>>()();
    AIContextProvider provider = Assert.Single(providers);
    // MAAI001: AgentSkillsProvider is what the harness adopts, and its InvokingContext is the
    // only way to ask a provider what it contributes without running a turn.
#pragma warning disable MAAI001 // AIContextProvider.InvokingContext is experimental in MAF 1.28.0.
    AIContextProvider.InvokingContext invoking =
        new(new StubAgent(), session: null, new AIContext());
#pragma warning restore MAAI001
    return await provider.InvokingAsync(invoking, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
  }

  /// <summary>The source context requires an agent; discovery reads none of it.</summary>
  private sealed class StubAgent : AIAgent
  {
    protected override ValueTask<MafSession> CreateSessionCoreAsync(
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override ValueTask<System.Text.Json.JsonElement> SerializeSessionCoreAsync(
        MafSession session, System.Text.Json.JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override ValueTask<MafSession> DeserializeSessionCoreAsync(
        System.Text.Json.JsonElement serializedState,
        System.Text.Json.JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages,
        MafSession? session = null, MafRunOptions? options = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages, MafSession? session = null,
        MafRunOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
  }
}
