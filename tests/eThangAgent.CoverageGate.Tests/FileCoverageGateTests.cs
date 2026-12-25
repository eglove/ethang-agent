using eThangAgent.TestSupport;

namespace eThangAgent.CoverageGate.Tests;

/// <summary>The per-file property coverage gate: every production source file is ratcheted,
///     a new file enters the baseline at its measured value, and the required invariant surfaces
///     must be covered by the run.</summary>
public sealed class FileCoverageGateTests : IDisposable
{
  private readonly string _root = TestTempRoot.CreateDirectory("ethang-filecov").FullName;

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

  private static FileBaseline Baseline(string file, double percent, params string[] required) =>
      new(new Dictionary<string, double>(StringComparer.Ordinal) { [file] = percent }, required);

  [Fact]
  public void Regressions_FileBelowBaseline_IsReported()
  {
    List<string> regressions = FileCoverageGate.Regressions(
        Report("src/A.cs", 40, 100), Baseline("src/A.cs", 80.0));
    string regression = Assert.Single(regressions);
    Assert.Contains("src/A.cs", regression, StringComparison.Ordinal);
  }

  [Fact]
  public void Regressions_FileAtBaseline_Passes()
  {
    List<string> regressions = FileCoverageGate.Regressions(
        Report("src/A.cs", 80, 100), Baseline("src/A.cs", 80.0));
    Assert.Empty(regressions);
  }

  [Fact]
  public void Regressions_OrdinaryFileMissingFromReport_IsNotARegression()
  {
    List<string> regressions = FileCoverageGate.Regressions(
        Report("src/Other.cs", 100, 100), Baseline("src/A.cs", 80.0));
    Assert.Empty(regressions);
  }

  [Fact]
  public void Regressions_RequiredSurfaceMissingFromReport_IsReported()
  {
    List<string> regressions = FileCoverageGate.Regressions(
        Report("src/Other.cs", 100, 100), Baseline("src/Other.cs", 100.0, "src/Required.cs"));
    string regression = Assert.Single(regressions);
    Assert.Contains("src/Required.cs", regression, StringComparison.Ordinal);
  }

  [Fact]
  public void Ratchet_ImprovedFile_RaisesBaseline()
  {
    FileBaseline raised = FileCoverageGate.Ratchet(
        Report("src/A.cs", 90, 100), Baseline("src/A.cs", 80.0), out bool changed);
    Assert.True(changed);
    Assert.Equal(90.0, raised.Files["src/A.cs"]);
  }

  [Fact]
  public void Ratchet_UnchangedFile_LeavesBaselineAlone()
  {
    FileBaseline raised = FileCoverageGate.Ratchet(
        Report("src/A.cs", 80, 100), Baseline("src/A.cs", 80.0), out bool changed);
    Assert.False(changed);
    Assert.Equal(80.0, raised.Files["src/A.cs"]);
  }

  [Fact]
  public void Ratchet_NewFile_IsAddedToTheBaseline()
  {
    FileBaseline raised = FileCoverageGate.Ratchet(
        Report("src/New.cs", 40, 100), Baseline("src/A.cs", 80.0), out bool changed);
    Assert.True(changed);
    Assert.Equal(40.0, raised.Files["src/New.cs"]);
    Assert.Equal(80.0, raised.Files["src/A.cs"]);
  }

  [Fact]
  public void Update_AllReportedFiles_AreWritten()
  {
    FileBaseline updated = FileCoverageGate.Update(
        Report("src/New.cs", 40, 100), Baseline("src/A.cs", 80.0, "src/Required.cs"));
    Assert.Equal(40.0, updated.Files["src/New.cs"]);
    KeyValuePair<string, double> entry = Assert.Single(updated.Files);
    Assert.Equal("src/New.cs", entry.Key);
    Assert.Equal(["src/Required.cs"], updated.Required);
  }

  [Fact]
  public void NormalizeSourcePath_AbsoluteWindowsPath_ReturnsSrcRelative()
  {
    string? normalized = FileCoverageGate.NormalizeSourcePath(
        @"C:\repo\src\eThangAgent.Tool.Domain\WorkspacePathResolver.cs");
    Assert.Equal("src/eThangAgent.Tool.Domain/WorkspacePathResolver.cs", normalized);
  }

  [Fact]
  public void NormalizeSourcePath_PathOutsideSrc_ReturnsNull() =>
      Assert.Null(FileCoverageGate.NormalizeSourcePath(@"C:\repo\tests\A.cs"));

  [Fact]
  public void NormalizeSourcePath_GeneratedObjPath_ReturnsNull() =>
      Assert.Null(FileCoverageGate.NormalizeSourcePath(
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
    Assert.True(FileCoverageGate.TryReadCoverage([report], out Dictionary<string, FileCoverage> coverage, out string error), error);
    Assert.True(coverage.TryGetValue("src/eThangAgent.Tool.Domain/WorkspacePathResolver.cs", out FileCoverage? measured));
    Assert.Equal(1, measured.Covered);
    Assert.Equal(2, measured.Valid);
    Assert.False(coverage.ContainsKey("src/eThangAgent.Tool.Domain/Ignored.cs"));
  }

  [Fact]
  public void TryReadBaseline_FilesAndRequired_AreRead()
  {
    string path = Path.Combine(_root, "baseline.json");
    // JSON002 fires only in the format/IDE host, which cannot see that this literal is a baseline fixture.
#pragma warning disable JSON002 // Probable JSON string detected
    File.WriteAllText(path, "{ \"files\": { \"src/A.cs\": 78.12 }, \"required\": [\"src/A.cs\"] }");
#pragma warning restore JSON002 // Probable JSON string detected
    Assert.True(FileCoverageGate.TryReadBaseline(path, out FileBaseline baseline, out string error), error);
    Assert.Equal(78.12, baseline.Files["src/A.cs"]);
    Assert.Equal(["src/A.cs"], baseline.Required);
  }

  [Fact]
  public void TryReadBaseline_MissingFile_ReportsError()
  {
    Assert.False(FileCoverageGate.TryReadBaseline(Path.Combine(_root, "absent.json"), out _, out string error));
    Assert.Contains("not found", error, StringComparison.Ordinal);
  }
}
