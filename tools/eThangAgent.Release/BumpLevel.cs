namespace eThangAgent.Release;

/// <summary>How much a release raises the version, ordered from no release to a breaking change.</summary>
internal enum BumpLevel
{
  /// <summary>The merged change ships in no release of its own.</summary>
  None = 0,

  /// <summary>The merged change raises the patch number.</summary>
  Patch = 1,

  /// <summary>The merged change raises the minor number and zeroes the patch.</summary>
  Minor = 2,

  /// <summary>The merged change raises the major number and zeroes the rest.</summary>
  Major = 3,
}

/// <summary>Parses the level names a <c>release:</c> pull request label carries.</summary>
internal static class BumpLevels
{
  /// <summary>Parses "none", "major", "minor" or "patch"; anything else is refused.</summary>
  public static bool TryParse(string text, out BumpLevel level)
  {
    switch (text)
    {
      case "none":
        level = BumpLevel.None;
        return true;
      case "patch":
        level = BumpLevel.Patch;
        return true;
      case "minor":
        level = BumpLevel.Minor;
        return true;
      case "major":
        level = BumpLevel.Major;
        return true;
      default:
        level = BumpLevel.None;
        return false;
    }
  }
}
