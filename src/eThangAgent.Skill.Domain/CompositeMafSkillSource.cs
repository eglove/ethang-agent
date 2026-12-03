using Microsoft.Agents.AI;

namespace eThangAgent.SkillDomain;

/// <summary>Several skill sources as one, as the ADVERTISING surface sees them: the sources are
///     read in the order given, a name is advertised once so the first source holding it wins,
///     and a manual skill is never advertised because <c>disable-model-invocation</c> marks one
///     the host selects - listing it would invite the model to invoke what only the user may.
///     </summary>
public sealed class CompositeMafSkillSource : AgentSkillsSource
{
  private readonly IReadOnlyList<AgentSkillsSource> _sources;

  /// <summary>Reads <paramref name="sources" /> in the order given.</summary>
  /// <param name="sources">The sources, highest precedence first.</param>
  public CompositeMafSkillSource(params AgentSkillsSource[] sources)
  {
    ArgumentNullException.ThrowIfNull(sources);
    _sources = sources;
  }

  /// <summary>Every skill the sources hold, deduplicated by name in source order.</summary>
  /// <param name="context">The requesting agent and session.</param>
  /// <param name="cancellationToken">Cancellation.</param>
  public override async Task<IList<AgentSkill>> GetSkillsAsync(AgentSkillsSourceContext context,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(context);
    List<AgentSkill> skills = [];
    HashSet<string> seen = [with(StringComparer.Ordinal)];
    foreach (AgentSkillsSource source in _sources)
    {
      cancellationToken.ThrowIfCancellationRequested();
      IList<AgentSkill> fromSource =
          await source.GetSkillsAsync(context, cancellationToken).ConfigureAwait(false);
      skills.AddRange(fromSource
          .Where(skill => skill is not MafSkillSource.SkillFile { Manual: true })
          .Where(skill => seen.Add(skill.Frontmatter.Name)));
    }

    return skills;
  }
}
