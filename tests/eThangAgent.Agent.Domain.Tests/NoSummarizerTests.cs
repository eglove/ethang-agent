namespace eThangAgent.AgentDomain.Tests;

/// <summary>NOTHING IN THE HARNESS SUMMARIZES A CONVERSATION. Compaction was deleted outright:
///     no summarizer model, no summary message, no in-place rewrite. This file is the absence
///     stated as a rule rather than left to be noticed, because the summarizer was reached
///     through one construction site and a single reintroduced literal would restore it
///     silently.
///     <para>TWO INDEPENDENT FACTS MAKE IT STRUCTURAL. First, the retired contract's text
///     exists in no source file, so there is no prompt left to send. Second, the ONLY place
///     in <c>src/</c> that constructs a <c>ModelRequest</c> is the turn's own iteration, and
///     it passes the turn's rendered system prompt - never a literal - so no second
///     construction path exists that could carry one.</para>
///     <para>THE SCAN IS OVER <c>src/</c>, WHICH IS WHAT THE RULE GOVERNS: a test may name
///     the retired vocabulary to forbid it.</para></summary>
public sealed class NoSummarizerTests
{
  /// <summary>The retired summarizer contract's opening clause, assembled from two fragments
  ///     so this file does not itself contain the string it forbids in <c>src/</c>.</summary>
  private const string RetiredContract = "Produce a dense " + "handoff summary";

  /// <summary>The other distinctive sentences of the contract the summarizer was called with.
  ///     A reintroduction would carry the wording, not one phrase of it.</summary>
  private static readonly string[] RetiredContractFragments =
  [
      RetiredContract,
      "You are compacting an agent conversation",
      "Keep concrete identifiers. Do not narrate.",
      "## Evicted messages (to summarize)",
      "## Kept tail (recent context, for continuity)",
  ];

  /// <summary>The types the deletion removed. A name reappearing is the mechanism reappearing.
  ///     </summary>
  private static readonly string[] RetiredTypes =
  [
      "IContextCompactor",
      "DefaultContextCompactor",
      "CompactionModelResolver",
      "SummarizerSystemPrompt",
  ];

  [Fact]
  public void NoSourceFileCarriesTheRetiredSummarizerContract()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string text = File.ReadAllText(file);
      foreach (string fragment in RetiredContractFragments)
      {
        if (text.Contains(fragment, StringComparison.Ordinal))
        {
          violations.Add(Relative(file) + " carries '" + fragment + "'");
        }
      }
    }

    Assert.True(violations.Count == 0,
        "the retired summarizer contract is still present in src (compaction is deleted; nothing"
        + " in the harness calls a model to summarize): " + string.Join(", ", violations));
  }

  [Fact]
  public void NoSourceFileNamesARetiredSummarizerType()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string text = File.ReadAllText(file);
      foreach (string type in RetiredTypes)
      {
        if (text.Contains(type, StringComparison.Ordinal))
        {
          violations.Add(Relative(file) + " names " + type);
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a retired summarizer type is named in src: " + string.Join(", ", violations));
  }

  /// <summary>ONE CONSTRUCTION SITE, AND IT IS THE TURN'S OWN. A summarizer call is a
  ///     <c>ModelRequest</c> built somewhere other than the iteration loop; with the loop as
  ///     the only site, there is nowhere for one to be built.</summary>
  [Fact]
  public void TheTurnsOwnIterationIsTheOnlyModelRequestConstructionInSrc()
  {
    string[] constructing = [.. SourceFiles("src")
        .Where(file => File.ReadAllText(file).Contains("new ModelRequest(", StringComparison.Ordinal))
        .Select(Relative)
        .OrderBy(path => path, StringComparer.Ordinal)];

    Assert.Equal(["src/eThangAgent.Agent.Domain/Agent.Calls.cs"], constructing);
  }

  /// <summary>AND THE ONE SITE CARRIES NO LITERAL PROMPT: every construction passes the
  ///     turn's rendered prefix, so a request's system prompt is the session's own prompt and
  ///     never an instruction written at the call site.</summary>
  [Fact]
  public void TheTurnsOwnRequestsCarryNoLiteralPrompt()
  {
    string text = File.ReadAllText(Path.Combine(RepoRoot(), "src", "eThangAgent.Agent.Domain", "Agent.Calls.cs"));
    const string marker = "new ModelRequest(";
    int sites = 0;
    for (int at = text.IndexOf(marker, StringComparison.Ordinal); at >= 0;
        at = text.IndexOf(marker, at + marker.Length, StringComparison.Ordinal))
    {
      sites++;
      string statement = text.Substring(at, Math.Min(300, text.Length - at));
      Assert.DoesNotContain('"', statement);
    }

    Assert.True(sites > 0, "Agent.cs constructs no ModelRequest at all, so this rule checked nothing");
  }

  /// <summary>The exclusion the acceptance criterion names, stated as a fact rather than
  ///     assumed: the storage ACL builds no request, so nothing there could summarize either.
  ///     </summary>
  [Fact]
  public void TheStorageAclBuildsNoModelRequest()
  {
    string[] constructing = [.. SourceFiles("src", "eThangAgent.Storage.ACL")
        .Where(file => File.ReadAllText(file).Contains("new ModelRequest(", StringComparison.Ordinal))
        .Select(Relative)];

    Assert.Empty(constructing);
  }

  /// <summary>The repository root, found the way the doctrine tests find it: the directory
  ///     holding the solution file above this assembly.</summary>
  private static string RepoRoot()
  {
    DirectoryInfo? dir = new(typeof(NoSummarizerTests).Assembly.Location);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "eThangAgent.slnx")))
    {
      dir = dir.Parent;
    }

    return dir!.FullName;
  }

  /// <summary>Every source file under <paramref name="parts"/>, build output excluded.</summary>
  private static string[] SourceFiles(params string[] parts)
  {
    string path = Path.Combine([.. new[] { RepoRoot() }, .. parts]);
    return [.. Directory.EnumerateFiles(path, "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains("obj", StringComparison.Ordinal) && !f.Contains("bin", StringComparison.Ordinal))];
  }

  /// <summary>A path as the repository spells it, so a failure names the file to open.</summary>
  private static string Relative(string file) =>
      Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
}
