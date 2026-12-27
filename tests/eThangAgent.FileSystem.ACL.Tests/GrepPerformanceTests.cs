using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL.Tests;

/// <summary>What one content search costs over a large tree: a synthetic repository of 15,000
///     source files under 150 directories, a 3,000-file dependency folder behind a 300-line
///     .gitignore, and the numbers for a regex search with and without the gitignore. The
///     ceiling is generous enough not to flake on a loaded runner and tight enough that a
///     regression to per-line allocation or a per-file gitignore re-evaluation fails it.
///     <para>The tree is built once for the class and the numbers are appended to
///     <see cref="ReportPath"/> so a run leaves its measurements behind.</para></summary>
[Trait("Category", "Process")]
public sealed partial class GrepPerformanceTests
{
  private const int Directories = 150;
  private const int FilesPerDirectory = 100;
  private const int IgnoredFiles = 3000;

  /// <summary>Where a run leaves its measurements, one line per search.</summary>
  public static string ReportPath { get; } = Path.Combine(Path.GetTempPath(), "ethang-grep-perf.txt");

  private static readonly Lazy<string> Tree = new(BuildTree, LazyThreadSafetyMode.ExecutionAndPublication);

  private static readonly ContentSearchLimits FullScan = new(100_000, 1024 * 1024, 400);

  /// <summary>The ceilings: a loaded runner is slower than this machine, and the old sequential
  ///     walk measured 750 ms without a gitignore and 2,841 ms with one here.</summary>
  private const double NoGitignoreCeilingMs = 2000;

  private const double GitignoreCeilingMs = 2500;

  private static CancellationToken Ct => TestContext.Current.CancellationToken;

  [GeneratedRegex("statusLine\\s*=\\s*Render\\w+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex Needle();

  private static string BuildTree()
  {
    string root = Path.Combine(TestTempRoot.Root, "ethang-grep-perf-" + Guid.NewGuid().ToString("N"));
    _ = Directory.CreateDirectory(root);
    StringBuilder body = new();
    for (int line = 0; line < 40; line++)
    {
      _ = body.Append("    var field").Append(line.ToString(CultureInfo.InvariantCulture))
          .Append(" = Compute(sessionId, contextWindow, usedTokens); // filler line for the scan\n");
    }

    string filler = body.ToString();
    for (int d = 0; d < Directories; d++)
    {
      string directory = Path.Combine(root, "src", "area" + d.ToString("000", CultureInfo.InvariantCulture));
      _ = Directory.CreateDirectory(directory);
      for (int f = 0; f < FilesPerDirectory; f++)
      {
        string text = f % 10 == 0
            ? filler + "    var statusLine = RenderContextWindow(usedTokens);\n"
            : filler;
        File.WriteAllText(Path.Combine(directory, "File" + f.ToString("000", CultureInfo.InvariantCulture) + ".cs"), text);
      }
    }

    string ignored = Path.Combine(root, "node_modules", "dependency");
    _ = Directory.CreateDirectory(ignored);
    for (int f = 0; f < IgnoredFiles; f++)
    {
      File.WriteAllText(Path.Combine(ignored, "module" + f.ToString("0000", CultureInfo.InvariantCulture) + ".js"),
          "// context window status line\nexport const statusLine = 1;\n");
    }

    StringBuilder ignore = new();
    for (int i = 0; i < 300; i++)
    {
      _ = ignore.Append("generated-").Append(i.ToString(CultureInfo.InvariantCulture)).Append("*.log\n");
    }

    _ = ignore.Append("node_modules/\nbin/\nobj/\n");
    File.WriteAllText(Path.Combine(root, ".gitignore"), ignore.ToString());
    return root;
  }

  private static void Report(string line)
  {
    lock (Tree)
    {
      File.AppendAllText(ReportPath, line + "\n");
    }
  }

  private static async Task<(double Ms, double CpuMs, int Matches, int Scanned)> MeasureAsync(ContentRegexQuery query)
  {
    DirectContentSearchAccess search = new();
    string root = Tree.Value;
    TimeSpan cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
    Stopwatch clock = Stopwatch.StartNew();
    Result<ContentSearchResult> result = await search
        .SearchRegexAsync(root, query, FullScan, Ct).ConfigureAwait(false);
    clock.Stop();
    double cpuMs = (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalMilliseconds;
    Assert.True(result.IsSuccess, result.IsSuccess ? "search failed" : result.Error.Message);
    return (clock.Elapsed.TotalMilliseconds, cpuMs, result.Value.Matches.Count, result.Value.FilesScanned);
  }

  [Fact]
  public async Task RegexSearch_OverFifteenThousandFiles_StaysInsideTheBudget()
  {
    (double ms, double cpuMs, int matches, int scanned) = await MeasureAsync(
        new ContentRegexQuery(Needle(), respectGitignore: false));

    Report(string.Create(CultureInfo.InvariantCulture,
        $"no gitignore: {ms:F0} ms wall, {cpuMs:F0} ms cpu, {scanned} files scanned, {matches} matches"));
    Assert.Equal(Directories * FilesPerDirectory / 10, matches);
    Assert.True(ms < NoGitignoreCeilingMs,
        string.Create(CultureInfo.InvariantCulture, $"grep took {ms:F0} ms for {scanned} files"));
  }

  [Fact]
  public async Task RegexSearch_WithAGitignore_DoesNotPayPerFileForThePatterns()
  {
    (double ms, double cpuMs, int matches, int scanned) = await MeasureAsync(
        new ContentRegexQuery(Needle(), respectGitignore: true));

    Report(string.Create(CultureInfo.InvariantCulture,
        $"300-line gitignore: {ms:F0} ms wall, {cpuMs:F0} ms cpu, {scanned} files scanned, {matches} matches"));
    Assert.Equal(Directories * FilesPerDirectory / 10, matches);
    Assert.True(ms < GitignoreCeilingMs,
        string.Create(CultureInfo.InvariantCulture, $"grep took {ms:F0} ms for {scanned} files"));

    // The second search reuses the compiled rules: a gitignore must not make every search pay
    // for the rule set, so a warm search costs what a search without one costs.
    (double warmMs, double warmCpuMs, _, _) = await MeasureAsync(
        new ContentRegexQuery(Needle(), respectGitignore: true));
    (double bareMs, _, _, _) = await MeasureAsync(
        new ContentRegexQuery(Needle(), respectGitignore: false));
    Report(string.Create(CultureInfo.InvariantCulture,
        $"300-line gitignore (second call): {warmMs:F0} ms wall, {warmCpuMs:F0} ms cpu; without gitignore {bareMs:F0} ms"));
    Assert.True(warmMs < (bareMs * 1.5) + 50,
        string.Create(CultureInfo.InvariantCulture, $"a warm gitignore search took {warmMs:F0} ms against {bareMs:F0} ms without one"));
  }
}
