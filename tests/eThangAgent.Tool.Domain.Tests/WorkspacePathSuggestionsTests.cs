using eThangAgent.TestSupport;

namespace eThangAgent.ToolDomain.Tests;

public class WorkspacePathSuggestionsTests
{
  [Fact]
  public void AMissingPathIsAnsweredWithTheWorkspacePathsOfThatName()
  {
    string root = TestTempRoot.CreateDirectory("suggest").FullName;
    string real = Path.Combine(root, "src", "eThangAgent.ChildHost");
    _ = Directory.CreateDirectory(real);
    File.WriteAllText(Path.Combine(real, "RootRunHost.cs"), "// body");

    IReadOnlyList<string> nearest = WorkspacePathSuggestions.Nearest(
        root, Path.Combine(root, "src", "eThangAgent.Desktop", "RootRunHost.cs"));

    Assert.Equal(["src/eThangAgent.ChildHost/RootRunHost.cs"], nearest);
  }

  [Fact]
  public void ANameNoWorkspaceFileCarriesSuggestsNothing()
  {
    string root = TestTempRoot.CreateDirectory("suggest-none").FullName;
    File.WriteAllText(Path.Combine(root, "Present.cs"), "// body");

    Assert.Empty(WorkspacePathSuggestions.Nearest(root, Path.Combine(root, "Absent.cs")));
  }

  [Fact]
  public void BuildOutputIsNotSuggested()
  {
    string root = TestTempRoot.CreateDirectory("suggest-bin").FullName;
    string bin = Path.Combine(root, "bin", "Debug");
    _ = Directory.CreateDirectory(bin);
    File.WriteAllText(Path.Combine(bin, "Hidden.cs"), "// body");

    Assert.Empty(WorkspacePathSuggestions.Nearest(root, Path.Combine(root, "src", "Hidden.cs")));
  }

  [Fact]
  public void TheCandidateInTheNamedDirectoryOutranksOneElsewhere()
  {
    string root = TestTempRoot.CreateDirectory("suggest-rank").FullName;
    string near = Path.Combine(root, "src", "Near");
    string far = Path.Combine(root, "src", "Far", "Deep");
    _ = Directory.CreateDirectory(near);
    _ = Directory.CreateDirectory(far);
    File.WriteAllText(Path.Combine(near, "Same.cs"), "// near");
    File.WriteAllText(Path.Combine(far, "Same.cs"), "// far");

    IReadOnlyList<string> nearest = WorkspacePathSuggestions.Nearest(
        root, Path.Combine(root, "src", "Near", "Missing", "Same.cs"));

    Assert.Equal("src/Near/Same.cs", nearest[0]);
  }
}
