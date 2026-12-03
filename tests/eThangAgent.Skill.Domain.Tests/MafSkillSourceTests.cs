using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>Discovery contract for <see cref="MafSkillSource" />: the same files the
///     harness's own directory scan finds, reported as MAF skills, with a malformed file
///     skipped rather than failing the load.</summary>
public sealed class MafSkillSourceTests : IDisposable
{
  private const string SkillFileName = "SKILL.md";

  private readonly string _root = Path.Combine(TestTempRoot.Root,
      "ethang-mafskills-" + Guid.NewGuid().ToString("N"));

  public MafSkillSourceTests() => _ = Directory.CreateDirectory(_root);

  public void Dispose()
  {
    if (Directory.Exists(_root))
    {
      Directory.Delete(_root, recursive: true);
    }
  }


  /// <summary>One skill folder holding a frontmatter-bearing SKILL.md is one skill whose
  ///     name and description are the file's own.</summary>
  [Fact]
  public async Task FolderHoldingASkillFile_YieldsOneSkillWithThatNameAndDescription()
  {
    WriteSkill(Path.Combine(_root, "release-notes"), "release-notes",
        "Write release notes for a shipped change.", "BODY");

    IList<AgentSkill> skills = await DiscoverAsync(_root);

    AgentSkill skill = Assert.Single(skills);
    Assert.Equal("release-notes", skill.Frontmatter.Name);
    Assert.Equal("Write release notes for a shipped change.", skill.Frontmatter.Description);
  }

  /// <summary>A SKILL.md directly at a configured directory's root is one skill: a
  ///     single-skill directory, the shape the harness's own scan loads last.</summary>
  [Fact]
  public async Task SkillFileAtTheDirectoryRoot_YieldsOneSkill()
  {
    WriteSkill(_root, "root-skill", "A skill at the directory root.", "BODY");

    Assert.Equal("root-skill", Assert.Single(await DiscoverAsync(_root)).Frontmatter.Name);
  }

  /// <summary>A malformed file is skipped and the remaining skills still load: discovery
  ///     never fails because one file is wrong.</summary>
  [Fact]
  public async Task SkillFileWithoutFrontmatter_IsSkippedAndTheRestStillLoad()
  {
    WriteSkill(Path.Combine(_root, "good-skill"), "good-skill", "A well-formed skill.", "BODY");
    WriteRaw(Path.Combine(_root, "no-frontmatter"), "just a body, no frontmatter");

    Assert.Equal("good-skill", Assert.Single(await DiscoverAsync(_root)).Frontmatter.Name);
  }

  /// <summary>A frontmatter block with no name is skipped, not an error.</summary>
  [Fact]
  public async Task SkillFileWithoutAName_IsSkipped()
  {
    WriteRaw(Path.Combine(_root, "nameless"),
        "---\ndescription: A skill with no name.\n---\n\nBODY");

    Assert.Empty(await DiscoverAsync(_root));
  }

  /// <summary>An empty description is skipped: the description is what the model matches
  ///     a task against, so a skill without one cannot be advertised.</summary>
  [Fact]
  public async Task SkillFileWithAnEmptyDescription_IsSkipped()
  {
    WriteRaw(Path.Combine(_root, "empty-description"),
        "---\nname: empty-description\ndescription:\n---\n\nBODY");

    Assert.Empty(await DiscoverAsync(_root));
  }

  /// <summary>A directory that does not exist yields zero skills and no error.</summary>
  [Fact]
  public async Task DirectoryThatDoesNotExist_YieldsNoSkillsAndNoError() =>
      Assert.Empty(await DiscoverAsync(Path.Combine(_root, "not-here")));

  /// <summary>Hidden folders are working data, not skills: a leading '.' is skipped.
  ///     </summary>
  [Fact]
  public async Task HiddenFolder_IsSkipped()
  {
    WriteSkill(Path.Combine(_root, "visible-skill"), "visible-skill", "An ordinary skill.", "BODY");
    WriteSkill(Path.Combine(_root, ".hidden"), ".hidden", "A hidden folder's skill.", "BODY");

    Assert.Equal("visible-skill", Assert.Single(await DiscoverAsync(_root)).Frontmatter.Name);
  }

  /// <summary>Two configured directories each holding a skill: both are discovered, in
  ///     configured order, so the first directory's copy is the one a duplicate resolves to.
  ///     </summary>
  [Fact]
  public async Task TwoDirectories_YieldBothSkillsInConfiguredOrder()
  {
    string first = Path.Combine(_root, "first");
    string second = Path.Combine(_root, "second");
    WriteSkill(Path.Combine(first, "shared"), "shared", "The first directory's copy.", "BODY");
    WriteSkill(Path.Combine(second, "other"), "other", "The second directory's copy.", "BODY");

    IList<AgentSkill> skills = await DiscoverAsync(first, second);

    Assert.Equal(["shared", "other"], skills.Select(skill => skill.Frontmatter.Name));
  }

  /// <summary>A skill's body is what load_skill returns, so the content the source
  ///     reports must carry the file's body.</summary>
  [Fact]
  public async Task SkillContent_CarriesTheFilesBody()
  {
    WriteSkill(Path.Combine(_root, "body-check"), "body-check",
        "A skill whose body is asserted.", "THE-BODY-TEXT");

    AgentSkill skill = Assert.Single(await DiscoverAsync(_root));
    string content = await skill.GetContentAsync(TestContext.Current.CancellationToken);

    Assert.Contains("THE-BODY-TEXT", content, StringComparison.Ordinal);
  }

  private static async Task<IList<AgentSkill>> DiscoverAsync(params string[] directories)
  {
    using MafSkillSource source = new(directories);
    return await source.GetSkillsAsync(new AgentSkillsSourceContext(new StubAgent(), null),
        TestContext.Current.CancellationToken).ConfigureAwait(false);
  }

  private static void WriteSkill(string folder, string name, string description, string body)
  {
    _ = Directory.CreateDirectory(folder);
    WriteRaw(folder, $"---\nname: {name}\ndescription: {description}\n---\n\n{body}\n");
  }

  private static void WriteRaw(string folder, string text)
  {
    _ = Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, SkillFileName), text);
  }

  /// <summary>The source context needs an agent; discovery never reads it.</summary>
  private sealed class StubAgent : AIAgent
  {
    protected override ValueTask<AgentSession> CreateSessionCoreAsync(
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override ValueTask<System.Text.Json.JsonElement> SerializeSessionCoreAsync(
        AgentSession session, System.Text.Json.JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(
        System.Text.Json.JsonElement serializedState,
        System.Text.Json.JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages,
        AgentSession? session = null, AgentRunOptions? options = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages, AgentSession? session = null,
        AgentRunOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
  }
}
