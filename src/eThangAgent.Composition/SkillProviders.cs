using eThangAgent.AgentDomain;
using eThangAgent.SkillDomain;
using Microsoft.Agents.AI;

namespace eThangAgent.Composition;

/// <summary>The agent runtime's skill surface for one session: the configured skill
///     directories, advertised in the system prompt and read with skill_view.
///     <para>THE PROVIDER ADVERTISES, IT ADDS NO TOOLS. Skill names and descriptions reach the
///     system prompt from this provider and nowhere else, so a skill is listed once; the
///     runtime's load_skill, read_skill_resource and run_skill_script are dropped from its
///     contribution, so the model's tool list carries the harness's own tools and nothing
///     else. The instruction text the provider advertises names skill_view inside exec as the
///     one route to a skill's body.</para>
///     <para>THE CATALOG SERVES. skill_list and skill_view read <see cref="ISkillCatalog" />,
///     which reads the same directories through <see cref="MafSkillSource" />.</para></summary>
public static class SkillProviders
{
  /// <summary>The skills block the provider advertises: the listing, then the one route to a
  ///     skill's body. <c>{skills}</c> is the runtime's placeholder for the generated list.
  ///     </summary>
  public const string InstructionPrompt =
      "You have access to skills containing domain-specific knowledge and capabilities.\n" +
      "Each skill provides specialized instructions, reference documents, and assets for specific tasks.\n\n" +
      "<available_skills>\n{skills}\n</available_skills>\n\n" +
      "When a task aligns with a skill's domain, read it before you act: inside exec, call\n" +
      "Tools.Invoke(\"skill_view\", new { timeoutSeconds = 60, name = \"<skill name>\" }).\n" +
      "The body says what to do; files that sit beside it are read with the read tool and run with Shell.\n" +
      "Only load what is needed, when it is needed.";

  /// <summary>Builds the provider for <paramref name="directories" />. The harness's own
  ///     built-in skills are always advertised beside the configured directories, because they
  ///     ship with the harness rather than with a workspace; a name is advertised once, and the
  ///     built-ins win, so a directory cannot shadow one.
  ///     </summary>
  /// <param name="directories">The configured skill directories, in precedence order.</param>
  public static AIContextProvider Create(IReadOnlyList<string> directories)
  {
    ArgumentNullException.ThrowIfNull(directories);
    // ownsSource: true transfers the source's lifetime to the provider, which disposes it.
#pragma warning disable CA2000 // The instructions-only provider owns the runtime provider it wraps.
    AgentSkillsProvider runtime = new(
        new CompositeMafSkillSource(new EmbeddedSkillSource(), new MafSkillSource(directories)),
        new AgentSkillsProviderOptions { SkillsInstructionPrompt = InstructionPrompt },
        loggerFactory: null,
        ownsSource: true);
#pragma warning restore CA2000
    return new InstructionsOnlyProvider(runtime);
  }
}
