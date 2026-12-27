using eThangAgent.SharedKernel;
using Microsoft.Agents.AI;

namespace eThangAgent.SkillDomain;

/// <summary>The skills the assembly embeds, as the runtime's own skill type: every non-manual
///     built-in the catalog lists, carrying its body as the skill body skill_view returns.
///     <para>THE BUILT-INS ARE ALWAYS ADVERTISED, because they ship with the harness rather
///     than with a workspace: a session that configured no skill directory still has them, and
///     a model that never learned they exist cannot use the harness's own procedures.</para>
///     <para>A MANUAL BUILT-IN IS NOT ADVERTISED: it is host-selected, so listing it would
///     invite the model to invoke what only the user may.</para></summary>
public sealed class EmbeddedSkillSource : AgentSkillsSource
{
  /// <summary>Every non-manual built-in skill. A catalog that cannot be read contributes
  ///     nothing rather than failing the turn.</summary>
  /// <param name="context">The requesting agent and session; not consulted.</param>
  /// <param name="cancellationToken">Cancellation.</param>
  public override async Task<IList<AgentSkill>> GetSkillsAsync(AgentSkillsSourceContext context,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(context);
    Result<IReadOnlyList<SkillDefinition>> listed =
        await new EmbeddedSkillCatalog().ListAsync(cancellationToken).ConfigureAwait(false);
    return listed.IsSuccess
        ? [.. listed.Value
            .Select(skill => (AgentSkill)new MafSkillSource.SkillFile(
                skill.Name, skill.Description, skill.Body, path: string.Empty, skill.Manual))]
        : [];
  }
}
