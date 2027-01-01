using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Tool.Domain.Tests;

/// <summary>The always-on exec contract is a budget: it states the single door, discovery
///     through Tools.Search and Tools.Describe, the call/output/error basics, and points at the
///     exec-guide skill for everything longer. The long-form guide lives in the skill and its
///     content assertions travel with it (ExecGuideSkillTests in the composition suite).</summary>
public class ExecGuideTests
{
  private const int CharacterCeiling = 3500;

  [Fact]
  public void Guide_IsVersionedAndCompact()
  {
    Assert.Equal("2.35", ExecGuide.Version);
    Assert.True(ExecGuide.Text.Length >= 500);
    Assert.True(ExecGuide.Text.Length <= CharacterCeiling,
        $"the always-on exec guide is {ExecGuide.Text.Length} characters, over the "
        + $"{CharacterCeiling}-character ceiling. Move detail into the exec-guide skill.");
  }

  [Fact]
  public void Guide_StatesTheSingleDoorAndTheDiscoverySurface()
  {
    Assert.Contains("exec is the only tool", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("Tools.Search(", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("Tools.Describe(", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("Tools.List()", ExecGuide.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_TeachesTheCallOutputErrorAndPathBasics()
  {
    Assert.Contains("Output()", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("Shell(exe, args...)", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("Workspace", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("ResolvePath(", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("Error [Code]", ExecGuide.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_TeachesTheMarkdownTemplate_WithNoJsonEscaping()
  {
    Assert.Contains("Write the call arguments as a markdown template", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("no JSON escaping", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("`---` front matter", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("`title` and `timeoutSeconds`", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("code block holding the program", ExecGuide.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void Guide_PointsAtTheFullContractSkill_AndCarriesNoLongFormSection()
  {
    Assert.Contains("exec-guide", ExecGuide.Text, StringComparison.Ordinal);
    Assert.Contains("skill_view(", ExecGuide.Text, StringComparison.Ordinal);
    Assert.DoesNotContain("### How an agent comes into existence", ExecGuide.Text, StringComparison.Ordinal);
    Assert.DoesNotContain("## Available actions", ExecGuide.Text, StringComparison.Ordinal);
    Assert.DoesNotContain("ethang-tools-mapping", ExecGuide.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void ExecTool_Description_StatesShellContract()
  {
    ExecTool tool = new(new NullExecEngine(), ExecOptions.Default, NullExecActivitySink.Instance);

    Assert.DoesNotContain("powershell", tool.Definition.Description, StringComparison.OrdinalIgnoreCase);
    Assert.Contains("no shell intermediary", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("Tools.Search(", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("exec-guide", tool.Definition.Description, StringComparison.Ordinal);
  }

  [Fact]
  public void ExecOptions_HasNoTimeoutProperty()
      => Assert.Null(typeof(ExecOptions).GetProperty("Timeout"));

  private sealed class NullExecEngine : IExecEngine
  {
    public Task<Result<IReadOnlyList<ExecParseError>>> ValidateAsync(ExecProgram program, CancellationToken ct = default) =>
        Task.FromResult(Result.Success<IReadOnlyList<ExecParseError>>([]));
    public Task<ExecRunResult> ExecuteAsync(ExecProgram program, CancellationToken ct = default) =>
        Task.FromResult(new ExecRunResult(ExecRunStatus.Completed, "", []));
  }
}
