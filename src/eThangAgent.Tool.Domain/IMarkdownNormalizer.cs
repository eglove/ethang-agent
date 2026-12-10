namespace eThangAgent.ToolDomain;

/// <summary>Rewrites markdown source into canonical, well-formed markdown: blocks separated by
///     one blank line, canonical list markers and indentation, pipe tables with aligned divider
///     rows, YAML frontmatter delimited by <c>---</c>, and every fenced code block closed.
///     Normalization is total (any string is a valid input) and idempotent (normalizing its own
///     output changes nothing).</summary>
public interface IMarkdownNormalizer
{
  string Normalize(string markdown);
}
