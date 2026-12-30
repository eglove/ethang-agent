namespace eThangAgent.TestSupport;

/// <summary>The test categories a run leaves out, named by <see cref="Variable"/> as a
///     comma-separated list. The mutation job sets it to <c>Process</c>: the process tier
///     spawns real child hosts and language-server daemons, which the mutation job does not
///     build and which cannot run once per mutant.
///     <para>READ ONCE PER TEST PROCESS, like the ceiling, so every discovery decision in the
///     run agrees on which categories are excluded.</para></summary>
public static class ExcludedTestCategories
{
  /// <summary>The environment variable naming the excluded categories.</summary>
  public const string Variable = "ETHANG_EXCLUDED_TEST_CATEGORIES";

  /// <summary>The categories this run excludes.</summary>
  public static IReadOnlySet<string> Value { get; } = Parse(Environment.GetEnvironmentVariable(Variable));

  /// <summary>True when the traits name a category this run excludes.</summary>
  public static bool Excludes(IReadOnlyDictionary<string, IReadOnlyCollection<string>> traits)
      => Excludes(traits, Value);

  /// <summary>True when the traits name a category in <paramref name="excluded"/>.</summary>
  public static bool Excludes(
      IReadOnlyDictionary<string, IReadOnlyCollection<string>> traits, IReadOnlySet<string> excluded)
  {
    ArgumentNullException.ThrowIfNull(traits);
    ArgumentNullException.ThrowIfNull(excluded);
    return excluded.Count > 0
        && traits.TryGetValue(CeilingTestFramework.CategoryTrait, out IReadOnlyCollection<string>? categories)
        && categories.Any(excluded.Contains);
  }

  /// <summary>Parses the variable's value: comma-separated category names, empty when unset.
  ///     An empty entry is a malformed value rather than a category to ignore.</summary>
  public static IReadOnlySet<string> Parse(string? configured)
  {
    HashSet<string> categories = [with(StringComparer.Ordinal)];
    if (string.IsNullOrWhiteSpace(configured))
    {
      return categories;
    }

    foreach (string raw in configured.Split(','))
    {
      string name = raw.Trim();
      if (name.Length == 0)
      {
        throw new InvalidOperationException(
            Variable + " must be a comma-separated list of category names, not '" + configured + "'.");
      }

      _ = categories.Add(name);
    }

    return categories;
  }
}
