using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Composition.Tests;

/// <summary>End to end over the composed container: the workspace's start-turn and end-turn
///     test-gate hooks run against a seeded temp git workspace with a real database and a local
///     mock provider. A production change without tests makes the hook post one gap message that
///     names the five tiers and settle after one extra turn; a production change carrying all
///     five tiers settles silently when the simulated gate passes and posts one failure when it
///     fails. The repository's own test projects are checked for the naming and project-reference
///     shape the hook's classification derives from.</summary>
[Collection("EnvironmentSensitive")]
[Trait("Category", "Process")]
public sealed class EndTurnTestGateHookTests
{
  private const string Head = "alpha/model";
  private const string SimulateVariable = "ETHANG_TEST_GATE_SIMULATE";
  private const string PropertyTrait = "[Trait(\"Category\", \"Prop" + "erty\")]";

  [Fact]
  public async Task ProductionChangeWithoutTests_PostsGapListingAllFiveTiers()
  {
    ComposedHostHarness session = await ComposedHostHarness.StartAsync([Head]).ConfigureAwait(true);
    try
    {
      _ = SeedWorkspace(session.WorkspaceRoot);
      ArrangeWorkDuringTurn(session, withTests: false);

      Result<string> turn = await session.SendAsync("hello").ConfigureAwait(true);

      Assert.True(turn.IsSuccess, turn.Error?.Message);
      List<string> userMessages = UserMessages(session);
      Assert.Equal(2, userMessages.Count);
      Assert.Equal("hello", userMessages[0]);
      string gap = userMessages[1];
      Assert.Contains("Test gate: production code changed", gap, StringComparison.Ordinal);
      Assert.Contains("- unit:", gap, StringComparison.Ordinal);
      Assert.Contains("- integration:", gap, StringComparison.Ordinal);
      Assert.Contains("- e2e:", gap, StringComparison.Ordinal);
      Assert.Contains("- property:", gap, StringComparison.Ordinal);
      Assert.Contains("mutation coverage", gap, StringComparison.Ordinal);
      Assert.Contains("eThangAgent.Alpha", gap, StringComparison.Ordinal);
      Assert.Contains("not referenced by any changed test project", gap, StringComparison.Ordinal);
      Assert.Equal(2, session.Provider.ResponseBodies.Count);
      Assert.Equal(2, session.Usage.Count);
    }
    finally
    {
      session.Dispose();
    }
  }

  [Fact]
  public async Task ProductionChangeWithFiveTiers_WhenGatesPass_SettlesSilently()
  {
    string? previous = Environment.GetEnvironmentVariable(SimulateVariable);
    ComposedHostHarness session = await ComposedHostHarness.StartAsync([Head]).ConfigureAwait(true);
    try
    {
      Environment.SetEnvironmentVariable(SimulateVariable, "pass");
      string baseline = SeedWorkspace(session.WorkspaceRoot);
      ArrangeWorkDuringTurn(session, withTests: true);

      Result<string> turn = await session.SendAsync("hello").ConfigureAwait(true);

      Assert.True(turn.IsSuccess, turn.Error?.Message);
      Assert.Equal(["hello"], UserMessages(session));
      _ = Assert.Single(session.Provider.ResponseBodies);
      string statePath = Path.Combine(session.WorkspaceRoot, ".git", "ethang-test-gate-state.json");
      string stateText = await File.ReadAllTextAsync(statePath, TestContext.Current.CancellationToken).ConfigureAwait(true);
      using JsonDocument state = JsonDocument.Parse(stateText);
      Assert.Equal(baseline, state.RootElement.GetProperty("base").GetString());
      Assert.Equal(string.Empty, state.RootElement.GetProperty("posted").GetString());
      JsonElement verified = state.RootElement.GetProperty("verified");
      Assert.True(verified.TryGetProperty("src/eThangAgent.Alpha/Alpha.cs", out JsonElement production));
      Assert.Equal(64, production.GetString()!.Length);
      Assert.True(verified.TryGetProperty("tests/eThangAgent.Alpha.Tests/AlphaUnitTests.cs", out _));
      Assert.True(verified.TryGetProperty("tests/eThangAgent.Alpha.ACL.Tests/AlphaIntegrationTests.cs", out _));
    }
    finally
    {
      Environment.SetEnvironmentVariable(SimulateVariable, previous);
      session.Dispose();
    }
  }

  [Fact]
  public async Task GateFailure_IsPostedOnceAndNotRepeatedForUnchangedChangeSet()
  {
    string? previous = Environment.GetEnvironmentVariable(SimulateVariable);
    ComposedHostHarness session = await ComposedHostHarness.StartAsync([Head]).ConfigureAwait(true);
    try
    {
      Environment.SetEnvironmentVariable(SimulateVariable, "fail");
      _ = SeedWorkspace(session.WorkspaceRoot);
      ArrangeWorkDuringTurn(session, withTests: true);

      Result<string> turn = await session.SendAsync("hello").ConfigureAwait(true);

      Assert.True(turn.IsSuccess, turn.Error?.Message);
      List<string> userMessages = UserMessages(session);
      Assert.Equal(2, userMessages.Count);
      Assert.Equal("hello", userMessages[0]);
      Assert.Contains("Test gate failed", userMessages[1], StringComparison.Ordinal);
      Assert.Contains(SimulateVariable + "=fail", userMessages[1], StringComparison.Ordinal);
      Assert.DoesNotContain("Missing test tiers", userMessages[1], StringComparison.Ordinal);
      Assert.Equal(2, session.Provider.ResponseBodies.Count);
      Assert.Equal(2, session.Usage.Count);
    }
    finally
    {
      Environment.SetEnvironmentVariable(SimulateVariable, previous);
      session.Dispose();
    }
  }

  [Fact]
  public void TestProjects_AreNamedTestsAndReferenceProductionProjects()
  {
    string repo = RepoRoot();
    List<string> projectFiles =
    [
        .. Directory.EnumerateFiles(Path.Combine(repo, "tests"), "*.csproj", SearchOption.AllDirectories)
            .Where(file => !file.Contains("\\bin\\", StringComparison.Ordinal)
                && !file.Contains("\\obj\\", StringComparison.Ordinal)),
    ];
    int unitProjects = 0;
    int integrationProjects = 0;
    foreach (string projectFile in projectFiles)
    {
      string name = Path.GetFileNameWithoutExtension(projectFile) ?? string.Empty;
      if (!name.EndsWith(".Tests", StringComparison.Ordinal))
      {
        bool containsTest = Directory.EnumerateFiles(Path.GetDirectoryName(projectFile)!, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains("\\bin\\", StringComparison.Ordinal)
                && !file.Contains("\\obj\\", StringComparison.Ordinal))
            .Any(file => ContainsTestAttribute(File.ReadAllText(file)));
        Assert.False(containsTest,
            Path.GetRelativePath(repo, projectFile).Replace('\\', '/')
            + " holds test code but does not end in .Tests; the hook classifies test projects by the .Tests suffix");
        continue;
      }

      List<string> productionReferences = [.. ProductionReferences(repo, projectFile)];
      Assert.True(productionReferences.Count > 0,
          name + " references no production project; the hook infers unit and integration tests from what a test project references");
      foreach (string reference in productionReferences)
      {
        Assert.True(File.Exists(reference), name + " references a missing project: " + reference);
      }

      bool integration = productionReferences.Any(reference => !IsUnitSideProject(reference));
      if (integration)
      {
        integrationProjects++;
      }
      else
      {
        unitProjects++;
      }
    }

    Assert.True(unitProjects > 0, "no test project classifies as a unit test project");
    Assert.True(integrationProjects > 0, "no test project classifies as an integration test project");
  }

  private static bool ContainsTestAttribute(string text) =>
      text.Contains("[Fact", StringComparison.Ordinal)
      || text.Contains("[Theory", StringComparison.Ordinal)
      || text.Contains("[AvaloniaFact", StringComparison.Ordinal)
      || text.Contains("[AvaloniaTheory", StringComparison.Ordinal);

  private static List<string> ProjectReferences(string projectFile)
  {
    List<string> references = [];
    string directory = Path.GetDirectoryName(projectFile)!;
    foreach (XElement element in XDocument.Load(projectFile).Descendants("ProjectReference"))
    {
      string? include = (string?)element.Attribute("Include");
      if (string.IsNullOrWhiteSpace(include))
      {
        continue;
      }

      references.Add(Path.GetFullPath(Path.Combine(directory,
          include.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar))));
    }

    return references;
  }

  private static List<string> ProductionReferences(string repo, string projectFile) =>
      [.. ProjectReferences(projectFile).Where(reference =>
      {
        string relative = Path.GetRelativePath(repo, reference).Replace('\\', '/');
        return !relative.StartsWith("tests/", StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileNameWithoutExtension(reference).EndsWith(".Tests", StringComparison.Ordinal);
      })];

  private static bool IsUnitSideProject(string projectFile)
  {
    string name = Path.GetFileNameWithoutExtension(projectFile);
    return name.EndsWith(".Domain", StringComparison.Ordinal)
        || name.EndsWith(".Application", StringComparison.Ordinal)
        || ProjectReferences(projectFile).Count == 0;
  }
  private static string RepoRoot()
  {
    DirectoryInfo? directory = new(typeof(EndTurnTestGateHookTests).Assembly.Location);
    while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "eThangAgent.slnx")))
    {
      directory = directory.Parent;
    }

    return directory!.FullName;
  }

  private static List<string> UserMessages(ComposedHostHarness session) =>
      [.. session.Conversation.Messages
          .Where(message => message.Role == Role.User)
          .Select(message => message.Content)];

  private static string SeedWorkspace(string workspace)
  {
    string hooksSource = Path.Combine(RepoRoot(), ".ethang", "hooks");
    string hooksTarget = Path.Combine(workspace, ".ethang", "hooks");
    _ = Directory.CreateDirectory(hooksTarget);
    foreach (string file in Directory.EnumerateFiles(hooksSource))
    {
      File.Copy(file, Path.Combine(hooksTarget, Path.GetFileName(file)), overwrite: true);
    }

    WriteFile(workspace, "src/eThangAgent.Alpha/eThangAgent.Alpha.csproj",
        Csproj("eThangAgent.Alpha", null));
    WriteFile(workspace, "src/eThangAgent.Alpha/Alpha.cs", AlphaSource(1));
    WriteFile(workspace, "tests/eThangAgent.Alpha.Tests/eThangAgent.Alpha.Tests.csproj",
        Csproj("eThangAgent.Alpha.Tests", "../../src/eThangAgent.Alpha/eThangAgent.Alpha.csproj"));
    WriteFile(workspace, "src/eThangAgent.Alpha.ACL/eThangAgent.Alpha.ACL.csproj",
        Csproj("eThangAgent.Alpha.ACL", "../eThangAgent.Alpha/eThangAgent.Alpha.csproj"));
    WriteFile(workspace, "src/eThangAgent.Alpha.ACL/AlphaAdapter.cs",
        "namespace eThangAgent.Alpha.ACL;\npublic sealed class AlphaAdapter { }\n");
    WriteFile(workspace, "tests/eThangAgent.Alpha.ACL.Tests/eThangAgent.Alpha.ACL.Tests.csproj",
        Csproj("eThangAgent.Alpha.ACL.Tests", "../../src/eThangAgent.Alpha.ACL/eThangAgent.Alpha.ACL.csproj"));
#pragma warning disable JSON002 // The fixture writes a literal mutation-baseline.json document.
    WriteFile(workspace, "mutation-baseline.json",
        "{\"projects\":{\"eThangAgent.Alpha\":0}}\n");
#pragma warning restore JSON002
    _ = RunGit(workspace, "init");
    _ = RunGit(workspace, "config", "user.email", "test@example.com");
    _ = RunGit(workspace, "config", "user.name", "Test");
    _ = RunGit(workspace, "add", "-A");
    _ = RunGit(workspace, "commit", "-m", "baseline");
    return RunGit(workspace, "rev-parse", "HEAD");
  }

  private static void ArrangeWorkDuringTurn(ComposedHostHarness session, bool withTests)
  {
    bool applied = false;
    session.Provider.Responder = _ =>
    {
      if (!applied)
      {
        applied = true;
        ModifyProduction(session.WorkspaceRoot);
        if (withTests)
        {
          AddFiveTierTests(session.WorkspaceRoot);
        }
      }
      return MockAnswer.Ok(MockProviderServer.Completion(Head, "ok"));
    };
  }

  private static void ModifyProduction(string workspace) =>
      WriteFile(workspace, "src/eThangAgent.Alpha/Alpha.cs", AlphaSource(2));

  private static void AddFiveTierTests(string workspace)
  {
    WriteFile(workspace, "tests/eThangAgent.Alpha.Tests/AlphaUnitTests.cs",
        "using Xunit;\n"
        + "namespace eThangAgent.Alpha.Tests;\n"
        + "public sealed class AlphaUnitTests\n"
        + "{\n"
        + "  [Fact]\n"
        + "  public void Unit() { }\n"
        + "}\n");
    WriteFile(workspace, "tests/eThangAgent.Alpha.ACL.Tests/AlphaIntegrationTests.cs",
        "using Xunit;\n"
        + "namespace eThangAgent.Alpha.ACL.Tests;\n"
        + "public sealed class AlphaIntegrationTests\n"
        + "{\n"
        + "  [Fact]\n"
        + "  public void Integration() { }\n"
        + "}\n");
    WriteFile(workspace, "tests/eThangAgent.Alpha.Tests/AlphaPropertyTests.cs",
        "using " + "CsCheck;\n"
        + "using Xunit;\n"
        + "namespace eThangAgent.Alpha.Tests;\n"
        + PropertyTrait + "\n"
        + "public sealed class AlphaPropertyTests\n"
        + "{\n"
        + "  [Fact]\n"
        + "  public void Property() { }\n"
        + "}\n");
    WriteFile(workspace, "tests/eThangAgent.Alpha.Tests/AlphaE2ETests.cs",
        "using Xunit;\n"
        + "namespace eThangAgent.Alpha.Tests;\n"
        + "public sealed class AlphaE2ETests\n"
        + "{\n"
        + "  [Fact]\n"
        + "  public void E2E() { string harness = \"ComposedHostHarness\"; _ = harness; }\n"
        + "}\n");
  }

  private static string AlphaSource(int value) =>
      "namespace eThangAgent.Alpha;\n"
      + "public sealed class Alpha\n"
      + "{\n"
      + "  public int Value => " + value.ToString(CultureInfo.InvariantCulture) + ";\n"
      + "}\n";

  private static string Csproj(string projectName, string? reference)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(projectName);
    return "<Project Sdk=\"Microsoft.NET.Sdk\">\n"
        + "  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>\n"
        + (reference is null
            ? string.Empty
            : "  <ItemGroup><ProjectReference Include=\"" + reference + "\" /></ItemGroup>\n")
        + "</Project>\n";
  }

  private static void WriteFile(string workspace, string relativePath, string content)
  {
    string fullPath = Path.Combine(workspace, relativePath.Replace('/', Path.DirectorySeparatorChar));
    _ = Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
    File.WriteAllText(fullPath, content);
  }

  private static string RunGit(string workspace, params string[] args)
  {
    ProcessStartInfo startInfo = new("git")
    {
      WorkingDirectory = workspace,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    foreach (string arg in args)
    {
      startInfo.ArgumentList.Add(arg);
    }

    using Process process = Process.Start(startInfo)!;
    string stdout = process.StandardOutput.ReadToEnd();
    string stderr = process.StandardError.ReadToEnd();
    Assert.True(process.WaitForExit(TestCeiling.Value),
        "git " + string.Join(" ", args) + " exceeded the test ceiling");
    Assert.True(process.ExitCode == 0,
        "git " + string.Join(" ", args) + " failed ("
        + process.ExitCode.ToString(CultureInfo.InvariantCulture) + "): " + stderr);
    return stdout.Trim();
  }
}
