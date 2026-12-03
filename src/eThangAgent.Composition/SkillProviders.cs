using eThangAgent.SkillDomain;
using Microsoft.Agents.AI;

namespace eThangAgent.Composition;

/// <summary>The agent runtime's skill surface for one session: the configured skill
///     directories, advertised in the system prompt and loadable by name.
///     <para>APPROVAL IS DISABLED FOR ALL THREE TOOLS. The runtime gates load_skill,
///     read_skill_resource and run_skill_script behind an approval prompt by default, and
///     with no approval surface wired a gated call returns EMPTY text with no error - a
///     model that loaded a skill would read nothing and answer nothing. The harness has no
///     approval UI for skills, so the gate is opened here rather than left to fail silently.
///     </para>
///     <para>THE PROVIDER ADVERTISES, THE CATALOG SERVES. Skill names and descriptions reach
///     the system prompt from this provider and nowhere else, so a skill is listed once; the
///     skill_list and skill_view tools read <see cref="ISkillCatalog" />, which reads the same
///     directories through <see cref="MafSkillSource" />.</para></summary>
public static class SkillProviders
{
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
#pragma warning disable CA2000 // The provider owns the source it is constructed with.
    return new AgentSkillsProvider(
        new CompositeMafSkillSource(new EmbeddedSkillSource(), new MafSkillSource(directories)),
        new AgentSkillsProviderOptions
        {
          DisableLoadSkillApproval = true,
          DisableReadSkillResourceApproval = true,
          DisableRunSkillScriptApproval = true,
        },
        loggerFactory: null,
        ownsSource: true);
#pragma warning restore CA2000
  }
}
