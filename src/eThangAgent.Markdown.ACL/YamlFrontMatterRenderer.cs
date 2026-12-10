using Markdig.Extensions.Yaml;
using Markdig.Renderers.Normalize;

namespace eThangAgent.Markdown.ACL;

/// <summary>Renders YAML frontmatter as a <c>---</c>-delimited block. Markdig's normalize
///     renderer has no frontmatter renderer, so without this the frontmatter is emitted as an
///     indented code block and loses its delimiters.</summary>
internal sealed class YamlFrontMatterRenderer : NormalizeObjectRenderer<YamlFrontMatterBlock>
{
  protected override void Write(NormalizeRenderer renderer, YamlFrontMatterBlock obj)
  {
    ArgumentNullException.ThrowIfNull(renderer);
    ArgumentNullException.ThrowIfNull(obj);

    _ = renderer.WriteLine("---");
    for (int i = 0; i < obj.Lines.Count; i++)
    {
      _ = renderer.WriteLine(obj.Lines.Lines[i].Slice.ToString());
    }

    _ = renderer.WriteLine("---");
    renderer.FinishBlock(emptyLine: false);
  }
}
