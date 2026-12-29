using eThangAgent.TestSupport;

namespace eThangAgent.CoverageGate.Tests;

/// <summary>The property coverage gate: one percentage over the production assemblies the
///     baseline names, ratcheted from two consecutive runs.</summary>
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

  private static PropertyBaseline Baseline(double total) => new(total, ["eThangAgent.Agent.Domain"]);

  [Fact]
  public void Regressions_TotalBelowBaseline_IsReported()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Coverage(30, 100), Baseline(80.0));
    string regression = Assert.Single(regressions);
    Assert.Contains("property coverage", regression, StringComparison.Ordinal);
  }

  [Fact]
  public void Regressions_TotalAtBaseline_Passes()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Coverage(80, 100), Baseline(80.0));
    Assert.Empty(regressions);
  }

  [Fact]
  public void Regressions_DropWithinLineTolerance_Passes()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Coverage(460, 1000), Baseline(50.0));
    Assert.Empty(regressions);
  }

  [Fact]
  public void Regressions_DropBeyondLineTolerance_IsReported()
  {
    List<string> regressions = PropertyCoverageGate.Regressions(
        Coverage(459, 1000), Baseline(50.0));
    string regression = Assert.Single(regressions);
    Assert.Contains("property coverage", regression, StringComparison.Ordinal);
  }

  [Fact]
  public void Ratchet_TwoRunsBothReached_RaisesToTheLower()
  {
    PropertyBaseline raised = PropertyCoverageGate.Ratchet(
        Coverage(900, 1000), Coverage(950, 1000), Baseline(80.0), out bool changed);
    Assert.True(changed);
    Assert.Equal(90.0, raised.Total);
  }

  [Fact]
  public void Ratchet_OneHighRun_LeavesBaselineAlone()
  {
    PropertyBaseline raised = PropertyCoverageGate.Ratchet(
        Coverage(950, 1000), Coverage(800, 1000), Baseline(80.0), out bool changed);
    Assert.False(changed);
    Assert.Equal(80.0, raised.Total);
  }

  [Fact]
  public void Ratchet_UnchangedTotal_LeavesBaselineAlone()
  {
    PropertyBaseline raised = PropertyCoverageGate.Ratchet(
        Coverage(80, 100), Coverage(80, 100), Baseline(80.0), out bool changed);
    Assert.False(changed);
    Assert.Equal(80.0, raised.Total);
  }

  [Fact]
  public void Ratchet_ImprovementWithinLineTolerance_LeavesBaselineAlone()
  {
    PropertyBaseline raised = PropertyCoverageGate.Ratchet(
        Coverage(840, 1000), Coverage(840, 1000), Baseline(80.0), out bool changed);
    Assert.False(changed);
    Assert.Equal(80.0, raised.Total);
  }

  [Fact]
  public void Update_WritesMeasuredTotal()
  {
    PropertyBaseline updated = PropertyCoverageGate.Update(Coverage(40, 100), ["eThangAgent.A"]);
    Assert.Equal(40.0, updated.Total);
    Assert.Equal("eThangAgent.A", Assert.Single(updated.Assemblies));
  }

  [Fact]
  public void TryMeasure_EveryInScopeAssemblyCountsTowardTheOneTotal()
  {
    Dictionary<string, FileCoverage> coverage = new(StringComparer.Ordinal)
    {
      ["eThangAgent.A"] = Coverage(40, 100),
      ["eThangAgent.B"] = Coverage(0, 100),
      ["eThangAgent.OutOfScope"] = Coverage(90, 100),
    };
    Assert.True(PropertyCoverageGate.TryMeasure(
        coverage, ["eThangAgent.A", "eThangAgent.B"], out FileCoverage measured, out string error), error);
    Assert.Equal(40, measured.Covered);
    Assert.Equal(200, measured.Valid);
    Assert.Equal(20.0, PropertyCoverageGate.Update(measured, ["eThangAgent.A", "eThangAgent.B"]).Total);
  }

  [Fact]
  public void TryMeasure_ScopeAssemblyMissingFromReport_ReportsError()
  {
    Dictionary<string, FileCoverage> coverage = new(StringComparer.Ordinal)
    {
      ["eThangAgent.A"] = Coverage(40, 100),
    };
    Assert.False(PropertyCoverageGate.TryMeasure(
        coverage, ["eThangAgent.A", "eThangAgent.B"], out _, out string error));
    Assert.Contains("eThangAgent.B", error, StringComparison.Ordinal);
  }

  [Fact]
  public void WriteMeasurement_RoundTripsCoveredAndValid()
  {
    string path = Path.Combine(_root, "property-measurement.json");
    PropertyCoverageGate.WriteMeasurement(path, Coverage(1105, 40358));
    Assert.True(PropertyCoverageGate.TryReadMeasurement(path, out FileCoverage measurement, out string error), error);
    Assert.Equal(1105, measurement.Covered);
    Assert.Equal(40358, measurement.Valid);
  }

  [Fact]
  public void TryReadMeasurement_MissingFile_ReportsError()
  {
    Assert.False(PropertyCoverageGate.TryReadMeasurement(Path.Combine(_root, "absent.json"), out _, out string error));
    Assert.Contains("not found", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryReadMeasurement_CoveredExceedsValid_ReportsError()
  {
    string path = Path.Combine(_root, "invalid-measurement.json");
    // JSON002 fires only in the format/IDE host, which cannot see that this literal is a fixture.
#pragma warning disable JSON002 // Probable JSON string detected
    File.WriteAllText(path, "{ \"covered\": 10, \"valid\": 5 }");
#pragma warning restore JSON002 // Probable JSON string detected
    Assert.False(PropertyCoverageGate.TryReadMeasurement(path, out _, out string error));
    Assert.Contains("not valid", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryReadPreviousMeasurement_AbsentDirectory_YieldsNoPrevious()
  {
    Assert.True(PropertyCoverageGate.TryReadPreviousMeasurement(
        Path.Combine(_root, "absent"), out FileCoverage? previous, out string error), error);
    Assert.Null(previous);
  }

  [Fact]
  public void TryReadPreviousMeasurement_NestedArtifact_IsRead()
  {
    string directory = Path.Combine(_root, "previous");
    string nested = Directory.CreateDirectory(Path.Combine(directory, "property-coverage-measurement")).FullName;
    PropertyCoverageGate.WriteMeasurement(Path.Combine(nested, "property-measurement.json"), Coverage(1102, 40358));
    Assert.True(PropertyCoverageGate.TryReadPreviousMeasurement(directory, out FileCoverage? previous, out string error), error);
    Assert.NotNull(previous);
    Assert.Equal(1102, previous.Covered);
  }

  [Fact]
  public void TryReadPreviousMeasurement_TwoMeasurements_ReportsError()
  {
    string directory = Path.Combine(_root, "two");
    string first = Directory.CreateDirectory(Path.Combine(directory, "a")).FullName;
    string second = Directory.CreateDirectory(Path.Combine(directory, "b")).FullName;
    PropertyCoverageGate.WriteMeasurement(Path.Combine(first, "property-measurement.json"), Coverage(1102, 40358));
    PropertyCoverageGate.WriteMeasurement(Path.Combine(second, "property-measurement.json"), Coverage(1105, 40358));
    Assert.False(PropertyCoverageGate.TryReadPreviousMeasurement(directory, out _, out string error));
    Assert.Contains("more than one", error, StringComparison.Ordinal);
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
    KeyValuePair<string, FileCoverage> only = Assert.Single(coverage);
    Assert.Equal("eThangAgent.Tool.Domain", only.Key);
    Assert.Equal(1, only.Value.Covered);
    Assert.Equal(2, only.Value.Valid);
  }

  [Fact]
  public void TryReadBaseline_TotalAndAssemblies_AreRead()
  {
    string path = Path.Combine(_root, "baseline.json");
    // JSON002 fires only in the format/IDE host, which cannot see that this literal is a baseline fixture.
#pragma warning disable JSON002 // Probable JSON string detected
    File.WriteAllText(path, "{ \"total\": 2.10, \"assemblies\": [\"eThangAgent.A\", \"eThangAgent.B\"] }");
#pragma warning restore JSON002 // Probable JSON string detected
    Assert.True(PropertyCoverageGate.TryReadBaseline(path, out PropertyBaseline baseline, out string error), error);
    Assert.Equal(2.10, baseline.Total);
    Assert.Equal(2, baseline.Assemblies.Count);
    Assert.Equal("eThangAgent.A", baseline.Assemblies[0]);
    Assert.Equal("eThangAgent.B", baseline.Assemblies[1]);
  }

  [Fact]
  public void WriteBaseline_RoundTripsTotalAndAssemblies()
  {
    string path = Path.Combine(_root, "written-baseline.json");
    PropertyCoverageGate.WriteBaseline(path, new PropertyBaseline(2.10, ["eThangAgent.B", "eThangAgent.A"]));
    Assert.True(PropertyCoverageGate.TryReadBaseline(path, out PropertyBaseline baseline, out string error), error);
    Assert.Equal(2.10, baseline.Total);
    Assert.Equal(2, baseline.Assemblies.Count);
    Assert.Equal("eThangAgent.A", baseline.Assemblies[0]);
    Assert.Equal("eThangAgent.B", baseline.Assemblies[1]);
  }

  [Fact]
  public void TryReadBaseline_MissingFile_ReportsError()
  {
    Assert.False(PropertyCoverageGate.TryReadBaseline(Path.Combine(_root, "absent.json"), out _, out string error));
    Assert.Contains("not found", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryReadBaseline_NoAssemblies_ReportsError()
  {
    string path = Path.Combine(_root, "empty-scope.json");
    // JSON002 fires only in the format/IDE host, which cannot see that this literal is a baseline fixture.
#pragma warning disable JSON002 // Probable JSON string detected
    File.WriteAllText(path, "{ \"total\": 2.10, \"assemblies\": [] }");
#pragma warning restore JSON002 // Probable JSON string detected
    Assert.False(PropertyCoverageGate.TryReadBaseline(path, out _, out string error));
    Assert.Contains("names no assembly", error, StringComparison.Ordinal);
  }

  [Fact]
  public void TryReadCoverage_TwoReports_CountsALineOnceWithTheHighestHits()
  {
    string first = Path.Combine(_root, "first.xml");
    string second = Path.Combine(_root, "second.xml");
    File.WriteAllText(first, "<coverage><packages><package name=\"eThangAgent.Tool.Domain\"><classes>"
        + "<class name=\"A\" filename=\"C:\\repo\\src\\eThangAgent.Tool.Domain\\A.cs\"><lines>"
        + "<line number=\"1\" hits=\"0\" /><line number=\"2\" hits=\"0\" />"
        + "</lines></class></classes></package></packages></coverage>");
    File.WriteAllText(second, "<coverage><packages><package name=\"eThangAgent.Tool.Domain\"><classes>"
        + "<class name=\"A\" filename=\"C:\\repo\\src\\eThangAgent.Tool.Domain\\A.cs\"><lines>"
        + "<line number=\"1\" hits=\"3\" /><line number=\"2\" hits=\"0\" /><line number=\"2\" hits=\"1\" />"
        + "</lines></class></classes></package></packages></coverage>");
    Assert.True(PropertyCoverageGate.TryReadCoverage([first, second], out Dictionary<string, FileCoverage> coverage, out string error), error);
    KeyValuePair<string, FileCoverage> only = Assert.Single(coverage);
    Assert.Equal("eThangAgent.Tool.Domain", only.Key);
    Assert.Equal(2, only.Value.Covered);
    Assert.Equal(2, only.Value.Valid);
  }
}
