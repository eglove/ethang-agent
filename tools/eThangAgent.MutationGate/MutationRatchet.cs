using System.Globalization;

namespace eThangAgent.MutationGate;

/// <summary>Applies one run's measured mutation scores to the checked-in baseline. A project's
///     baseline rises to the lower of this run's whole number and the previous run's, and only
///     when that number is above the baseline: a score one run reached alone never raises the
///     gate.</summary>
internal static class MutationRatchet
{
  /// <summary>Applies the measurements in <paramref name="measured" /> against
  ///     <paramref name="previous" />, mutating <paramref name="baseline" /> in place. Returns
  ///     false and leaves the baseline untouched when any measurement is not a percentage or
  ///     names a project the baseline does not carry.</summary>
  public static bool TryApply(
      Dictionary<string, int> baseline,
      IReadOnlyDictionary<string, double> measured,
      IReadOnlyDictionary<string, double> previous,
      out IReadOnlyList<string> changes,
      out string error)
  {
    List<string> raised = [];
    changes = raised;
    error = string.Empty;
    if (!Validate(baseline, measured, previous, out error))
    {
      return false;
    }

    foreach (KeyValuePair<string, double> entry in measured.OrderBy(pair => pair.Key, StringComparer.Ordinal))
    {
      if (!previous.TryGetValue(entry.Key, out double earlier))
      {
        continue;
      }

      int confirmed = Math.Min(WholeNumber(earlier), WholeNumber(entry.Value));
      int current = baseline[entry.Key];
      if (confirmed > current)
      {
        baseline[entry.Key] = confirmed;
        raised.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"{entry.Key} {current} -> {confirmed}"));
      }
    }

    return true;
  }

  private static bool Validate(
      Dictionary<string, int> baseline,
      IReadOnlyDictionary<string, double> measured,
      IReadOnlyDictionary<string, double> previous,
      out string error)
  {
    error = string.Empty;
    foreach (KeyValuePair<string, double> entry in measured.OrderBy(pair => pair.Key, StringComparer.Ordinal))
    {
      if (!IsPercentage(entry.Value))
      {
        error = string.Create(
            CultureInfo.InvariantCulture,
            $"mutation score for {entry.Key} is not a percentage: {entry.Value}");
        return false;
      }

      if (!baseline.ContainsKey(entry.Key))
      {
        error = $"mutation baseline: {entry.Key} is not in the baseline";
        return false;
      }

      if (previous.TryGetValue(entry.Key, out double earlier) && !IsPercentage(earlier))
      {
        error = string.Create(
            CultureInfo.InvariantCulture,
            $"previous mutation score for {entry.Key} is not a percentage: {earlier}");
        return false;
      }
    }

    return true;
  }

  private static bool IsPercentage(double score) => !double.IsNaN(score) && score >= 0 && score <= 100;

  private static int WholeNumber(double score) => (int)Math.Floor(score);
}
