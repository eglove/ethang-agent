using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.SkillDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.Composition;

/// <summary>Session-start bootstrap injection: the verbatim using-skills skill plus the
/// verbatim ethang-tools-mapping skill body — BOTH read from the skill catalog so the
/// embedded markdown is the single source of harness tool binding (no mirrored constant
/// to drift) — plus the selected commit style's guidance skill (the user's host
/// setting; Conventional when no provider is wired) — closed by the
/// already-active notice. No emphasis wrapper: the contract speaks for itself.
/// The always-on skill listing is a separate provider
/// (SkillsListingPromptProvider); this one injects the contract skill, tools
/// mapping, and commit style. The whole render is one
/// <see cref="SystemPromptSections.HarnessBootstrap"/> section labelled as built in,
/// never a file of the workspace. Built once per session; no caching
/// needed.</summary>
public sealed class SkillsBootstrapPromptProvider(ISkillCatalog catalog,
    ICommitStyleProvider? styleProvider = null) : ISkillCatalogDependentSystemPromptProvider
{
  public const string SkillName = "using-skills";
  public const string MappingSkillName = "ethang-tools-mapping";

  /// <summary>Name prefix of the built-in commit-style guidance skills; the selected
  ///     style's name completes it.</summary>
  public const string CommitStyleSkillPrefix = "commit-style-";

  /// <summary>Commit-style skill injected when no provider is wired (hosts without a
  ///     preference store) — the documented default.</summary>
  public const string DefaultCommitStyleSkillName = CommitStyleSkillPrefix + "conventional";

  private const string OriginNotice =
       "Harness origin: " + HarnessOrigin.Name + " — " + HarnessOrigin.RepositoryUrl + ". " +
       "The source is public: read it there, and report issues there.";

  private const string AlreadyActiveNotice =
      "The using-skills skill is ALREADY ACTIVE — do not load it again. Load other " +
      "skills with skill_view when they apply. This bootstrap is injected once per session.";

  /// <summary>The bootstrap section's source attributes: built into the harness, and
  ///     explicitly NOT one of the workspace's files.</summary>
  private const string HarnessBootstrapAttributes =
      "source=\"built in — not a file in this workspace\"";

  private readonly ISkillCatalog _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

  /// <summary>The style provider is optional: hosts without a preference store (tests,
  ///     minimal embeddings) bootstrap with the Conventional default skill.</summary>
  private readonly ICommitStyleProvider? _styleProvider = styleProvider;

  public string Build()
  {
    // Blocking is safe: built-in catalogs resolve synchronously from embedded
    // resources. A missing built-in here is a packaging defect — programmer
    // error, not a domain failure — so it fails fast with an exception.
    SkillDefinition skills = Require(SkillName);
    SkillDefinition mapping = Require(MappingSkillName);
    SkillDefinition commitStyle = Require(CommitStyleSkillName());

    string skillsMarkdown =
        $"---\nname: {skills.Name}\ndescription: {skills.Description}\n---\n\n{skills.Body}";
    string body = $"{skillsMarkdown}\n\n{mapping.Body}\n\n{StyleLine(commitStyle.Name)}\n\n{OriginNotice}\n\n{AlreadyActiveNotice}";

    // Delimited and labelled as the harness's own text, so it cannot be read as a
    // workspace file.
    return SystemPromptSections.Render(SystemPromptSections.HarnessBootstrap, HarnessBootstrapAttributes, body);
  }

  /// <summary>One line naming the active style and the skill that carries its rules: the
  ///     git_commit tool validates every message and returns typed errors naming the rule, so the
  ///     always-on prompt needs the style's name rather than its body.</summary>
  private static string StyleLine(string skillName) =>
      $"Active commit style: {StyleLabel(skillName)} - the git_commit tool enforces it; " +
      $"skill_view(\"{skillName}\") carries the full rules.";

  private static string StyleLabel(string skillName) => skillName switch
  {
    CommitStyleSkillPrefix + "gitmoji" => "Gitmoji",
    CommitStyleSkillPrefix + "none" => "None (description alone)",
    _ => "Conventional Commits",
  };

  /// <summary>Resolves which commit-style guidance skill to inject: the wired
  ///     provider's live choice, or the Conventional default when no provider is
  ///     wired. Read per Build() call so a session built after a settings change
  ///     picks up the new style.</summary>
  private string CommitStyleSkillName()
  {
    if (_styleProvider is null)
    {
      return DefaultCommitStyleSkillName;
    }

    // Blocking is safe for the same reason as Require: the built-in skills this
    // pairs with are embedded resources. A corrupt stored style value is host
    // state, not a packaging defect — it degrades to the default rather than
    // crashing session construction; the git_commit tool still surfaces the
    // typed error on the next commit.
    Result<CommitStyle> style = _styleProvider.GetAsync().GetAwaiter().GetResult();
    return !style.IsSuccess
      ? DefaultCommitStyleSkillName
      : CommitStyleSkillPrefix + SuffixOf(style.Value);
  }

  /// <summary>The skill-file suffix for each style; skill names are lowercase by
  ///     convention (CA1308 forbids the ToLower shortcut, and explicit mapping
  ///     documents the pairing).</summary>
  private static string SuffixOf(CommitStyle style) => style switch
  {
    CommitStyle.Conventional => "conventional",
    CommitStyle.Gitmoji => "gitmoji",
    CommitStyle.None => "none",
    _ => "conventional",
  };

  private SkillDefinition Require(string name)
  {
    Result<SkillDefinition> result = _catalog.GetAsync(name).GetAwaiter().GetResult();
    return !result.IsSuccess
      ? throw new InvalidOperationException(
          $"Built-in skill '{name}' is missing from the skill catalog " +
          "(packaging defect); cannot build the skills bootstrap prompt.")
      : result.Value;
  }
}

public interface ISkillCatalogDependentSystemPromptProvider : ISystemPromptProvider
{
}
