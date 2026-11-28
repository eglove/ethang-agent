using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL.Tests;

// Test helper: the directory is recreated per test instance under the run root and
// removed in Dispose.

/// <summary>skill_lint over a REAL skill directory: the description it lints is the one
///     on disk at the moment of the call, and the result names the directory it came
///     from. The catalog is a real composite over a real DirectorySkillSource, so the
///     memoized load it performs is the one every other caller would see.</summary>
public sealed class SkillLintFreshnessTests : IDisposable
{
  private const string SkillFileName = "SKILL.md";

  private readonly string _root = TestTempRoot.CreateDirectory("ethang-skill-lint").FullName;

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

  [Fact]
  public async Task Lint_AfterTheDescriptionIsRewrittenOnDisk_ReportsTheNewText()
  {
    string folder = WriteSkill("editable", "I help review code.");
    CompositeSkillCatalog catalog = Catalog();
    SkillLintTool tool = new(catalog);

    ToolResult first = await Lint(tool, "editable");
    WriteSkillText(folder, "Reviews code for defects. Use when reviewing a pull request.");
    ToolResult second = await Lint(tool, "editable");

    Assert.False(first.IsError);
    Assert.Contains("[lint] ThirdPerson: ", first.Content, StringComparison.Ordinal);
    Assert.Contains("[lint] WhatAndWhen: ", first.Content, StringComparison.Ordinal);
    Assert.False(second.IsError);
    Assert.DoesNotContain("[lint]", second.Content, StringComparison.Ordinal);
    Assert.Equal($"[skill-lint] 'editable' ({folder}) clean", second.Content);
  }

  [Fact]
  public async Task Lint_WithNoInterveningReload_IsIdenticalToThePreviousResult()
  {
    string folder = WriteSkill("steady", "I help review code.");
    SkillLintTool tool = new(Catalog());

    ToolResult first = await Lint(tool, "steady");
    ToolResult second = await Lint(tool, "steady");

    Assert.False(first.IsError);
    Assert.Equal(first.Content, second.Content);
    Assert.Contains(folder, first.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Lint_NamesTheDirectoryForAFileSkillAndTheBuiltInLabelForABuiltIn()
  {
    string folder = WriteSkill("on-disk", "Reviews code. Use when reviewing.");
    SkillLintTool tool = new(Catalog());

    ToolResult file = await Lint(tool, "on-disk");
    ToolResult builtIn = await Lint(tool, "scientific-method");

    Assert.False(file.IsError);
    Assert.False(builtIn.IsError);
    Assert.Contains($"({folder})", file.Content, StringComparison.Ordinal);
    Assert.Contains("(builtin)", builtIn.Content, StringComparison.Ordinal);
    Assert.DoesNotContain(_root, builtIn.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Lint_LeavesTheMemoizedListAndGetViewUnchanged()
  {
    string folder = WriteSkill("pinned", "Reviews code. Use when reviewing.");
    CompositeSkillCatalog catalog = Catalog();
    SkillLintTool tool = new(catalog);

    Result<IReadOnlyList<SkillDefinition>> listed = await catalog.ListAsync(TestContext.Current.CancellationToken);
    WriteSkillText(folder, "I help review code.");
    ToolResult linted = await Lint(tool, "pinned");
    Result<SkillDefinition> memoized = await catalog.GetAsync("pinned", TestContext.Current.CancellationToken);

    Assert.True(listed.IsSuccess);
    Assert.True(memoized.IsSuccess);
    Assert.Equal("Reviews code. Use when reviewing.", memoized.Value.Description);
    Assert.Equal("Reviews code. Use when reviewing.",
        Assert.Single(listed.Value, s => s.Name == "pinned").Description);
    Assert.Contains("[lint] ThirdPerson: ", linted.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Lint_ASkillRemovedFromDisk_IsSkillNotFound()
  {
    string folder = WriteSkill("transient", "Reviews code. Use when reviewing.");
    SkillLintTool tool = new(Catalog());

    ToolResult before = await Lint(tool, "transient");
    Directory.Delete(folder, recursive: true);
    ToolResult after = await Lint(tool, "transient");

    Assert.False(before.IsError);
    Assert.True(after.IsError);
    Assert.Contains("Error [SkillNotFound]", after.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Lint_WhenTheWholeSkillDirectoryIsRemoved_IsSkillNotFound()
  {
    _ = WriteSkill("vanishing", "Reviews code. Use when reviewing.");
    SkillLintTool tool = new(Catalog());

    ToolResult before = await Lint(tool, "vanishing");
    Directory.Delete(_root, recursive: true);
    ToolResult after = await Lint(tool, "vanishing");

    Assert.False(before.IsError);
    Assert.True(after.IsError);
    Assert.Contains("Error [SkillNotFound]", after.Content, StringComparison.Ordinal);
  }

  private CompositeSkillCatalog Catalog() =>
      new(new EmbeddedSkillCatalog(), new DirectorySkillSource(),
          [new SkillDirectory(_root, SkillDirectoryScope.Workspace)]);

  private static Task<ToolResult> Lint(SkillLintTool tool, string name) =>
      tool.ExecuteAsync(new RawToolInput("skill_lint",
          $"{{\"timeoutSeconds\":120,\"name\":\"{name}\"}}"), ct: TestContext.Current.CancellationToken);

  private string WriteSkill(string folderName, string description)
  {
    string folder = Path.Combine(_root, folderName);
    _ = Directory.CreateDirectory(folder);
    WriteSkillText(folder, description);
    return folder;
  }

  private static void WriteSkillText(string folder, string description) =>
      File.WriteAllText(Path.Combine(folder, SkillFileName),
          $"---\nname: {Path.GetFileName(folder)}\ndescription: {description}\n---\nBody.");
}
