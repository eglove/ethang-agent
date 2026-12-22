using eThangAgent.ToolDomain.Verification;

namespace eThangAgent.ToolDomain;

/// <summary>Matches a prediction's falsifying check - the exact command the prediction named -
///     against the commands the session actually ran. The rule is "the command was run", not
///     "it exited 0": a refuted prediction is often refuted by a command that failed, and that
///     exit code is part of the observation.
///     <para>THE MATCH IS A BOUNDARY-CHECKED SUBSTRING over the command line as the session
///     recorded it - the executable followed by each argument, space-separated. A prediction's
///     text may carry prose around the command ("run dotnet test and watch it fail"), so the
///     recorded command only has to appear in the check as a whole word sequence; a command that
///     is a substring of a longer word does not count.</para></summary>
internal static class FalsifyingCheck
{
  /// <summary>How many distinct commands the refusal message names before it counts the rest.
  ///     A session may have run dozens; the newest few are the ones the model is most likely to
  ///     have meant.</summary>
  internal const int ListCap = 5;

  /// <summary>True when any recorded run's command line appears in <paramref name="falsifiedBy"/>
  ///     on word boundaries. An empty check or an empty run list matches nothing.</summary>
  /// <param name="falsifiedBy">The prediction's falsifying check, verbatim.</param>
  /// <param name="runs">The commands the session ran, in append order.</param>
  internal static bool WasRun(string? falsifiedBy, IReadOnlyList<ShellExecutionRecord> runs)
  {
    ArgumentNullException.ThrowIfNull(runs);
    if (string.IsNullOrWhiteSpace(falsifiedBy) || runs.Count == 0)
    {
      return false;
    }

    string named = falsifiedBy.Trim();
    return runs.Any(run => Appears(named, string.Join(' ', run.Tokens)));
  }

  /// <summary>Renders the commands the session ran, newest first, for the refusal message so the
  ///     model can copy the exact spelling. At most <see cref="ListCap"/> are named; the rest
  ///     are counted.</summary>
  /// <param name="runs">The commands the session ran, in append order.</param>
  internal static string Describe(IReadOnlyList<ShellExecutionRecord> runs)
  {
    ArgumentNullException.ThrowIfNull(runs);
    if (runs.Count == 0)
    {
      return "No command has been run in this session.";
    }

    List<string> distinct = [];
    foreach (ShellExecutionRecord run in runs)
    {
      string line = string.Join(' ', run.Tokens);
      if (!distinct.Contains(line, StringComparer.Ordinal))
      {
        distinct.Add(line);
      }
    }

    List<string> named = [.. distinct.AsEnumerable().Reverse().Take(ListCap).Select(line => $"\"{line}\"")];
    int more = distinct.Count - named.Count;
    return "Commands this session ran: " + string.Join(", ", named)
        + (more > 0 ? $" (and {more} more)" : string.Empty) + ".";
  }

  /// <summary>True when <paramref name="command"/> appears in <paramref name="text"/> with a
  ///     non-alphanumeric character (or the string edge) on both sides.</summary>
  private static bool Appears(string text, string command)
  {
    if (command.Length == 0)
    {
      return false;
    }

    int at = text.IndexOf(command, StringComparison.Ordinal);
    while (at >= 0)
    {
      bool startOk = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
      int end = at + command.Length;
      bool endOk = end == text.Length || !char.IsLetterOrDigit(text[end]);
      if (startOk && endOk)
      {
        return true;
      }

      at = text.IndexOf(command, at + 1, StringComparison.Ordinal);
    }

    return false;
  }
}
