namespace eThangAgent.ToolDomain;

/// <summary>The experiment ledger slugs THIS session has written to.
///     <para>SESSION SCOPE, NOT WORKSPACE SCOPE: the experiment gate reports only the ledgers the
///     session itself touched, so an abandoned ledger from another workflow never nags a session
///     that had nothing to do with it. A resumed session starts with an empty set - the gate
///     stays silent until the session records something, a deliberate false-negative rather than
///     a false-positive.</para></summary>
public interface ISessionExperimentSlugs
{
  /// <summary>Records that this session wrote to the ledger for <paramref name="slug"/>.</summary>
  /// <param name="slug">The plan slug whose ledger was written.</param>
  void Touch(string slug);

  /// <summary>The slugs this session has written to, in first-touched order. A copy: a caller
  ///     cannot corrupt the set.</summary>
  IReadOnlyList<string> Slugs();
}

/// <summary>In-memory per-session set of touched ledger slugs, one per session container. A
///     lock guards the list; <see cref="Slugs"/> hands out a copy so callers cannot corrupt the
///     history.</summary>
public sealed class SessionExperimentSlugs : ISessionExperimentSlugs
{
  private readonly Lock _gate = new();

  private readonly List<string> _slugs = [];

  /// <inheritdoc />
  public void Touch(string slug)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(slug);
    lock (_gate)
    {
      if (!_slugs.Contains(slug, StringComparer.Ordinal))
      {
        _slugs.Add(slug);
      }
    }
  }

  /// <inheritdoc />
  public IReadOnlyList<string> Slugs()
  {
    lock (_gate)
    {
      return [.. _slugs];
    }
  }
}
