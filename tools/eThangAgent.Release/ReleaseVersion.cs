using System.Globalization;

namespace eThangAgent.Release;

/// <summary>A release version: three non-negative integers joined by dots.</summary>
internal readonly record struct ReleaseVersion(int Major, int Minor, int Patch)
{
  /// <summary>The version text a tag carries after its leading "v".</summary>
  public string Text => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

  /// <summary>Parses "X.Y.Z" with three all-digit parts; anything else is refused.</summary>
  public static bool TryParse(string text, out ReleaseVersion version)
  {
    version = default;
    string[] parts = text.Split('.');
    if (parts.Length != 3
        || !TryPart(parts[0], out int major)
        || !TryPart(parts[1], out int minor)
        || !TryPart(parts[2], out int patch))
    {
      return false;
    }

    version = new ReleaseVersion(major, minor, patch);
    return true;
  }

  /// <summary>The version a release at the given level produces, or null when the level releases nothing.</summary>
  public ReleaseVersion? Bumped(BumpLevel level) => level switch
  {
    BumpLevel.Major => new ReleaseVersion(Major + 1, 0, 0),
    BumpLevel.Minor => new ReleaseVersion(Major, Minor + 1, 0),
    BumpLevel.Patch => new ReleaseVersion(Major, Minor, Patch + 1),
    BumpLevel.None => null,
    _ => null,
  };

  /// <summary>The version text a tag carries after its leading "v".</summary>
  public override string ToString() => Text;

  private static bool TryPart(string part, out int value)
  {
    value = 0;
    return part.Length > 0
        && !part.Any(character => character is < '0' or > '9')
        && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
  }
}
