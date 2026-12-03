using eThangAgent.SharedKernel;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace eThangAgent.SkillDomain;

/// <summary>The skill catalog's file-skill seam over <see cref="MafSkillSource" />: one
///     directory's skills as the catalog's own definitions, so the catalog and the agent
///     runtime read the same discovery and a skill cannot be advertised by one and unknown
///     to the other.
///     <para>THE FRONTMATTER IS READ ONCE, HERE. The source has already accepted the file,
///     so a failure to parse it at this point is a file that changed between the two reads
///     and is reported as a diagnostic rather than thrown.</para>
///     <para>DIAGNOSTICS ARE THE HARNESS'S OWN: a folder with no SKILL.md and a file the
///     source skipped are facts about the directories the user configured, and the skill
///     list reports them.</para></summary>
public sealed class MafSkillCatalogSource : ISkillDirectorySource
{
  /// <summary>Loads one configured directory's skills. A directory that does not exist
  ///     fails with <c>DirectoryNotFound</c>, matching the catalog's long-standing contract
  ///     for a configured path that is gone.</summary>
  /// <param name="directoryPath">The configured skill directory.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<SkillDirectoryLoad>> ListAsync(string directoryPath,
      CancellationToken ct = default)
  {
    if (!Directory.Exists(directoryPath))
    {
      return Result.Failure<SkillDirectoryLoad>(new DomainError("DirectoryNotFound",
          $"Skill directory does not exist: {directoryPath}"));
    }

    using MafSkillSource source = new([directoryPath]);
    IList<AgentSkill> skills = await source
        .GetSkillsAsync(new AgentSkillsSourceContext(NoAgent.Instance, null), ct)
        .ConfigureAwait(false);

    List<SkillDefinition> definitions = [];
    List<string> diagnostics = [];
    foreach (AgentSkill skill in skills)
    {
      string folder = FolderOf(skill);
      Result<ParsedSkill> parsed = SkillMarkdown.Parse(await skill
          .GetContentAsync(ct).ConfigureAwait(false));
      if (!parsed.IsSuccess)
      {
        diagnostics.Add($"invalid skill file {folder}: {parsed.Error.Message}");
        continue;
      }

      definitions.Add(new SkillDefinition(parsed.Value.Name, parsed.Value.Description,
          parsed.Value.Body, parsed.Value.Version ?? 1, SkillSource.File, parsed.Value.Manual,
          Origin: folder));
      diagnostics.AddRange(parsed.Value.Warnings.Select(warning => $"{parsed.Value.Name}: {warning}"));
    }

    return Result.Success(new SkillDirectoryLoad(definitions, [.. diagnostics]));
  }

  /// <summary>The folder a discovered skill lives in, or the directory itself when the
  ///     skill's file sits at its root.</summary>
  private static string FolderOf(AgentSkill skill) =>
      skill is MafSkillSource.SkillFile file ? file.Path : string.Empty;

  /// <summary>The source context requires an agent; discovery reads none of it.</summary>
  private sealed class NoAgent : AIAgent
  {
    public static NoAgent Instance { get; } = new();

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
