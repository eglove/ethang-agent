using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Tests;

/// <summary>Which grammar a cell's text is coloured with: the language is read from the text,
///     so prose, JSON, SQL, markup, C#, and YAML each get their own grammar and anything else
///     stays plain.</summary>
public sealed class CellLanguageTests
{
  [Theory]
  [InlineData("# Heading\n\nSome prose.", "md")]
  [InlineData("Intro line\n\n```csharp\nvar x = 1;\n```\n", "md")]
  [InlineData("See [the docs](https://example.com) for more.", "md")]
  [InlineData(/*lang=json,strict*/ "{\"key\": \"value\", \"n\": 1}", "json")]
  [InlineData("[1, 2, 3]", "json")]
  [InlineData("<!DOCTYPE html><html><body>hi</body></html>", "html")]
  [InlineData("<html><body>hi</body></html>", "html")]
  [InlineData("<note><to>you</to></note>", "xml")]
  [InlineData("SELECT id, name FROM agents WHERE id = 'a1'", "sql")]
  [InlineData("  with recent as (select 1) select * from recent", "sql")]
  [InlineData("using System;\n\nnamespace Demo;\n\npublic class Thing { }", "cs")]
  [InlineData("name: eThang\nversion: 1.2.3\npaths:\n  - src\n  - tests", "yaml")]
  [InlineData("The quick brown fox jumps over the lazy dog.", null)]
  [InlineData("", null)]
  [InlineData("   \n  ", null)]
  [InlineData("#region Demo\nvar x = 1;", null)]
  public void Detect_ReadsTheLanguageFromTheText(string text, string? expected) =>
      Assert.Equal(expected, CellLanguage.Detect(text));

  [Fact]
  public void Detect_WhenJsonIsMalformed_FallsThroughToTheOtherLanguages() =>
      Assert.Null(CellLanguage.Detect("{not json at all"));

  [Fact]
  public void Detect_RejectsANullText() =>
      _ = Assert.Throws<ArgumentNullException>(() => CellLanguage.Detect(null!));

  [Theory]
  [InlineData("md", "Markdown")]
  [InlineData("json", "JSON")]
  [InlineData("sql", "SQL")]
  [InlineData("html", "HTML")]
  [InlineData("xml", "XML")]
  [InlineData("cs", "C#")]
  [InlineData("yaml", "YAML")]
  [InlineData(null, "plain text")]
  public void DisplayName_NamesEachLanguage(string? extension, string expected) =>
      Assert.Equal(expected, CellLanguage.DisplayName(extension));
}
