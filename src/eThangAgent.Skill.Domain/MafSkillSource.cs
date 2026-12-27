using Microsoft.Agents.AI;

namespace eThangAgent.SkillDomain;

/// <summary>The harness's skill directories as an agent skill source: every SKILL.md a
///     configured directory holds, reported as the runtime's own skill type.
///     <para>DISCOVERY IS THE HARNESS'S, NOT THE RUNTIME'S. Each configured directory is
///     scanned the way the catalog has always scanned it - every immediate subdirectory
///     holding a case-sensitive SKILL.md is one skill, a SKILL.md at the directory root is
///     one more, and a folder whose name starts with '.' is working data rather than a
///     skill. The runtime's own file source searches two levels deep, follows hidden
///     folders and requires a skill's name to match its folder, none of which is this
///     harness's contract.</para>
///     <para>A FILE THE RUNTIME CANNOT ACCEPT IS SKIPPED, not fatal: no frontmatter, no
///     name, an empty description, or a name outside the specification leaves the other
///     skills loading.</para>
///     <para>ORDER IS CONFIGURED ORDER, then alphabetical within a directory, and A NAME IS
///     ADVERTISED ONCE: the first configured directory's copy wins, because the runtime's
///     custom-source provider applies no deduplication of its own and a duplicated name would
///     otherwise be listed twice and resolve to whichever copy came first.</para></summary>
public sealed class MafSkillSource : AgentSkillsSource
{
  private const string SkillFileName = "SKILL.md";

  private readonly IReadOnlyList<string> _directories;

  /// <summary>Reads skills from <paramref name="directories" /> in the order given. A
  ///     directory that does not exist contributes nothing and is not an error.</summary>
  /// <param name="directories">The skill directories to scan.</param>
  public MafSkillSource(IReadOnlyList<string> directories)
  {
    ArgumentNullException.ThrowIfNull(directories);
    _directories = directories;
  }

  /// <summary>Every skill the configured directories hold. The context is not consulted:
  ///     a skill directory is a property of the session, not of the agent asking.</summary>
  /// <param name="context">The requesting agent and session.</param>
  /// <param name="cancellationToken">Cancellation.</param>
  public override Task<IList<AgentSkill>> GetSkillsAsync(AgentSkillsSourceContext context,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(context);
    List<AgentSkill> skills = [];
    HashSet<string> seen = [with(StringComparer.Ordinal)];

    foreach (string directory in _directories)
    {
      cancellationToken.ThrowIfCancellationRequested();
      AddDirectorySkills(directory, skills, seen);
    }

    return Task.FromResult<IList<AgentSkill>>(skills);
  }

  /// <summary>One configured directory's skills: its visible subdirectories in name order,
  ///     then a SKILL.md at its own root.</summary>
  private static void AddDirectorySkills(string directory, List<AgentSkill> skills,
      HashSet<string> seen)
  {
    if (!Directory.Exists(directory))
    {
      return;
    }

    foreach (string folder in VisibleSubdirectories(directory))
    {
      AddSkillFile(folder, skills, seen);
    }

    AddSkillFile(directory, skills, seen);
  }

  /// <summary>Adds the skill a folder holds, when it holds one the runtime accepts.
  ///     </summary>
  private static void AddSkillFile(string folder, List<AgentSkill> skills,
      HashSet<string> seen)
  {
    if (!HoldsSkillFile(folder))
    {
      return;
    }

    string path = Path.Combine(folder, SkillFileName);
    string content;
    try
    {
      content = File.ReadAllText(path);
    }
    catch (IOException)
    {
      return;
    }
    catch (UnauthorizedAccessException)
    {
      return;
    }

    if (ToSkill(content, folder) is { } skill && seen.Add(skill.Frontmatter.Name))
    {
      skills.Add(skill);
    }
  }

  /// <summary>The skill one file describes, or null when the runtime would refuse it. The
  ///     frontmatter is read by the harness's own parser, so a file the catalog accepts is a
  ///     file the runtime advertises, and the specification's own validators decide the rest.
  ///     </summary>
  private static SkillFile? ToSkill(string content, string folder)
  {
    return SkillMarkdown.Parse(content) is { IsSuccess: true, Value: { } parsed }
        && Accepts(parsed.Name, parsed.Description)
            ? new SkillFile(parsed.Name, parsed.Description, content, folder, parsed.Manual)
            : null;
  }

  /// <summary>Whether the specification accepts this name and description, which is the same
  ///     rule the runtime applies to a file skill it discovers itself.</summary>
  private static bool Accepts(string name, string description) =>
      AgentSkillFrontmatter.ValidateName(name, out _)
      && AgentSkillFrontmatter.ValidateDescription(description, out _);

  private static IEnumerable<string> VisibleSubdirectories(string directory) =>
      Directory.EnumerateDirectories(directory)
          .Where(folder => !Path.GetFileName(folder).StartsWith('.', StringComparison.Ordinal))
          .OrderBy(folder => folder, StringComparer.Ordinal);

  /// <summary>File-name matching is case-sensitive (the agentskills.io convention): a
  ///     Windows existence probe would match any casing, so the folder is enumerated and
  ///     the names compared ordinally.</summary>
  private static bool HoldsSkillFile(string folder) =>
      Directory.EnumerateFiles(folder).Any(path => Path.GetFileName(path) == SkillFileName);

  /// <summary>One skill file as the runtime's skill: the file's own name and description,
  ///     and its whole text as the skill body skill_view returns. The runtime's file-skill type
  ///     cannot be constructed from outside its assembly, so the shape is stated here.
  ///     </summary>
  internal sealed class SkillFile(string name, string description, string content, string path,
      bool manual = false)
      : AgentSkill
  {
    /// <summary>The directory this skill was read from.</summary>
    public string Path { get; } = path;

    /// <summary>True when the skill is host-selected, so it is never advertised.</summary>
    public bool Manual { get; } = manual;

    public override AgentSkillFrontmatter Frontmatter { get; } =
        new(name, description, compatibility: null);

    /// <summary>The SKILL.md text byte-for-byte, which is what a file skill returns.
    ///     </summary>
    public override ValueTask<string> GetContentAsync(
        CancellationToken cancellationToken = default) => new(content);
  }
}
