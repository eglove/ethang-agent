using CsCheck;

namespace eThangAgent.Release.Tests;

/// <summary>The version a release computes from the last tag and the levels of the pull
///     requests merged since it.</summary>
public sealed class NextVersionTests
{
  [Theory]
  [InlineData("0.9.3", "patch", "0.9.4")]
  [InlineData("0.9.3", "minor", "0.10.0")]
  [InlineData("0.9.3", "major", "1.0.0")]
  [InlineData("0.0.0", "patch", "0.0.1")]
  [InlineData("1.2.3", "minor", "1.3.0")]
  [InlineData("1.2.3", "major", "2.0.0")]
  public void Next_OneLevel_RaisesTheVersionThatLevelNames(string current, string levelName, string expected)
  {
    Assert.True(ReleaseVersion.TryParse(current, out ReleaseVersion version));
    Assert.True(BumpLevels.TryParse(levelName, out BumpLevel level));
    Assert.Equal(expected, NextVersionCommand.Next(version, [level])?.Text);
  }

  [Fact]
  public void Next_NoLevelReleases_ReleasesNothing()
  {
    Assert.True(ReleaseVersion.TryParse("0.9.3", out ReleaseVersion version));
    Assert.Null(NextVersionCommand.Next(version, [BumpLevel.None]));
    Assert.Null(NextVersionCommand.Next(version, []));
  }

  [Fact]
  public void Next_SeveralLevels_TheHighestWins()
  {
    Assert.True(ReleaseVersion.TryParse("0.9.3", out ReleaseVersion version));
    Assert.Equal("0.10.0", NextVersionCommand.Next(version, [BumpLevel.Patch, BumpLevel.Minor])?.Text);
    Assert.Equal("1.0.0", NextVersionCommand.Next(version, [BumpLevel.Minor, BumpLevel.Major, BumpLevel.Patch])?.Text);
    Assert.Equal("0.9.4", NextVersionCommand.Next(version, [BumpLevel.None, BumpLevel.Patch])?.Text);
  }

  [Theory]
  [InlineData("")]
  [InlineData("1")]
  [InlineData("1.2")]
  [InlineData("1.2.3.4")]
  [InlineData("1.2.x")]
  [InlineData("1..2")]
  [InlineData("-1.2.3")]
  [InlineData("1.2.3-dev")]
  [InlineData(" 1.2.3")]
  [InlineData("v1.2.3")]
  public void TryParse_AnythingButThreeNumbers_IsRefused(string text)
      => Assert.False(ReleaseVersion.TryParse(text, out _));

  [Theory]
  [InlineData("none", "None")]
  [InlineData("patch", "Patch")]
  [InlineData("minor", "Minor")]
  [InlineData("major", "Major")]
  public void TryParse_ALevelName_ReadsThatLevel(string text, string expected)
  {
    Assert.True(BumpLevels.TryParse(text, out BumpLevel level));
    Assert.Equal(expected, level.ToString());
  }

  [Theory]
  [InlineData("")]
  [InlineData("Major")]
  [InlineData("patch ")]
  [InlineData("feat")]
  [InlineData("2")]
  public void TryParse_AnythingButALevelName_IsRefused(string text)
      => Assert.False(BumpLevels.TryParse(text, out _));

  /// <summary>Over any version and any level, a level that releases raises exactly the part it
  ///     names and zeroes the parts below it; none releases nothing.</summary>
  [Fact]
  [Trait("Category", "Property")]
  public void Next_AnyVersionAndLevel_RaisesThatPartAndZeroesTheRest()
  {
    (from major in Gen.Int[0, 1000]
     from minor in Gen.Int[0, 1000]
     from patch in Gen.Int[0, 1000]
     from levelIndex in Gen.Int[0, 3]
     select new { major, minor, patch, levelIndex }).Sample(sample =>
    {
      ReleaseVersion current = new(sample.major, sample.minor, sample.patch);
      BumpLevel level = (BumpLevel)sample.levelIndex;
      ReleaseVersion? next = NextVersionCommand.Next(current, [level]);
      if (level == BumpLevel.None)
      {
        Assert.Null(next);
        return;
      }

      ReleaseVersion raised = Assert.NotNull(next);
      Assert.True(Compare(raised, current) > 0, $"{raised} is not above {current}");
      ReleaseVersion expected = level switch
      {
        BumpLevel.Major => new ReleaseVersion(current.Major + 1, 0, 0),
        BumpLevel.Minor => new ReleaseVersion(current.Major, current.Minor + 1, 0),
        BumpLevel.Patch => new ReleaseVersion(current.Major, current.Minor, current.Patch + 1),
        BumpLevel.None => throw new InvalidOperationException("none releases nothing"),
        _ => throw new InvalidOperationException("unknown level"),
      };
      Assert.Equal(expected, raised);
    });
  }

  /// <summary>Over any three numbers, the text a tag carries parses back to the same version.</summary>
  [Fact]
  [Trait("Category", "Property")]
  public void TryParse_AnyVersionText_RoundTrips()
  {
    (from major in Gen.Int[0, 100000]
     from minor in Gen.Int[0, 100000]
     from patch in Gen.Int[0, 100000]
     select new ReleaseVersion(major, minor, patch)).Sample(version =>
    {
      Assert.True(ReleaseVersion.TryParse(version.Text, out ReleaseVersion parsed));
      Assert.Equal(version, parsed);
      Assert.Equal(version.Text, parsed.ToString());
    });
  }

  [Fact]
  public void Run_ALevel_PrintsTheNextVersion()
  {
    (int exit, string printed, string refused) = Run("next-version", "--current", "0.9.3", "--bump", "minor");

    Assert.Equal(0, exit);
    Assert.Equal("0.10.0", printed.Trim());
    Assert.Equal(string.Empty, refused);
  }

  [Fact]
  public void Run_NoLevelReleases_PrintsNothing()
  {
    (int exit, string printed, string refused) = Run("next-version", "--current", "0.9.3", "--bump", "none");

    Assert.Equal(0, exit);
    Assert.Equal(string.Empty, printed);
    Assert.Equal(string.Empty, refused);
  }

  [Fact]
  public void Run_NoBump_PrintsTheUsage()
  {
    (int exit, _, string refused) = Run("next-version", "--current", "0.9.3");

    Assert.Equal(2, exit);
    Assert.Contains("usage: eThangAgent.Release next-version", refused, StringComparison.Ordinal);
  }

  [Fact]
  public void Run_AnUnknownLevel_PrintsTheUsage()
  {
    (int exit, _, string refused) = Run("next-version", "--current", "0.9.3", "--bump", "feat");

    Assert.Equal(2, exit);
    Assert.Contains("usage: eThangAgent.Release next-version", refused, StringComparison.Ordinal);
  }

  [Fact]
  public void Run_AnUnparsableCurrentVersion_Refuses()
  {
    (int exit, _, string refused) = Run("next-version", "--current", "v0.9.3", "--bump", "patch");

    Assert.Equal(1, exit);
    Assert.Contains("is not three dot-separated numbers", refused, StringComparison.Ordinal);
  }

  private static (int Exit, string Output, string Error) Run(params string[] args)
  {
    using StringWriter output = new();
    using StringWriter error = new();
    int exit = Program.Run(args, output, error);
    return (exit, output.ToString(), error.ToString());
  }

  private static int Compare(ReleaseVersion left, ReleaseVersion right)
  {
    int major = left.Major.CompareTo(right.Major);
    if (major != 0)
    {
      return major;
    }

    int minor = left.Minor.CompareTo(right.Minor);
    return minor != 0 ? minor : left.Patch.CompareTo(right.Patch);
  }
}
