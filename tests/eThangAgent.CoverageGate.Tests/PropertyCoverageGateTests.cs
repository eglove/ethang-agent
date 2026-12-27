using eThangAgent.TestSupport;

namespace eThangAgent.CoverageGate.Tests;

/// <summary>The whole-repo property coverage gate: one percentage over every production source
///     file the property run measured is ratcheted, and the required invariant surfaces must be
///     covered by the run.</summary>
public sealed class PropertyCoverageGateTests : IDisposable
{
  private readonly string _root = TestTempRoot.CreateDirectory("ethang-propertycov").FullName;

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, recursive: true);
    }
    catch (IOException)
    {
      // best-effort temp cleanup
    }
    catch (UnauthorizedAccessException)
    {
      // best-effort temp cleanup
    }

    GC.SuppressFinalize(this);
  }

  private static FileCoverage Coverage(int covered, int valid)
  {
    FileCoverage coverage = new();
    for (int i = 0; i < valid; i++)
    {
      coverage.Add(i < covered);
    }

    return coverage;
  }

  private static Dictionary<string, FileCoverage> Report(string file, int covered, int valid) =>
      new(StringComparer.Ordinal) { [file] = Coverage(covered, valid) };

  private static PropertyBaseline Baseline(double total, params string[] required) => new(total, required);

  [Fact]
  public void Regressions_TotalBelowBaseline_IsReported()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Report("src/A.cs", 40, 100), Baseline(80.0));
    string regression = Assert.Single(regressions);
    Assert.Contains("property coverage", regression, StringComparison.Ordinal);
  }

  [Fact]
  public void Regressions_TotalAtBaseline_Passes()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Report("src/A.cs", 80, 100), Baseline(80.0));
    Assert.Empty(regressions);
  }

  [Fact]
  public void Regressions_DropWithinLineTolerance_Passes()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Report("src/A.cs", 495, 1000), Baseline(50.0));
    Assert.Empty(regressions);
  }

  [Fact]
  public void Regressions_DropBeyondLineTolerance_IsReported()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Report("src/A.cs", 480, 1000), Baseline(50.0));
    string regression = Assert.Single(regressions);
    Assert.Contains("property coverage", regression, StringComparison.Ordinal);
  }

  [Fact]
  public void Regressions_RequiredSurfaceMissingFromReport_IsReported()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Report("src/Other.cs", 100, 100), Baseline(100.0, "src/Required.cs"));
    string regression = Assert.Single(regressions);
    Assert.Contains("src/Required.cs", regression, StringComparison.Ordinal);
  }

  [Fact]
  public void Ratchet_ImprovedTotal_RaisesBaseline()
  {
    PropertyBaseline raised = PropertyCoverageGate.Ratchet(
        Report("src/A.cs", 900, 1000), Baseline(80.0), out bool changed);
    Assert.True(changed);
    Assert.Equal(90.0, raised.Total);
  }

  [Fact]
  public void Ratchet_UnchangedTotal_LeavesBaselineAlone()
  {
    PropertyBaseline raised = PropertyCoverageGate.Ratchet(
        Report("src/A.cs", 80, 100), Baseline(80.0), out bool changed);
    Assert.False(changed);
    Assert.Equal(80.0, raised.Total);
  }

  [Fact]
  public void Ratchet_EveryFileCountsTowardTheOneTotal()
  {
    Dictionary<string, FileCoverage> coverage = new(StringComparer.Ordinal)
    {
      ["src/A.cs"] = Coverage(40, 100),
      ["src/B.cs"] = Coverage(0, 100),
    };
    PropertyBaseline raised = PropertyCoverageGate.Ratchet(coverage, Baseline(10.0), out bool changed);
    Assert.True(changed);
    Assert.Equal(20.0, raised.Total);
  }

  [Fact]
  public void Update_WritesMeasuredTotal_AndKeepsRequired()
  {
    PropertyBaseline updated = PropertyCoverageGate.Update(
        Report("src/New.cs", 40, 100), Baseline(80.0, "src/Required.cs"));
    Assert.Equal(40.0, updated.Total);
    Assert.Equal(["src/Required.cs"], updated.Required);
  }

  [Fact]
  public void NormalizeSourcePath_AbsoluteWindowsPath_ReturnsSrcRelative()
  {
    string? normalized = PropertyCoverageGate.NormalizeSourcePath(
        @"C:\repo\src\eThangAgent.Tool.Domain\WorkspacePathResolver.cs");
    Assert.Equal("src/eThangAgent.Tool.Domain/WorkspacePathResolver.cs", normalized);
  }

  [Fact]
  public void NormalizeSourcePath_PathOutsideSrc_ReturnsNull() =>
      Assert.Null(PropertyCoverageGate.NormalizeSourcePath(@"C:\repo\tests\A.cs"));

  [Fact]
  public void NormalizeSourcePath_GeneratedObjPath_ReturnsNull() =>
      Assert.Null(PropertyCoverageGate.NormalizeSourcePath(
          @"C:\repo\src\eThangAgent.Skill.Domain\obj\Release\RegexGenerator.g.cs"));

  [Fact]
  public void TryReadCoverage_CoberturaReport_AggregatesLinesPerFile()
  {
    string report = Path.Combine(_root, "coverage.xml");
    File.WriteAllText(report, """
        <?xml version="1.0" encoding="utf-8"?>
        <coverage>
          <packages>
            <package name="eThangAgent.Tool.Domain">
              <classes>
                <class name="WorkspacePathResolver" filename="C:\repo\src\eThangAgent.Tool.Domain\WorkspacePathResolver.cs">
                  <lines>
                    <line number="1" hits="1" />
                    <line number="2" hits="0" />
                  </lines>
                </class>
              </classes>
            </package>
            <package name="eThangAgent.Tool.Domain.Tests">
              <classes>
                <class name="Tests" filename="C:\repo\src\eThangAgent.Tool.Domain\Ignored.cs">
                  <lines>
                    <line number="1" hits="1" />
                  </lines>
                </class>
              </classes>
            </package>
          </packages>
        </coverage>
        """);
    Assert.True(PropertyCoverageGate.TryReadCoverage([report], out Dictionary<string, FileCoverage> coverage, out string error), error);
    Assert.True(coverage.TryGetValue("src/eThangAgent.Tool.Domain/WorkspacePathResolver.cs", out FileCoverage? measured));
    Assert.Equal(1, measured.Covered);
    Assert.Equal(2, measured.Valid);
    Assert.False(coverage.ContainsKey("src/eThangAgent.Tool.Domain/Ignored.cs"));
  }

  [Fact]
  public void TryReadBaseline_TotalAndRequired_AreRead()
  {
    string path = Path.Combine(_root, "baseline.json");
    // JSON002 fires only in the format/IDE host, which cannot see that this literal is a baseline fixture.
#pragma warning disable JSON002 // Probable JSON string detected
    File.WriteAllText(path, "{ \"total\": 2.10, \"required\": [\"src/A.cs\"] }");
#pragma warning restore JSON002 // Probable JSON string detected
    Assert.True(PropertyCoverageGate.TryReadBaseline(path, out PropertyBaseline baseline, out string error), error);
    Assert.Equal(2.10, baseline.Total);
    Assert.Equal(["src/A.cs"], baseline.Required);
  }

  [Fact]
  public void TryReadBaseline_MissingFile_ReportsError()
  {
    Assert.False(PropertyCoverageGate.TryReadBaseline(Path.Combine(_root, "absent.json"), out _, out string error));
    Assert.Contains("not found", error, StringComparison.Ordinal);
  }
}
