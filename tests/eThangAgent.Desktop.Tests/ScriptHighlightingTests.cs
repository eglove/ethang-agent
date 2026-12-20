using eThangAgent.Desktop.Views;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace eThangAgent.Desktop.Tests;

/// <summary>The script editor's highlighting is TextMate's own C# grammar: the language id the
///     view asks for resolves to a scope the grammar set loads, and the grammar tokenizes a
///     workflow script into the distinct scopes a reader sees as distinct colours.</summary>
public sealed class ScriptHighlightingTests
{
  [Fact]
  public void TheCSharpLanguageId_ResolvesToALoadableGrammar()
  {
    RegistryOptions options = new(ThemeName.DarkPlus);

    string? scope = options.GetScopeByLanguageId("csharp");

    Assert.Equal("source.cs", scope);
    Assert.NotNull(new Registry(options).LoadGrammar(scope));
  }

  [Fact]
  public void TheCSharpGrammar_TokenizesAScriptIntoDistinctScopes()
  {
    RegistryOptions options = new(ThemeName.DarkPlus);
    IGrammar grammar = new Registry(options).LoadGrammar("source.cs");

    ITokenizeLineResult line = grammar.TokenizeLine(
        "var first = Workflow.Step(\"set_one\", () => \"hello\");");

    string[] scopes =
    [
      .. line.Tokens
          .SelectMany(token => token.Scopes)
          .Distinct(StringComparer.Ordinal),
    ];
    Assert.Contains("storage.type.var.cs", scopes);
    Assert.Contains("string.quoted.double.cs", scopes);
    Assert.Contains("keyword.operator.arrow.cs", scopes);
  }

  [Theory]
  [InlineData("md")]
  [InlineData("json")]
  [InlineData("sql")]
  [InlineData("html")]
  [InlineData("xml")]
  [InlineData("cs")]
  [InlineData("yaml")]
  public void EveryLanguageACellIsColouredWith_ResolvesToALoadableGrammar(string extension)
  {
    RegistryOptions options = new(ThemeName.DarkPlus);

    string scope = ScriptHighlighting.ScopeFor(extension);

    Assert.NotEmpty(scope);
    Assert.NotNull(new Registry(options).LoadGrammar(scope));
  }
}
