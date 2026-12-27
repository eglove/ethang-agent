using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>Development conventions checked against the repository: the rules the session file
///     states in prose are held here so a violation fails a test with the file named, instead of
///     relying on an editor to remember the sentence.</summary>
public sealed partial class DoctrineTests
{
  [GeneratedRegex(@"\[Trait\s*\(\s*""Category""\s*,\s*""Property""\s*\)\]")]
  private static partial Regex PropertyTraitPattern();

  [GeneratedRegex(@"\.Array\b|ArrayOf\b|GeneratorFor\b|Arb\.From\b|Gen\.(?:Int|Long|Short|Byte|Bool|Float|Double|Char|String|Choose|Guid|DateTime|TimeSpan)\b")]
  private static partial Regex RandomizingGeneratorPattern();

  [GeneratedRegex(@"dotnet\s+test\b")]
  private static partial Regex DotnetTestPattern();

  [GeneratedRegex(@"--retry-failed-tests\s+2\b")]
  private static partial Regex RetryFailedTestsPattern();

  private static readonly string[] PropertyUsageMarkers =
  [
      "using CsCheck;",
      "using FsCheck;",
      "Prop.ForAll(",
      "QuickCheckThrowOnFailure",
  ];

  private static readonly string[] VstestPackages =
  [
      "Microsoft.NET.Test.Sdk",
      "xunit.runner.visualstudio",
      "coverlet.collector",
  ];

  /// <summary>A script committed to the repo is PowerShell when a person runs it directly: the
  ///     only non-PowerShell script is the git pre-commit hook, which git runs through sh.</summary>
  [Fact]
  public void Conventions_CommittedScripts_ArePowerShell()
  {
    string[] allowlist = [".githooks/pre-commit"];
    string[] scriptExtensions = [".sh", ".bash", ".zsh", ".cmd", ".bat"];
    string[] skippedDirectories = [".git", "bin", "obj", "node_modules", "dist", ".wrangler", "artifacts", "TestResults"];
    List<string> violations = [];
    foreach (string file in Directory.EnumerateFiles(RepoRoot(), "*", SearchOption.AllDirectories))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (relative.Split('/').Any(part => skippedDirectories.Contains(part, StringComparer.Ordinal)))
      {
        continue;
      }

      if (scriptExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)
          && !allowlist.Contains(relative))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "a committed script that is not PowerShell (a person runs a repo script with PowerShell): "
        + string.Join(", ", violations));
  }

  /// <summary>A domain test uses fakes only: it references the domain it tests, the shared kernel
  ///     and the test support projects, never an ACL or a provider.</summary>
  [Fact]
  public void Conventions_DomainTestProjects_ReferenceOnlyDomainSideProjectsAndTestSupport()
  {
    string[] allowed = ["eThangAgent.SharedKernel", "eThangAgent.TestSupport", "eThangAgent.Tests.Shared"];
    List<string> violations = [];
    foreach (string project in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "tests"), "*.Domain.Tests.csproj", SearchOption.AllDirectories))
    {
      string name = Path.GetFileNameWithoutExtension(project);
      foreach (Match match in ProjectReferencePattern().Matches(File.ReadAllText(project)))
      {
        string reference = Path.GetFileNameWithoutExtension(match.Groups[1].Value.Replace('\\', '/'));
        bool ok = reference.EndsWith(".Domain", StringComparison.Ordinal) || allowed.Contains(reference);
        if (!ok)
        {
          violations.Add(name + " -> " + reference);
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a domain test project referencing something other than a domain, the shared kernel or test support "
        + "(unit tests use fakes only): " + string.Join(", ", violations));
  }

  /// <summary>The runner is Microsoft.Testing.Platform, not VSTest: no test project references a
  ///     VSTest-only package, and global.json pins the runner.</summary>
  [Fact]
  public void Conventions_TestProjects_NeverReferenceVstestPackages()
  {
    List<string> violations = [];
    string[] files = [Path.Combine(RepoRoot(), "tests", "Directory.Build.props"),
        .. Directory.EnumerateFiles(Path.Combine(RepoRoot(), "tests"), "*.csproj", SearchOption.AllDirectories)];
    foreach (string file in files)
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      foreach (Match match in PackageReferencePattern().Matches(File.ReadAllText(file)))
      {
        if (VstestPackages.Contains(match.Groups[1].Value, StringComparer.Ordinal))
        {
          violations.Add(relative + " references " + match.Groups[1].Value);
        }
      }
    }

    using JsonDocument global = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "global.json")));
    string? runner = global.RootElement.GetProperty("test").GetProperty("runner").GetString();
    if (!string.Equals(runner, "Microsoft.Testing.Platform", StringComparison.Ordinal))
    {
      violations.Add("global.json test.runner is " + (runner ?? "unset"));
    }

    Assert.True(violations.Count == 0,
        "a VSTest-only package or runner (the runner is Microsoft.Testing.Platform; use --filter-class, "
        + "--filter-method, --filter-trait or --filter-query): " + string.Join(", ", violations));
  }

  /// <summary>Every dotnet test invocation in a workflow carries --retry-failed-tests 2: one run
  ///     cannot tell a flaky test from a broken one, and the retry names the flaky tests in its
  ///     summary.</summary>
  [Fact]
  public void Conventions_EveryDotnetTestCommand_CarriesRetryFailedTests()
  {
    List<string> violations = [];
    string directory = Path.Combine(RepoRoot(), ".github", "workflows");
    foreach (string file in Directory.EnumerateFiles(directory, "*.yml").OrderBy(f => f, StringComparer.Ordinal))
    {
      string workflow = Path.GetFileName(file);
      YamlMappingNode root = LoadWorkflow(file);
      foreach ((string jobName, YamlMappingNode job) in MappingEntries(root, "jobs"))
      {
        foreach (YamlMappingNode step in SequenceMappings(job, "steps"))
        {
          string run = Scalar(step, "run") ?? string.Empty;
          if (DotnetTestPattern().IsMatch(run) && !RetryFailedTestsPattern().IsMatch(run))
          {
            violations.Add(workflow + " job '" + jobName + "' step '" + (Scalar(step, "name") ?? "unnamed") + "'");
          }
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a dotnet test command without --retry-failed-tests 2 (a retry that passes names the flaky test "
        + "to make deterministic): " + string.Join("; ", violations));
  }

  /// <summary>Every workflow job declares a timeout: a hung job fails instead of holding the runner.
  /// </summary>
  [Fact]
  public void Conventions_EveryWorkflowJob_DeclaresATimeout()
  {
    List<string> violations = [];
    string directory = Path.Combine(RepoRoot(), ".github", "workflows");
    foreach (string file in Directory.EnumerateFiles(directory, "*.yml").OrderBy(f => f, StringComparer.Ordinal))
    {
      string workflow = Path.GetFileName(file);
      YamlMappingNode root = LoadWorkflow(file);
      foreach ((string jobName, YamlMappingNode job) in MappingEntries(root, "jobs"))
      {
        if (Scalar(job, "timeout-minutes") is null)
        {
          violations.Add(workflow + " job '" + jobName + "'");
        }
      }
    }

    Assert.True(violations.Count == 0,
        "a workflow job without timeout-minutes (a hung job must fail instead of holding the runner): "
        + string.Join(", ", violations));
  }

  /// <summary>Every YAML file in the repository ends with exactly one newline: yamllint's
  ///     empty-lines rule fails the YAML lint on a trailing blank line.</summary>
  [Fact]
  public void Conventions_YamlFiles_EndWithExactlyOneNewline()
  {
    string[] skippedDirectories = [".git", "bin", "obj", "node_modules", "dist", ".wrangler", "artifacts", "TestResults"];
    List<string> violations = [];
    IEnumerable<string> files = Directory.EnumerateFiles(RepoRoot(), "*.yml", SearchOption.AllDirectories)
        .Concat(Directory.EnumerateFiles(RepoRoot(), "*.yaml", SearchOption.AllDirectories));
    foreach (string file in files.OrderBy(f => f, StringComparer.Ordinal))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (relative.Split('/').Any(part => skippedDirectories.Contains(part, StringComparer.Ordinal)))
      {
        continue;
      }

      string text = File.ReadAllText(file);
      string ending = text[text.TrimEnd('\r', '\n').Length..];
      if (ending is not ("\n" or "\r\n"))
      {
        violations.Add(relative);
      }
    }

    Assert.True(violations.Count == 0,
        "a YAML file that does not end with exactly one newline (yamllint fails on a trailing blank line): "
        + string.Join(", ", violations));
  }

  /// <summary>A property or fuzz test carries the Property trait, and a file carrying the trait uses
  ///     CsCheck or FsCheck: the trait makes the subset selectable and measurable, and an unearned
  ///     trait would take an example test into the property coverage run.</summary>
  [Fact]
  public void Conventions_PropertyTests_CarryThePropertyTrait()
  {
    string[] allowlist = ["tests/eThangAgent.Agent.Application.Tests/DoctrineTests.Conventions.cs"];
    List<string> missingTrait = [];
    List<string> unearnedTrait = [];
    foreach (string file in SourceFiles("tests"))
    {
      string relative = Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/');
      if (allowlist.Contains(relative))
      {
        continue;
      }

      string text = File.ReadAllText(file);
      bool usesPropertyLibrary = PropertyUsageMarkers.Any(marker => text.Contains(marker, StringComparison.Ordinal));
      bool carries = PropertyTraitPattern().IsMatch(text);
      if (usesPropertyLibrary && !carries)
      {
        missingTrait.Add(relative);
      }
      else if (!usesPropertyLibrary && carries)
      {
        unearnedTrait.Add(relative);
      }
    }

    Assert.True(missingTrait.Count == 0,
        "a property or fuzz test without [Trait(\"Category\", \"Property\")]: " + string.Join(", ", missingTrait));
    Assert.True(unearnedTrait.Count == 0,
        "a file carrying the Property trait that uses neither CsCheck nor FsCheck: " + string.Join(", ", unearnedTrait));
  }

  /// <summary>A property test's generator is not constant-only: it composes or randomizes, so the
  ///     input is generated rather than a table of examples with a generator attached.</summary>
  [Fact]
  public void Conventions_PropertyGenerators_AreNotConstantOnly()
  {
    List<string> violations = [];
    foreach (string file in SourceFiles("tests"))
    {
      string text = File.ReadAllText(file);
      if (!PropertyTraitPattern().IsMatch(text))
      {
        continue;
      }

      if (!RandomizingGeneratorPattern().IsMatch(text))
      {
        violations.Add(Path.GetRelativePath(RepoRoot(), file).Replace('\\', '/'));
      }
    }

    Assert.True(violations.Count == 0,
        "a property test whose generator only repeats constants (compose or randomize the input): "
        + string.Join(", ", violations));
  }

  /// <summary>Every named invariant surface in the property coverage baseline has a property test
  ///     that names the type: the baseline is the manifest of surfaces the property run covers.</summary>
  [Fact]
  public void Conventions_InvariantSurfaces_HaveAPropertyTest()
  {
    string baselinePath = Path.Combine(RepoRoot(), "property-coverage-baseline.json");
    using JsonDocument baseline = JsonDocument.Parse(File.ReadAllText(baselinePath));
    string[] propertyTests = [.. SourceFiles("tests")
        .Where(file => PropertyTraitPattern().IsMatch(File.ReadAllText(file)))
        .Select(File.ReadAllText)];
    List<string> violations = [];
    foreach (JsonElement entry in baseline.RootElement.GetProperty("required").EnumerateArray())
    {
      string surface = entry.GetString() ?? string.Empty;
      string typeName = Path.GetFileNameWithoutExtension(surface);
      if (!File.Exists(Path.Combine(RepoRoot(), surface)))
      {
        violations.Add(surface + " (surface file does not exist)");
      }
      else if (!propertyTests.Any(text => text.Contains(typeName, StringComparison.Ordinal)))
      {
        violations.Add(surface + " (no property test names " + typeName + ")");
      }
    }

    Assert.True(violations.Count == 0,
        "an invariant surface without a property test (add one and give it the Property trait): "
        + string.Join(", ", violations));
  }
}
