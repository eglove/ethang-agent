using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>skill_search + skill_registry tool contracts (plan #29 task 9):
/// strict input validation, verbatim output lines, error codes passed
/// through verbatim from the service.</summary>
public class SkillRegistryToolTests
{
  [Fact]
  public async Task Search_HappyPath_RendersBoundedTable()
  {
    FakeSkillsSh skillsSh = new();
    skillsSh.Respond("deploy", /*lang=json,strict*/ "{\"skills\":[{\"id\":\"o/r/deploy\",\"name\":\"deploy\",\"installs\":5},{\"id\":\"o/r/b\",\"name\":\"b\",\"installs\":2}]}");
    SkillSearchTool tool = MakeSearchTool(skillsSh.AsAccess());

    ToolResult result = await tool.ExecuteAsync(
        new RawToolInput("skill_search", /*lang=json,strict*/ "{\"timeoutSeconds\":120,\"query\":\"deploy\"}"), TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Contains("[skill search: deploy]", result.Content, StringComparison.Ordinal);
    Assert.Contains("1. deploy — 5 installs — o/r/deploy", result.Content, StringComparison.Ordinal);
    Assert.Contains("2. b — 2 installs — o/r/b", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Search_TruncatesAtFifteen_WithMarker()
  {
    IEnumerable<string> entries = Enumerable.Range(1, 20)
        .Select(i => "{\"id\":\"o/r/s" + i + "\",\"name\":\"s" + i + "\",\"installs\":" + i + "}");
    FakeSkillsSh skillsSh = new();
    string entriesJson = "[" + string.Join(",", entries) + "]";
    skillsSh.Respond("many", "{\"skills\":" + entriesJson + "}");
    SkillSearchTool tool = MakeSearchTool(skillsSh.AsAccess());

    ToolResult result = await tool.ExecuteAsync(
        new RawToolInput("skill_search", /*lang=json,strict*/ "{\"timeoutSeconds\":120,\"query\":\"many\"}"), TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Contains("+5 more (call skill_search again to refine)", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Search_ZeroResults_NeverSilent()
  {
    FakeSkillsSh skillsSh = new();
    skillsSh.Respond("ghost", /*lang=json,strict*/ "{\"skills\":[]}");
    SkillSearchTool tool = MakeSearchTool(skillsSh.AsAccess());

    ToolResult result = await tool.ExecuteAsync(
        new RawToolInput("skill_search", /*lang=json,strict*/ "{\"timeoutSeconds\":120,\"query\":\"ghost\"}"), TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Contains("[skill search: ghost] no results", result.Content, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":120}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":120,\"query\":\"\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":120,\"query\":\"x\",\"extra\":1}")]
  public async Task Search_StrictInputValidation(string args)
  {
    SkillSearchTool tool = MakeSearchTool(new FakeSkillsSh().AsAccess());
    ToolResult result = await tool.ExecuteAsync(new RawToolInput("skill_search", args), TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
  }

  [Fact]
  public async Task Registry_Install_ReportsVerbatim()
  {
    using SkillRegistryServiceHarness h = MakeRegistryHarness();
    h.Registry.StageSkills("o/r", ("alpha", "body"));

    ToolResult result = await h.Tool.ExecuteAsync(
        new RawToolInput("skill_registry", /*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Install\",\"address\":\"o/r\",\"target\":\"workspace\"}"),
        TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Contains("[skill-registry] installed 1 skill(s) into workspace: alpha", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Registry_Install_AdvisoryGate_ErrorVerbatim()
  {
    using SkillRegistryServiceHarness h = MakeRegistryHarness();
    h.Registry.StageSkills("o/r", ("alpha", "key sk-abc123def456ghi789jkl012"));

    ToolResult result = await h.Tool.ExecuteAsync(
        new RawToolInput("skill_registry", /*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Install\",\"address\":\"o/r\",\"target\":\"workspace\"}"),
        TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
    Assert.Contains("Error [AdvisoryFindings]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Registry_Uninstall_RemovedLine()
  {
    using SkillRegistryServiceHarness h = MakeRegistryHarness();
    h.Registry.StageSkills("o/r", ("alpha", "body"));
    _ = await h.Tool.ExecuteAsync(
        new RawToolInput("skill_registry", /*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Install\",\"address\":\"o/r\",\"target\":\"workspace\"}"),
        TestContext.Current.CancellationToken);

    ToolResult result = await h.Tool.ExecuteAsync(
        new RawToolInput("skill_registry", /*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Uninstall\",\"name\":\"alpha\",\"target\":\"workspace\"}"),
        TestContext.Current.CancellationToken);
    Assert.False(result.IsError);
    Assert.Contains("[skill-registry] removed alpha from workspace", result.Content, StringComparison.Ordinal);
  }

  [Theory]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Bogus\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Install\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Install\",\"address\":\"o/r\",\"target\":\"both\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Update\",\"address\":\"o/r\"}")]
  [InlineData(/*lang=json,strict*/ "{\"timeoutSeconds\":300,\"action\":\"Uninstall\",\"target\":\"workspace\"}")]
  public async Task Registry_StrictInputValidation(string args)
  {
    using SkillRegistryServiceHarness h = MakeRegistryHarness();
    ToolResult result = await h.Tool.ExecuteAsync(new RawToolInput("skill_registry", args), TestContext.Current.CancellationToken);
    Assert.True(result.IsError);
  }

  private static SkillSearchTool MakeSearchTool(ISkillsShAccess access) =>
      new(SkillRegistryServiceHarness.MakeServiceOnly(access, []));

  private static SkillRegistryServiceHarness MakeRegistryHarness()
  {
    string dir = Path.Combine(TestTempRoot.Root, "regtool-" + Guid.NewGuid().ToString("N"));
    _ = Directory.CreateDirectory(dir);
    return new SkillRegistryServiceHarness(dir);
  }

  private sealed class SkillRegistryServiceHarness : IDisposable
  {
    private readonly FakeSkillsSh _skillsSh = new();
    private readonly string _dir;
    public FakeRegistryAccess Registry { get; } = new();
    public SkillRegistryTool Tool { get; }

    public SkillRegistryServiceHarness(string dir)
    {
      _dir = dir;
      Tool = new SkillRegistryTool(new SkillRegistryService(
          Registry.AsAccess(), _skillsSh.AsAccess(), new FakeCatalog().AsCatalog(),
          () => "workspace", () => [new SkillDirectory(dir, SkillDirectoryScope.Workspace)],
          new FakeMcpAccess().AsAccess(), new SkillRegistryProvenance(new FakeInstallationStore(), "ws-1")));
    }

    internal static SkillRegistryService MakeServiceOnly(ISkillsShAccess access, IReadOnlyList<string> dirs) =>
        new(new FakeRegistryAccess().AsAccess(), access, new FakeCatalog().AsCatalog(), () => "workspace",
            () => [.. dirs.Select(d => new SkillDirectory(d, SkillDirectoryScope.Workspace))],
            new FakeMcpAccess().AsAccess(), new SkillRegistryProvenance(new FakeInstallationStore(), "ws-1"));

    public void Dispose()
    {
      try
      {
        Directory.Delete(_dir, true);
      }
      catch (IOException)
      {
        // best-effort temp cleanup
      }
    }
  }

  // ---- advertised contract: timeoutSeconds declared and required ----
  // ScriptTools.Invoke (the exec bridge) branches on the DECLARATION to decide
  // whether an inherited nested budget is injected or stripped; a required-but-
  // undeclared contract made nested calls to these tools fail MissingParameter
  // even when the caller stated the budget (sessions 851d… and the definition
  // sweep that followed).

  [Fact]
  public void SkillRegistryTool_DeclaresTimeoutSeconds_AndRequiresIt()
  {
    using SkillRegistryServiceHarness h = MakeRegistryHarness();
    ToolDefinition d = h.Tool.Definition;
    Assert.Contains(d.Parameters, p => p.Name == ToolTimeout.ParameterName
        && p.Type == ToolParameterType.WholeNumber && p.Minimum == 1);
    Assert.Contains(ToolTimeout.ParameterName, d.RequiredParameters);
  }

  [Fact]
  public void SkillSearchTool_DeclaresTimeoutSeconds_AndRequiresIt()
  {
    SkillSearchTool tool = MakeSearchTool(new FakeSkillsSh().AsAccess());
    ToolDefinition d = tool.Definition;
    Assert.Contains(d.Parameters, p => p.Name == ToolTimeout.ParameterName
        && p.Type == ToolParameterType.WholeNumber && p.Minimum == 1);
    Assert.Contains(ToolTimeout.ParameterName, d.RequiredParameters);
  }
}
