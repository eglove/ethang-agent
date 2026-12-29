namespace eThangAgent.ToolDomain.Tests;

/// <summary>The parse hints for recurring string-literal mistakes: an unrecognised escape, a
///     string left open at a line break, and a stray character outside a string each get one
///     actionable hint on the offending line.</summary>
public class ExecParseHintsExtraTests
{
  [Fact]
  public void UnrecognizedEscape_ExplainsEscaping()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze("return \"a\\q\";", [new ExecParseError(1, 1, "Unrecognized escape sequence")]);

    Assert.Contains(hints, h => h.Contains("escape", StringComparison.OrdinalIgnoreCase) && h.Contains("line 1", StringComparison.Ordinal));
  }

  [Fact]
  public void NewlineInConstant_ExplainsUnterminatedString()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze("return \"a;", [new ExecParseError(2, 1, "Newline in constant")]);

    Assert.Contains(hints, h => h.Contains("line 2", StringComparison.Ordinal) && h.Contains("left open", StringComparison.Ordinal));
  }

  [Fact]
  public void UnexpectedCharacter_ExplainsStrayQuote()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze("return x\";", [new ExecParseError(3, 1, "Unexpected character")]);

    Assert.Contains(hints, h => h.Contains("line 3", StringComparison.Ordinal) && h.Contains("stray", StringComparison.OrdinalIgnoreCase));
  }

  [Fact]
  public void RepeatedKindOnSameLine_EmitsOneHint()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze("x",
        [new ExecParseError(1, 1, "Unrecognized escape sequence"), new ExecParseError(1, 5, "Unrecognized escape sequence")]);

    _ = Assert.Single(hints, h => h.Contains("escape", StringComparison.OrdinalIgnoreCase));
  }

  [Fact]
  public void UnrelatedError_AddsNoLiteralHint()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze("x", [new ExecParseError(1, 1, "Some other compiler error")]);

    Assert.Empty(hints);
  }
}
