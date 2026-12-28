using System.Globalization;

namespace eThangAgent.Release;

/// <summary>Turns the release levels of the pull requests merged since the last tag into the
///     version the next tag carries.</summary>
internal static class NextVersionCommand
{
  private const string Usage =
      "usage: eThangAgent.Release next-version --current <x.y.z> --bump <none|major|minor|patch> [--bump ...]";

  /// <summary>Prints the next version, or nothing when no level asks for a release. Returns 0
  ///     on a computed answer, 1 on an unparsable current version, 2 on a malformed command line.</summary>
  public static int Run(string[] args, TextWriter output, TextWriter error)
  {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);

    if (!TryParseOptions(args, out string current, out List<BumpLevel> levels))
    {
      error.WriteLine(Usage);
      return 2;
    }

    if (!ReleaseVersion.TryParse(current, out ReleaseVersion version))
    {
      error.WriteLine(string.Create(CultureInfo.InvariantCulture,
          $"current version '{current}' is not three dot-separated numbers"));
      return 1;
    }

    ReleaseVersion? next = Next(version, levels);
    if (next is null)
    {
      return 0;
    }

    output.WriteLine(next.Value.Text);
    return 0;
  }

  /// <summary>The next version for a set of levels: the highest level wins, and a set that
  ///     releases nothing releases nothing.</summary>
  public static ReleaseVersion? Next(ReleaseVersion current, IEnumerable<BumpLevel> levels)
      => current.Bumped(levels.DefaultIfEmpty(BumpLevel.None).Max());

  private static bool TryParseOptions(string[] args, out string current, out List<BumpLevel> levels)
  {
    current = string.Empty;
    levels = [];
    for (int index = 1; index < args.Length; index += 2)
    {
      if (index + 1 >= args.Length)
      {
        return false;
      }

      switch (args[index])
      {
        case "--current":
          current = args[index + 1];
          break;
        case "--bump":
          if (!BumpLevels.TryParse(args[index + 1], out BumpLevel level))
          {
            return false;
          }

          levels.Add(level);
          break;
        default:
          return false;
      }
    }

    return current.Length > 0 && levels.Count > 0;
  }
}
