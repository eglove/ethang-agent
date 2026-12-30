using System.Text.Json;
using eThangAgent.TestSupport;

namespace eThangAgent.MutationGate.Tests;

/// <summary>The mutation matrix discovery: targets come from the project references in the
///     repository, not from a list in the workflow.</summary>
public sealed class MutationPlanTests
{
  [Fact]
  public void Build_PairsEachReferencedSourceWithItsTestProject_AndReportsUncoveredSources()
  {
    string root = NewRepo();
    WriteProject(root, "src/Alpha/Alpha.csproj");
    WriteProject(root, "src/Beta/Beta.csproj");
    WriteProject(root, "src/Gamma/Gamma.csproj");
    WriteProject(root, "tests/Alpha.Tests/Alpha.Tests.csproj", "..\\..\\src\\Alpha\\Alpha.csproj");
    WriteProject(root, "tests/Other.Tests/Other.Tests.csproj",
        "..\\..\\src\\Alpha\\Alpha.csproj", "..\\..\\src\\Beta\\Beta.csproj");
    WriteBrokenProject(root, "tests/Ignored.Tests/obj/Ignored.Tests.csproj");

    Assert.True(MutationPlan.TryBuild(root, null, out IReadOnlyList<MutationTarget> targets,
        out IReadOnlyList<string> uncovered, out string error));

    Assert.Equal(string.Empty, error);
    Assert.Equal(
        [new MutationTarget("Alpha", "tests/Alpha.Tests"), new MutationTarget("Beta", "tests/Other.Tests")],
        targets);
    Assert.Equal(["Gamma"], uncovered);
  }

  [Fact]
  public void Build_ChangedSourceFile_SelectsOnlyItsProject()
  {
    string root = ThreeProjectRepo();

    Assert.True(MutationPlan.TryBuild(root, ["src/Beta/Thing.cs"], out IReadOnlyList<MutationTarget> targets,
        out _, out string error));

    Assert.Equal(string.Empty, error);
    Assert.Equal(["Beta"], targets.Select(target => target.Project));
  }

  [Fact]
  public void Build_ChangedTestFile_SelectsTheProjectItsTestDirectoryTargets()
  {
    string root = ThreeProjectRepo();

    Assert.True(MutationPlan.TryBuild(root, ["tests/Other.Tests/ThingTests.cs"],
        out IReadOnlyList<MutationTarget> targets, out _, out string error));

    Assert.Equal(string.Empty, error);
    Assert.Equal(["Beta"], targets.Select(target => target.Project));
  }

  [Theory]
  [InlineData("Directory.Build.props")]
  [InlineData("Directory.Build.targets")]
  [InlineData("Directory.Packages.props")]
  [InlineData("global.json")]
  [InlineData("tests/eThangAgent.TestSupport/Helper.cs")]
  [InlineData("tests/eThangAgent.Tests.Shared/Fixture.cs")]
  [InlineData("tests/Directory.Build.props")]
  [InlineData("tests/TestFrameworkRegistration.cs")]
  [InlineData("src/Gamma/Thing.cs")]
  public void Build_SharedOrUnpairedSourceChange_SelectsEveryTarget(string changedFile)
  {
    string root = ThreeProjectRepo();
    WriteProject(root, "tests/Unpaired.Tests/Unpaired.Tests.csproj");

    Assert.True(MutationPlan.TryBuild(root, [changedFile], out IReadOnlyList<MutationTarget> targets,
        out _, out string error));

    Assert.Equal(string.Empty, error);
    Assert.Equal(["Alpha", "Beta"], targets.Select(target => target.Project));
  }

  [Theory]
  [InlineData("site/content/page.md")]
  [InlineData("tools/eThangAgent.CoverageGate/Program.cs")]
  [InlineData(".github/workflows/ci.yml")]
  [InlineData("tests/Unpaired.Tests/ThingTests.cs")]
  public void Build_ChangeOutsideTheProjects_SelectsNothing(string changedFile)
  {
    string root = ThreeProjectRepo();

    Assert.True(MutationPlan.TryBuild(root, [changedFile], out IReadOnlyList<MutationTarget> targets,
        out _, out string error));

    Assert.Equal(string.Empty, error);
    Assert.Empty(targets);
  }

  [Fact]
  public void Build_MalformedProjectFile_Fails()
  {
    string root = NewRepo();
    WriteProject(root, "src/Alpha/Alpha.csproj");
    WriteBrokenProject(root, "tests/Broken.Tests/Broken.Tests.csproj");

    Assert.False(MutationPlan.TryBuild(root, null, out _, out _, out string error));

    Assert.Contains("not readable", error, StringComparison.Ordinal);
  }

  [Fact]
  public void RepositoryBaseline_CarriesEveryDiscoveredTarget()
  {
    string root = RepoRoot();
    Assert.True(MutationPlan.TryBuild(root, null, out IReadOnlyList<MutationTarget> targets,
        out IReadOnlyList<string> uncovered, out string error));

    Assert.Equal(string.Empty, error);
    Assert.NotEmpty(targets);
    using JsonDocument baseline = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mutation-baseline.json")));
    HashSet<string> projects = [.. baseline.RootElement.GetProperty("projects").EnumerateObject()
        .Select(entry => entry.Name)];
    Assert.All(targets, target => Assert.Contains(target.Project, projects));
    Assert.All(uncovered, project => Assert.DoesNotContain(project, projects));
  }

  private static string NewRepo() => TestTempRoot.CreateDirectory("mutation-plan").FullName;

  private static string ThreeProjectRepo()
  {
    string root = NewRepo();
    WriteProject(root, "src/Alpha/Alpha.csproj");
    WriteProject(root, "src/Beta/Beta.csproj");
    WriteProject(root, "src/Gamma/Gamma.csproj");
    WriteProject(root, "tests/Alpha.Tests/Alpha.Tests.csproj", "..\\..\\src\\Alpha\\Alpha.csproj");
    WriteProject(root, "tests/Other.Tests/Other.Tests.csproj",
        "..\\..\\src\\Alpha\\Alpha.csproj", "..\\..\\src\\Beta\\Beta.csproj");
    return root;
  }

  private static void WriteProject(string root, string relative, params string[] references)
  {
    string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    string items = string.Join("\n", references.Select(reference =>
        $"    <ProjectReference Include=\"{reference}\" />"));
    File.WriteAllText(path,
        $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n{items}\n  </ItemGroup>\n</Project>\n");
  }

  private static void WriteBrokenProject(string root, string relative)
  {
    string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, "<Project>");
  }

  private static string RepoRoot()
  {
    DirectoryInfo? directory = new(AppContext.BaseDirectory);
    while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "eThangAgent.slnx")))
    {
      directory = directory.Parent;
    }

    return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
  }
}
