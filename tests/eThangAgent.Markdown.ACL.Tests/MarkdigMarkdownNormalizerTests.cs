namespace eThangAgent.Markdown.ACL.Tests;

/// <summary>Integration tests against the real Markdig pipeline: each case pins the normalized
///     form of one construct, and every case is also checked for idempotence because
///     normalization claims that normalizing its own output changes nothing.</summary>
public class MarkdigMarkdownNormalizerTests
{
  private static readonly MarkdigMarkdownNormalizer Normalizer = new();

  private static void AssertNormalizes(string markdown, string expected)
  {
    string once = Normalizer.Normalize(markdown);
    Assert.Equal(expected, once);
    Assert.Equal(once, Normalizer.Normalize(once));
  }

  // ---- block separation ----

  [Fact]
  public void AdjacentBlocks_AreSeparatedByOneBlankLine() =>
      AssertNormalizes("# H\ntext\n", "# H\n\ntext\n");

  [Fact]
  public void BlankLineRuns_CollapseToOne() =>
      AssertNormalizes("A\n\n\n\nB\n", "A\n\nB\n");

  [Fact]
  public void ThematicBreak_IsFollowedByOneBlankLine() =>
      AssertNormalizes("a\n\n---\n\nb\n", "a\n\n---\n\nb\n");

  [Fact]
  public void HtmlBlock_KeepsItsBlankLineSeparator() =>
      AssertNormalizes("<div>raw</div>\n\ntext\n", "<div>raw</div>\n\ntext\n");

  // ---- trailing newline and line endings ----

  [Fact]
  public void Output_EndsWithExactlyOneNewline() =>
      Assert.Equal("A\n", Normalizer.Normalize("A"));

  [Fact]
  public void Crlf_BecomesLf() =>
      AssertNormalizes("# T\r\n\r\nbody\r\n", "# T\n\nbody\n");

  [Theory]
  [InlineData("")]
  [InlineData("   \n\n  \n")]
  public void BlankInput_NormalizesToEmpty(string markdown) =>
      Assert.Equal(string.Empty, Normalizer.Normalize(markdown));

  // ---- headings ----

  [Fact]
  public void SetextHeadings_BecomeAtx() =>
      AssertNormalizes("Title\n=====\n\nSub\n---\n", "# Title\n\n## Sub\n");

  // ---- lists ----

  [Fact]
  public void UnorderedList_MarkersAreCanonical() =>
      AssertNormalizes("* a\n* b\n", "- a\n- b\n");

  [Fact]
  public void NestedList_IndentsWithTwoSpaces() =>
      AssertNormalizes("* p\n\t* c1\n\t* c2\n", "- p\n  - c1\n  - c2\n");

  [Fact]
  public void OrderedList_IsRenumbered() =>
      AssertNormalizes("1. a\n1. b\n", "1. a\n2. b\n");

  [Fact]
  public void TaskList_KeepsCheckboxState() =>
      AssertNormalizes("- [ ] wait\n- [x] ship\n", "- [ ] wait\n- [X] ship\n");

  // ---- code ----

  [Fact]
  public void FencedCode_KeepsLanguage() =>
      AssertNormalizes("```csharp\nvar x = 1;\n```\n", "```csharp\nvar x = 1;\n```\n");

  [Fact]
  public void UnclosedFence_IsClosed() =>
      AssertNormalizes("```csharp\nvar x = 1;\n", "```csharp\nvar x = 1;\n```\n");

  // ---- tables ----

  [Fact]
  public void PipeTable_DividerRowIsAligned() =>
      AssertNormalizes("| a | b |\n|---|---|\n| 1 | 2 |\n", "| a | b |\n| --- | --- |\n| 1 | 2 |\n");

  [Fact]
  public void PipeTable_KeepsColumnAlignment() =>
      AssertNormalizes("| L | C | R |\n| :--- | :---: | ---: |\n| 1 | 2 | 3 |\n",
          "| L | C | R |\n| :--- | :---: | ---: |\n| 1 | 2 | 3 |\n");

  [Fact]
  public void GridTable_BecomesPipeTable() =>
      AssertNormalizes("+---+---+\n| a | b |\n+===+===+\n| 1 | 2 |\n+---+---+\n",
          "| a | b |\n| --- | --- |\n| 1 | 2 |\n");

  // ---- frontmatter ----

  [Fact]
  public void FrontMatter_KeepsDelimitersAndBody() =>
      AssertNormalizes("---\ntitle: T\na: true\n---\n\nBody\n", "---\ntitle: T\na: true\n---\n\nBody\n");

  [Fact]
  public void FrontMatter_Alone_KeepsDelimiters() =>
      AssertNormalizes("---\ntitle: T\n---\n", "---\ntitle: T\n---\n");

  // ---- quotes and inline ----

  [Fact]
  public void AlertBlockquote_KeepsItsMarker() =>
      AssertNormalizes("> [!WARNING]\n> be careful\n", "> [!WARNING]\n> be careful\n");

  [Fact]
  public void InlineMarkup_IsPreserved() =>
      AssertNormalizes("Some **bold**, `code`, ~~gone~~ and [link](https://x.com).\n",
          "Some **bold**, `code`, ~~gone~~ and [link](https://x.com).\n");

  [Fact]
  public void EmojiShortcode_IsNotRewritten() =>
      AssertNormalizes("hello :smile: world\n", "hello :smile: world\n");

  // ---- whole document ----

  [Fact]
  public void RealDocument_IsStable()
  {
    const string Markdown =
        "# Title\n\nIntro with **bold** and `code`.\n\n## Section\n\n- a\n- b\n  - b1\n\n" +
        "| k | v |\n|---|---|\n| 1 | 2 |\n\n```ts\nconst x = 1;\n```\n\n> [!NOTE]\n> quoted\n\n" +
        "1. one\n2. two\n\n- [ ] todo\n- [x] done\n";
    string expected = Markdown.Replace("|---|---|", "| --- | --- |", StringComparison.Ordinal)
        .Replace("- [x] done", "- [X] done", StringComparison.Ordinal);
    AssertNormalizes(Markdown, expected);
  }
}
