using System.Text.RegularExpressions;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>The runtime boundary: which packages may enter the build, which projects may reference
///     the agent runtime, where the loop's caps are lifted, which list reaches
///     <c>ChatOptions.Tools</c>, which providers may not exist, and where the experimental API may
///     be suppressed. Every check reads source text, because a package reference is not visible in
///     a compiled assembly's public surface, and every failure names the file and the offending
///     value.</summary>
public sealed partial class DoctrineTests
{
  private const string RuntimePackage = "Microsoft.Agents.AI";

  private const string FactoryFile = "src/eThangAgent.Agent.Domain/ChatClientAgentFactory.cs";

  /// <summary>The one declaration that builds the advertised tool surface.</summary>
  private const string AdvertisedToolsDeclaration =
      "List<AITool> advertised = [.. tools.Select(tool => (AITool)ToolFunctionFactory.Create(tool))];";

  [GeneratedRegex(@"<PackageReference\s+Include=""([^""]+)""")]
  private static partial Regex PackageReferencePattern();

  [GeneratedRegex(@"ChatOptions\s*\{[^{}]*\bTools\s*=(?!=)")]
  private static partial Regex ChatOptionsToolsPattern();

  [GeneratedRegex(@"MaximumIterationsPerRequest\s*=\s*([^;]+);")]
  private static partial Regex IterationCapAssignmentPattern();

  [GeneratedRegex(@"MaximumConsecutiveErrorsPerRequest\s*=\s*([^;]+);")]
  private static partial Regex ErrorCapAssignmentPattern();

  [GeneratedRegex(@"const\s+int\s+UnlimitedIterations\s*=\s*int\.MaxValue\s*;")]
  private static partial Regex UnlimitedIterationsDeclarationPattern();

  [GeneratedRegex(@"\b(FileMemoryProvider|TodoProvider|FileAccessProvider|AgentFileStore|FileSystemAgentFileStore|InMemoryAgentFileStore)\b")]
  private static partial Regex FileWritingProviderPattern();

  [GeneratedRegex(@"MAAI001")]
  private static partial Regex ExperimentalSuppressionPattern();

  /// <summary>Every project file under <paramref name="root"/>, build output excluded.</summary>
  private static string[] ProjectFiles(string root)
      => [.. Directory.EnumerateFiles(Path.Combine(RepoRoot(), root), "*.csproj", SearchOption.AllDirectories)
          .Where(file => !file.Contains("obj", StringComparison.Ordinal)
              && !file.Contains("bin", StringComparison.Ordinal))];

  /// <summary>Whether a package id is one the build refuses.</summary>
  private static bool IsForbiddenPackage(string package) => package switch
  {
    "Microsoft.Agents.AI.Harness" or "Microsoft.Agents.AI.Workflows"
        or "Microsoft.Agents.AI.LocalCodeAct" or "Microsoft.Agents.AI.OpenAI" or "OpenAI" => true,
    _ => package.StartsWith("Microsoft.Agents.AI.Workflows.", StringComparison.Ordinal),
  };

  /// <summary>No forbidden package enters the build: the runtime's harness, workflow,
  ///     local-code-act and OpenAI packages are absent from every project file under <c>src</c>
  ///     and <c>tests</c>. A failure names the project and the package.</summary>
  [Fact]
  public void ForbiddenPackages_AppearInNoProjectFile()
  {
    List<string> violations = [];
    foreach (string project in ProjectFiles("src").Concat(ProjectFiles("tests")))
    {
      string relative = Path.GetRelativePath(RepoRoot(), project).Replace('\\', '/');
      foreach (Match reference in PackageReferencePattern().Matches(File.ReadAllText(project)))
      {
        string package = reference.Groups[1].Value;
        if (IsForbiddenPackage(package))
        {
          violations.Add(relative + " references " + package);
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a forbidden package reference (the harness owns its request body, its loop and its "
        + "tool surface, so these packages are refused): " + string.Join(", ", violations));
  }

  /// <summary>The four innermost domain projects reference <c>Microsoft.Extensions.AI</c> only:
  ///     no <c>Microsoft.Agents.AI</c> package reaches them. A failure names the project and the
  ///     package.</summary>
  [Fact]
  public void InnermostDomains_ReferenceExtensionsAiOnly()
  {
    string[] domains =
    [
        "src/eThangAgent.Model.Domain",
        "src/eThangAgent.Conversation.Domain",
        "src/eThangAgent.SharedKernel",
        "src/eThangAgent.Capability.Domain",
    ];

    List<string> violations = [];
    foreach (string domain in domains)
    {
      foreach (string project in ProjectFiles(domain))
      {
        string relative = Path.GetRelativePath(RepoRoot(), project).Replace('\\', '/');
        foreach (Match reference in PackageReferencePattern().Matches(File.ReadAllText(project)))
        {
          string package = reference.Groups[1].Value;
          if (string.Equals(package, RuntimePackage, StringComparison.Ordinal)
              || package.StartsWith(RuntimePackage + ".", StringComparison.Ordinal))
          {
            violations.Add(relative + " references " + package);
          }
        }
      }
    }

    Assert.True(violations.Count == 0,
        "an agent-runtime package in an innermost domain project (these reference "
        + "Microsoft.Extensions.AI only): " + string.Join(", ", violations));
  }

  /// <summary>Every cap assignment in <c>src</c> is unlimited: <c>MaximumIterationsPerRequest</c>
  ///     and <c>MaximumConsecutiveErrorsPerRequest</c> take <c>int.MaxValue</c>, directly or
  ///     through <c>UnlimitedIterations</c>, which this test also pins to <c>int.MaxValue</c>.
  ///     A failure names the file and the value it found.</summary>
  [Fact]
  public void IterationCap_IsUnlimitedEverywhereInSrc()
  {
    List<string> violations = [];
    bool unlimitedDeclared = false;
    foreach (string file in SourceFiles("src"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      string text = File.ReadAllText(file);
      unlimitedDeclared |= UnlimitedIterationsDeclarationPattern().IsMatch(text);

      foreach (Match assignment in IterationCapAssignmentPattern().Matches(text))
      {
        string value = assignment.Groups[1].Value.Trim();
        if (value is not ("int.MaxValue" or "UnlimitedIterations"))
        {
          violations.Add(relative + " sets MaximumIterationsPerRequest to " + value);
        }
      }

      foreach (Match assignment in ErrorCapAssignmentPattern().Matches(text))
      {
        string value = assignment.Groups[1].Value.Trim();
        if (value is not ("int.MaxValue" or "UnlimitedIterations"))
        {
          violations.Add(relative + " sets MaximumConsecutiveErrorsPerRequest to " + value);
        }
      }
    }

    if (!unlimitedDeclared)
    {
      violations.Add("src declares no 'const int UnlimitedIterations = int.MaxValue;'");
    }

    Assert.True(violations.Count == 0,
        "a capped loop (a turn ends when the model answers without a tool call, never at a "
        + "count): " + string.Join(", ", violations));
  }

  /// <summary>The model is offered one top-level tool surface: the list assigned to
  ///     <c>ChatOptions.Tools</c> is the turn's own tools through <c>ToolFunctionFactory</c>,
  ///     built in one place and used once. A failure names the file and the second source.</summary>
  [Fact]
  public void TopLevelToolSurface_IsTheTurnsOwnTools()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (relative != FactoryFile && ChatOptionsToolsPattern().IsMatch(File.ReadAllText(file)))
      {
        violations.Add(relative + " populates ChatOptions.Tools");
      }
    }

    string[] lines = File.ReadAllLines(Path.Combine(RepoRoot(), FactoryFile));
    if (!lines.Any(line => line.Trim() == AdvertisedToolsDeclaration))
    {
      violations.Add(FactoryFile + " no longer advertises exactly the turn's tools: expected '"
          + AdvertisedToolsDeclaration + "'");
    }

    foreach (string line in lines.Where(line => !IsComment(line)
        && line.Contains("advertised", StringComparison.Ordinal)))
    {
      string trimmed = line.Trim();
      if (trimmed != AdvertisedToolsDeclaration && !trimmed.Contains("Tools =", StringComparison.Ordinal))
      {
        violations.Add(FactoryFile + " builds the advertised list a second way: " + trimmed);
      }
    }

    Assert.True(violations.Count == 0,
        "a second source for the top-level tool surface (exec is the only top-level tool; the "
        + "advertised list is the turn's own tools through ToolFunctionFactory, built once): "
        + string.Join(", ", violations));
  }

  /// <summary>No file-writing provider appears anywhere in <c>src</c>: the harness writes no file
  ///     outside its database, so the token is refused wherever it appears, a comment included.
  ///     A failure names the file and the token.</summary>
  [Fact]
  public void FileWritingProviders_AppearNowhereInSrc()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("src"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      foreach (Match match in FileWritingProviderPattern().Matches(File.ReadAllText(file)))
      {
        violations.Add(relative + " names " + match.Value);
      }
    }

    Assert.True(violations.Count == 0,
        "a file-writing provider in src (the harness writes no file outside its database): "
        + string.Join(", ", violations));
  }

  /// <summary>Experimental-API suppressions live in the two projects that use the experimental
  ///     surface and in the one test that constructs <c>AIContextProvider.InvokingContext</c>,
  ///     which has no other entry point. A failure names the file.</summary>
  [Fact]
  public void ExperimentalApiSuppressions_StayInTheirTwoProjects()
  {
    string[] allowlist =
    [
        "src/eThangAgent.Agent.Domain/",
        "src/eThangAgent.Mcp.ACL/",
        "tests/eThangAgent.Composition.Tests/ComposedSkillSurfaceTests.cs",
        "tests/eThangAgent.Agent.Application.Tests/DoctrineTests.MafBoundary.cs",
    ];

    List<string> violations = [];
    foreach (string file in SourceFiles("src").Concat(SourceFiles("tests")))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Any(entry => relative.StartsWith(entry, StringComparison.Ordinal)))
      {
        continue;
      }

      if (ExperimentalSuppressionPattern().IsMatch(File.ReadAllText(file)))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "an experimental-API suppression outside the projects that use the experimental "
        + "surface (MAAI001 is confined to src/eThangAgent.Agent.Domain, "
        + "src/eThangAgent.Mcp.ACL and the one test that constructs "
        + "AIContextProvider.InvokingContext): " + string.Join(", ", violations));
  }
}
