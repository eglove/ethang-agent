using Markdig.Renderers.Normalize;
using Markdig.Syntax;

namespace eThangAgent.Markdown.ACL;

/// <summary>Renders an HTML block followed by a blank line. Markdig's normalize renderer writes
///     the block's raw lines and no separator, so the following paragraph lands on the line
///     directly after the block - and an HTML block runs until a blank line, so that paragraph
///     would be swallowed into it.</summary>
internal sealed class HtmlBlockSpacingRenderer : NormalizeObjectRenderer<HtmlBlock>
{
  protected override void Write(NormalizeRenderer renderer, HtmlBlock obj)
  {
    ArgumentNullException.ThrowIfNull(renderer);
    ArgumentNullException.ThrowIfNull(obj);

    _ = renderer.WriteLeafRawLines(obj, writeEndOfLines: true);
    renderer.FinishBlock(emptyLine: false);
  }
}
