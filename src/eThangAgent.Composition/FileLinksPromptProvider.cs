using eThangAgent.ModelDomain;

namespace eThangAgent.Composition;

/// <summary>Static, always-present guidance on linking a file the reader should look at: a
///     markdown link whose target is a workspace-relative path opens that file in the
///     workspace's Files tab, and a <c>#L</c> fragment lands on a line.
///     <para>RIDES EVERY REQUEST, root and children alike, so a model that names a file knows
///     the one form that turns the name into a link.</para></summary>
public sealed class FileLinksPromptProvider : ISystemPromptProvider
{
  /// <summary>The guidance text, naming the link form and where it opens.</summary>
  public const string Guidance =
      "Your answer is rendered as markdown, and a link whose target is a workspace-relative " +
      "path opens that file in the workspace's Files tab: [Program.cs](src/Program.cs) opens " +
      "the file, and [the retry loop](src/RunLoop.cs#L142) lands on line 142. Use that form " +
      "when you name a file the reader should look at. An http(s) link opens in the browser.";

  public string Build() => Guidance;
}
