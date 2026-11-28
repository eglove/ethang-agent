using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>skill_lint: the deterministic description linter over a catalog skill.
///     Read-only — it resolves a name through the freshness-resolving read, lints the
///     description, names the source it came from, and writes nothing.</summary>
public class SkillLintToolTests
{
  private static SkillDefinition Def(string name, string description) =>
      new(name, description, "BODY", 1, SkillSource.BuiltIn);

  private static SkillDefinition FileDef(string name, string description, string origin) =>
      new(name, description, "BODY", 1, SkillSource.File, Origin: origin);

  private static SkillLintTool MakeTool(params SkillDefinition[] skills) =>
      new(new FakeCatalog(skills));

  private static Task<ToolResult> Lint(SkillLintTool tool, string name) =>
      tool.ExecuteAsync(new RawToolInput("skill_lint",
          $"{{\"timeoutSeconds\":120,\"name\":\"{name}\"}}"), ct: TestContext.Current.CancellationToken);

  [Fact]
  public async Task CleanDescription_ReportsClean()
  {
    ToolResult result = await Lint(MakeTool(Def("clean-skill",
        "Reviews code for defects. Use when reviewing a pull request.")), "clean-skill");

    Assert.False(result.IsError);
    Assert.Equal("[skill-lint] 'clean-skill' (builtin) clean", result.Content);
  }

  [Fact]
  public async Task FirstPersonAndMissingTrigger_ReportEveryFinding()
  {
    ToolResult result = await Lint(MakeTool(Def("my-skill", "I help review code.")), "my-skill");

    Assert.False(result.IsError);
    Assert.Contains("[skill-lint] 'my-skill' (builtin) has 2 finding(s):", result.Content, StringComparison.Ordinal);
    Assert.Contains("[lint] ThirdPerson: ", result.Content, StringComparison.Ordinal);
    Assert.Contains("[lint] WhatAndWhen: ", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownName_SkillNotFound()
  {
    ToolResult result = await Lint(MakeTool(), "no-such-skill-anywhere");

    Assert.True(result.IsError);
    Assert.Contains("Error [SkillNotFound]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task FileSkill_NamesTheDirectoryItWasLoadedFrom()
  {
    ToolResult result = await Lint(MakeTool(FileDef("file-skill",
        "Reviews code for defects. Use when reviewing a pull request.", "C:\\proj\\.agents\\skills\\file-skill")),
        "file-skill");

    Assert.False(result.IsError);
    Assert.Equal("[skill-lint] 'file-skill' (C:\\proj\\.agents\\skills\\file-skill) clean", result.Content);
  }

  [Fact]
  public async Task BuiltInSkill_NamesTheBuiltInLabel()
  {
    ToolResult result = await Lint(MakeTool(Def("builtin-skill",
        "Reviews code for defects. Use when reviewing a pull request.")), "builtin-skill");

    Assert.False(result.IsError);
    Assert.Contains("(builtin)", result.Content, StringComparison.Ordinal);
    Assert.DoesNotContain(".agents", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task FileSkillWithoutAnOrigin_FallsBackToTheFileLabel()
  {
    SkillDefinition noOrigin = new("orphan", "Reviews code. Use when reviewing.", "BODY", 1, SkillSource.File);

    ToolResult result = await Lint(MakeTool(noOrigin), "orphan");

    Assert.False(result.IsError);
    Assert.Contains("(file)", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Lint_ResolvesThroughTheFreshRead_NotTheMemoizedOne()
  {
    StaleCatalog catalog = new(Def("edited-skill", "I help review code."));
    SkillLintTool tool = new(catalog);

    ToolResult first = await Lint(tool, "edited-skill");
    int freshAfterFirst = catalog.FreshCalls;
    catalog.Answer = Def("edited-skill", "Reviews code for defects. Use when reviewing a pull request.");
    ToolResult second = await Lint(tool, "edited-skill");

    Assert.Equal(1, freshAfterFirst);
    Assert.Equal(0, catalog.MemoizedCalls);
    Assert.Contains("[lint] ThirdPerson: ", first.Content, StringComparison.Ordinal);
    Assert.Contains("clean", second.Content, StringComparison.Ordinal);
    Assert.DoesNotContain("[lint]", second.Content, StringComparison.Ordinal);
    Assert.Equal(2, catalog.FreshCalls);
  }

  [Fact]
  public async Task Lint_NamesTheSourceOfTheDescriptionItActuallyRead()
  {
    StaleCatalog catalog = new(Def("moved-skill", "Reviews code. Use when reviewing."))
    {
      Answer = FileDef("moved-skill", "Reviews code. Use when reviewing.", "C:\\skills\\moved-skill"),
    };

    ToolResult result = await Lint(new SkillLintTool(catalog), "moved-skill");

    Assert.False(result.IsError);
    Assert.Contains("(C:\\skills\\moved-skill)", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Lint_ASkillThatLeftItsSource_IsSkillNotFound()
  {
    StaleCatalog catalog = new(Def("gone-skill", "Reviews code. Use when reviewing."))
    {
      Answer = null,
    };

    ToolResult result = await Lint(new SkillLintTool(catalog), "gone-skill");

    Assert.True(result.IsError);
    Assert.Contains("Error [SkillNotFound]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public void Description_StatesTheFreshReadAndTheSourceLine()
  {
    string description = MakeTool().Definition.Description;

    Assert.Contains(
        "The description is read from the skill's source as it stands at the moment of the call, "
        + "so an edit on disk is linted without a reload.",
        description, StringComparison.Ordinal);
    Assert.Contains("where <source> is `builtin` or the directory the skill was loaded from.",
        description, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MissingName_MissingParameter()
  {
    ToolResult result = await MakeTool().ExecuteAsync(
        new RawToolInput("skill_lint", /*lang=json,strict*/ "{\"timeoutSeconds\":120}"),
        ct: TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    Assert.Contains("MissingParameter", result.Content, StringComparison.Ordinal);
  }

  /// <summary>A catalog whose source can change between calls: the memoized read
  ///     keeps answering the first definition while the fresh read answers the current
  ///     one, which is the shape a skill edited on disk has.</summary>
  private sealed class StaleCatalog(SkillDefinition initial) : ISkillCatalog
  {
    public SkillDefinition Memoized { get; } = initial;

    public SkillDefinition? Answer { get; set; } = initial;

    public int MemoizedCalls { get; private set; }

    public int FreshCalls { get; private set; }

    public Task<Result<IReadOnlyList<SkillDefinition>>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<SkillDefinition>>(
            Answer is null ? [] : [Answer]));

    public Task<Result<SkillDefinition>> GetAsync(string name, CancellationToken ct = default)
    {
      MemoizedCalls++;
      return Task.FromResult(Answer is null
          ? Result.Failure<SkillDefinition>(new DomainError("SkillNotFound",
              $"No skill named '{name}'."))
          : Result.Success(Memoized));
    }

    public Task<Result<SkillDefinition>> GetFreshAsync(string name, CancellationToken ct = default)
    {
      FreshCalls++;
      return Task.FromResult(Answer is null
          ? Result.Failure<SkillDefinition>(new DomainError("SkillNotFound",
              $"No skill named '{name}'."))
          : Result.Success(Answer));
    }
  }

  private sealed class FakeCatalog(IReadOnlyList<SkillDefinition> skills) : ISkillCatalog
  {
    public Task<Result<IReadOnlyList<SkillDefinition>>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult(Result.Success(skills));

    public Task<Result<SkillDefinition>> GetAsync(string name, CancellationToken ct = default)
    {
      SkillDefinition? match = skills.FirstOrDefault(s => s.Name == name);
      return Task.FromResult(match is not null
          ? Result.Success(match)
          : Result.Failure<SkillDefinition>(new DomainError("SkillNotFound",
              $"No skill named '{name}'.")));
    }
  }
}
