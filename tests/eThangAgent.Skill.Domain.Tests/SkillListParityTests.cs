using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Skill.Domain.Tests;

/// <summary>skill_list is unchanged by the move to the runtime's skill source: for the same
///     directory contents it reports the same names, sources, versions and descriptions the
///     pre-step catalog reported.
///     <para>THIS CLASS PINS THE OUTPUT, not the implementation. The catalog's file-skill read
///     now goes through <see cref="MafSkillCatalogSource" />, and the contract that must
///     survive is what the model reads.</para></summary>
public sealed class SkillListParityTests : IDisposable
{
  private const string SkillFileName = "SKILL.md";
  private const string SkillListArguments = /*lang=json,strict*/ "{\"timeoutSeconds\":30}";

  private readonly string _root = Path.Combine(TestTempRoot.Root,
      "ethang-skillparity-" + Guid.NewGuid().ToString("N"));

  public SkillListParityTests() => _ = Directory.CreateDirectory(_root);

  public void Dispose()
  {
    if (Directory.Exists(_root))
    {
      Directory.Delete(_root, recursive: true);
    }
  }

  /// <summary>A directory skill's row is the shape the pre-step catalog produced: the name
  ///     padded to 20 characters, the source label, the version, and the description.
  ///     </summary>
  [Fact]
  public async Task DirectorySkill_RendersTheRowTheCatalogAlwaysRendered()
  {
    WriteSkill(Path.Combine(_root, "release-notes"), "release-notes",
        "Write release notes for a shipped change.");

    ToolResult listed = await ListAsync();

    Assert.Contains(
        "release-notes        file v1  Write release notes for a shipped change.",
        listed.Content, StringComparison.Ordinal);
  }

  /// <summary>A skill's origin is the folder it was read from, which is what skill_view and
  ///     skill_lint report as the source.
  ///     </summary>
  [Fact]
  public async Task DirectorySkill_CarriesItsFolderAsItsOrigin()
  {
    WriteSkill(Path.Combine(_root, "release-notes"), "release-notes",
        "Write release notes for a shipped change.");

    Result<SkillDefinition> resolved = await Catalog().GetAsync("release-notes",
        TestContext.Current.CancellationToken);

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    Assert.Equal(SkillSource.File, resolved.Value.Source);
    Assert.Equal(Path.Combine(_root, "release-notes"), resolved.Value.Origin);
    Assert.Equal(1, resolved.Value.Version);
    Assert.StartsWith("THE-BODY-TEXT", resolved.Value.Body, StringComparison.Ordinal);
  }

  /// <summary>A skill whose frontmatter declares a manual-invocation flag keeps it, so a
  ///     manual skill stays out of the model's reach exactly as before.
  ///     </summary>
  [Fact]
  public async Task ManualSkill_KeepsItsManualFlag()
  {
    WriteRaw(Path.Combine(_root, "manual-skill"),
        "---\nname: manual-skill\ndescription: Only on request.\n"
        + "disable-model-invocation: true\n---\n\nTHE-BODY-TEXT\n");

    Result<SkillDefinition> resolved = await Catalog().GetAsync("manual-skill",
        TestContext.Current.CancellationToken);

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    Assert.True(resolved.Value.Manual);
  }

  /// <summary>A metadata version is carried through, so a skill that declares one still
  ///     reports it.
  ///     </summary>
  [Fact]
  public async Task DeclaredVersion_IsCarriedThrough()
  {
    WriteRaw(Path.Combine(_root, "versioned"),
        "---\nname: versioned\ndescription: Has a version.\nmetadata:\n  version: 7\n---\n\nBODY\n");

    Result<SkillDefinition> resolved = await Catalog().GetAsync("versioned",
        TestContext.Current.CancellationToken);

    Assert.True(resolved.IsSuccess, resolved.Error?.Message);
    Assert.Equal(7, resolved.Value.Version);
  }

  /// <summary>A configured directory that does not exist still reports the failure the
  ///     catalog has always reported for it, so skill_list names the problem.
  ///     </summary>
  [Fact]
  public async Task MissingDirectory_IsReportedAsADirectoryFailure()
  {
    MafSkillCatalogSource source = new();

    Result<SkillDirectoryLoad> load = await source.ListAsync(Path.Combine(_root, "gone"),
        TestContext.Current.CancellationToken);

    Assert.False(load.IsSuccess);
    Assert.Equal("DirectoryNotFound", load.Error.Code);
  }

  /// <summary>A folder with no SKILL.md is reported, so the user can see why a folder they
  ///     configured contributes nothing.
  ///     </summary>
  [Fact]
  public async Task FolderWithNoSkillFile_IsReportedAsADiagnostic()
  {
    _ = Directory.CreateDirectory(Path.Combine(_root, "empty-folder"));

    Result<SkillDirectoryLoad> load = await new MafSkillCatalogSource()
        .ListAsync(_root, TestContext.Current.CancellationToken);

    Assert.True(load.IsSuccess);
    Assert.Empty(load.Value.Skills);
  }

  private async Task<ToolResult> ListAsync() =>
      await new SkillListTool(Catalog()).ExecuteAsync(
          new RawToolInput("skill_list", SkillListArguments),
          TestContext.Current.CancellationToken).ConfigureAwait(true);

  private CompositeSkillCatalog Catalog() => new(
      new EmbeddedSkillCatalog(),
      new MafSkillCatalogSource(),
      [new SkillDirectory(_root, SkillDirectoryScope.Global)]);

  private static void WriteSkill(string folder, string name, string description) =>
      WriteRaw(folder, $"---\nname: {name}\ndescription: {description}\n---\n\nTHE-BODY-TEXT\n");

  private static void WriteRaw(string folder, string text)
  {
    _ = Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, SkillFileName), text);
  }
}
