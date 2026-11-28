using eThangAgent.SharedKernel;

namespace eThangAgent.SkillDomain;

/// <summary>The skill catalog seam: built-ins and the skills loaded from the
/// configured directories.</summary>
public interface ISkillCatalog
{
  Task<Result<IReadOnlyList<SkillDefinition>>> ListAsync(CancellationToken ct = default);
  Task<Result<SkillDefinition>> GetAsync(string name, CancellationToken ct = default);

  /// <summary>Resolves one skill by name from its source as that source stands now,
  ///     bypassing any memoized load. A catalog whose source cannot change while the
  ///     process runs answers exactly as <see cref="GetAsync" /> does.</summary>
  Task<Result<SkillDefinition>> GetFreshAsync(string name, CancellationToken ct = default) =>
      GetAsync(name, ct);
}
