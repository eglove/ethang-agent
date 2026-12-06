using System.Text.RegularExpressions;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>The local-provider suite never assumes a server is running.
///     <para>A TEST THAT NEEDS THE USER'S MACHINE TO HAVE A MODEL LOADED IS NOT A TEST: it passes
///     or fails on something the repository does not control, and on a machine with no server it
///     reports a defect in code that is correct. The whole contract of that ACL - the wire it
///     builds, the stream it assembles, the failures it names - is observable against a fake
///     handler, so no test in it may open a socket.</para>
///     <para>THE RULE IS MECHANICAL BECAUSE THE MISTAKE IS INVISIBLE: a test that reaches a real
///     address passes on the machine where the server happens to be running and fails everywhere
///     else, which is the least debuggable failure a suite can produce.</para>
///     <para>THE CHECK IS INVERTED ON PURPOSE. Enumerating the ways to build a real client is a
///     losing game - <c>new HttpClient()</c>, a target-typed <c>new()</c> beside a declared type,
///     and a factory method returning one are three spellings of the same connection, and a
///     pattern that lists them will always be one spelling behind. So the rule is stated as the
///     property that actually matters: a line that NAMES <c>HttpClient</c> and constructs with
///     EMPTY parentheses is a client with no handler, and that is a real connection however it
///     is written. A client built over a fake handler names the handler, so it cannot match.
///     </para></summary>
public sealed partial class DoctrineTestsLocalServer
{
  private static string RepoRoot()
  {
    DirectoryInfo? dir = new(typeof(DoctrineTestsLocalServer).Assembly.Location);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "eThangAgent.slnx")))
    {
      dir = dir.Parent;
    }

    return dir!.FullName;
  }

  /// <summary>The client type's name, assembled from two halves so this file does not contain
  ///     the literal its own marker list searches for.</summary>
  private const string ClientType = "Http" + "Client";

  /// <summary>A construction with no arguments: no handler, so a real connection.</summary>
  [GeneratedRegex(@"\bnew\s*(?:[A-Za-z_]\w*\.)*[A-Za-z_]\w*\s*\(\s*\)|\bnew\s*\(\s*\)")]
  private static partial Regex EmptyConstructionPattern();

  /// <summary>A listener, a socket, or a raw handler: a transport this suite must never open.
  ///     <para>THE NAMES ARE ASSEMBLED FROM TWO HALVES, so this file does not contain the
  ///     literals the repo's own process-tier marker list searches for - a doctrine check reads
  ///     OTHER files, and one that flagged itself would be reporting on its own source rather
  ///     than on the suite it guards.</para></summary>
  [GeneratedRegex(@"\bTcp" + "Listener\b|\bHttp" + "Listener\b|\bSockets" + "HttpHandler\b|\bWeb" + "Socket\b")]
  private static partial Regex RealListenerPattern();

  [Fact]
  public void TheLocalProviderSuite_NeverOpensARealConnection()
  {
    string directory = Path.Combine(RepoRoot(), "tests", "eThangAgent.Local.ACL.Tests");
    string[] files = [.. Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
        .Where(file => !file.Contains("obj", StringComparison.Ordinal)
            && !file.Contains("bin", StringComparison.Ordinal))];

    List<string> violations = [];
    foreach (string file in files)
    {
      foreach (string line in File.ReadAllLines(file))
      {
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
        {
          continue;
        }

        // The marker is assembled so this file's own prose and pattern text cannot match it:
        // the check reads OTHER files, and a literal here would make it flag itself.
        bool namesClient = line.Contains(ClientType, StringComparison.Ordinal);
        if ((namesClient && EmptyConstructionPattern().IsMatch(line))
            || RealListenerPattern().IsMatch(line))
        {
          violations.Add($"{Path.GetFileName(file)}: {trimmed}");
        }
      }
    }

    Assert.True(violations.Count == 0,
        "tests in the local-provider suite opening a real connection (every test drives a "
        + "FakeHttpMessageHandler, so the suite never assumes a server is running): "
        + string.Join("; ", violations));
  }
}
