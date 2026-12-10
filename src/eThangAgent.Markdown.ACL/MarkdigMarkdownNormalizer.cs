using eThangAgent.ToolDomain;
using Markdig;
using Markdig.Parsers;
using Markdig.Renderers.Normalize;
using Markdig.Syntax;
using NormalizeCodeBlockRenderer = Markdig.Renderers.Normalize.CodeBlockRenderer;
using NormalizeHtmlBlockRenderer = Markdig.Renderers.Normalize.HtmlBlockRenderer;

namespace eThangAgent.Markdown.ACL;

/// <summary>Markdig-backed <see cref="IMarkdownNormalizer"/>: parses markdown into Markdig's
///     syntax tree and re-renders that tree through Markdig's normalize renderer, so the result
///     is regenerated from structure instead of copied from source. The pipeline enables
///     frontmatter, task lists, pipe and grid tables, emphasis extras, CJK emphasis and
///     autolinks; every extension enabled here has a markdown renderer for its nodes, so no
///     parsed construct is dropped from the output.</summary>
public sealed class MarkdigMarkdownNormalizer : IMarkdownNormalizer
{
  private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
      .UseYamlFrontMatter()
      .UseTaskLists()
      .UsePipeTables()
      .UseGridTables()
      .UseEmphasisExtras()
      .UseCjkFriendlyEmphasis()
      .UseAutoLinks()
      .Build();

  private static readonly NormalizeOptions Options = new()
  {
    ListItemCharacter = '-',
    ExpandAutoLinks = false,
    EmptyLineAfterThematicBreak = false,
  };

  public string Normalize(string markdown)
  {
    ArgumentNullException.ThrowIfNull(markdown);

    MarkdownDocument document = MarkdownParser.Parse(markdown, Pipeline);
    CloseUnclosedFences(document);

    using StringWriter writer = new();
    NormalizeRenderer renderer = new(writer, Options);
    _ = renderer.ObjectRenderers.InsertBefore<NormalizeCodeBlockRenderer>(new YamlFrontMatterRenderer());
    _ = renderer.ObjectRenderers.InsertBefore<NormalizeHtmlBlockRenderer>(new HtmlBlockSpacingRenderer());
    Pipeline.Setup(renderer);
    _ = renderer.Render(document);
    writer.Flush();

    string text = writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
    return text.Length == 0 ? string.Empty : text + "\n";
  }

  /// <summary>Markdig's normalize renderer sizes a code fence to the SHORTER of the opening and
  ///     closing fence widths, and a block whose closing fence is missing has a closing width of
  ///     zero - so an unclosed fence renders with no fence at all and its content becomes prose.
  ///     Giving such a block the opening width makes the renderer close it.</summary>
  private static void CloseUnclosedFences(MarkdownDocument document)
  {
    foreach (FencedCodeBlock block in document.Descendants<FencedCodeBlock>())
    {
      if (block.ClosingFencedCharCount == 0)
      {
        block.ClosingFencedCharCount = block.OpeningFencedCharCount;
      }
    }
  }
}
