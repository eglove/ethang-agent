using eThangAgent.ToolDomain;

namespace eThangAgent.Tool.Domain.Tests;

public class ExecParseHintsTests
{
  [Fact]
  public void Four_Or_More_Quotes_Produce_Delimiter_Conflict_Hint()
  {
    string program = "var s = " + new string('"', 4) + "done" + new string('"', 4) + ";";
    IReadOnlyList<string> hints = ExecParseHints.Analyze(program);
    Assert.Contains(hints, h => h.Contains("3 quote", StringComparison.Ordinal));
  }

  [Fact]
  public void Opening_Delimiter_With_Content_On_The_Same_Line_Produces_Opening_Hint()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze("var s = \"\"\"broken");
    Assert.Contains(hints, h => h.Contains("followed by a newline", StringComparison.Ordinal));
  }

  [Fact]
  public void Closing_Delimiter_Not_At_Line_Start_Produces_Closing_Hint()
  {
    const string program = "var s = \"\"\"\ntext\n    \"\"\"";
    IReadOnlyList<string> hints = ExecParseHints.Analyze(program);
    Assert.Contains(hints, h => h.Contains("start its own line", StringComparison.Ordinal));
  }

  [Fact]
  public void ANameThatDoesNotExist_NamesTheScriptSurface()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze(
        "var x = Read(\"a\");",
        [new ExecParseError(1, 9, "The name 'Read' does not exist in the current context")]);

    Assert.Contains(hints, h => h.Contains("Tools.Invoke", StringComparison.Ordinal));
    Assert.Contains(hints, h => h.Contains("Output(value)", StringComparison.Ordinal));
  }

  [Fact]
  public void AClassWrapperThatHidesTheScriptGlobals_GetsTheTopLevelHintOnce()
  {
    ExecParseError[] errors =
    [
      new(8, 9, "An object reference is required for the non-static field, method, or property 'ScriptGlobals.Tools'"),
      new(9, 9, "An object reference is required for the non-static field, method, or property 'ScriptGlobals.Output'"),
    ];

    IReadOnlyList<string> hints = ExecParseHints.Analyze(
        "public class Program { static void Main() { Tools.List(); } }", errors);

    Assert.Equal(1, hints.Count(h => h.Contains("top-level statements", StringComparison.Ordinal)));
    Assert.Contains(hints, h => h.Contains("hint (line 8)", StringComparison.Ordinal));
  }

  [Fact]
  public void AnUnrelatedDiagnostic_AddsNoSurfaceHint()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze(
        "var x = 1;",
        [new ExecParseError(1, 1, "A query body must end with a select clause or a group clause")]);

    Assert.Empty(hints);
  }

  [Fact]
  public void Clean_Program_Produces_No_Hints() =>
      Assert.Empty(ExecParseHints.Analyze("var x = 1;\nreturn x;"));

  [Fact]
  public void Wellformed_Raw_String_Produces_No_Hints()
  {
    const string program = "var s = \"\"\"\nline one\n\"\"\";";
    Assert.Empty(ExecParseHints.Analyze(program));
  }

  // Issue #260: the hints named the DIAGNOSIS but never the REMEDY, so a model that
  // hit a raw-string parse failure rediscovered the write tool's `lines` parameter
  // from scratch. Every delimiter hint must now name the remedy alongside the rule.
  [Fact]
  public void Delimiter_Conflict_Hint_Names_The_Lines_Remedy()
  {
    string program = "var s = " + new string('"', 4) + "done" + new string('"', 4) + ";";
    IReadOnlyList<string> hints = ExecParseHints.Analyze(program);
    Assert.Contains(hints, h => h.Contains("`lines`", StringComparison.Ordinal) && h.Contains("write tool", StringComparison.Ordinal));
  }

  [Fact]
  public void Opening_Delimiter_Hint_Names_The_Lines_Remedy()
  {
    IReadOnlyList<string> hints = ExecParseHints.Analyze("var s = \"\"\"broken");
    Assert.Contains(hints, h => h.Contains("followed by a newline", StringComparison.Ordinal) && h.Contains("`lines`", StringComparison.Ordinal));
  }

  [Fact]
  public void Closing_Delimiter_Hint_Names_The_Lines_Remedy()
  {
    const string program = "var s = \"\"\"\ntext\n    \"\"\"";
    IReadOnlyList<string> hints = ExecParseHints.Analyze(program);
    Assert.Contains(hints, h => h.Contains("start its own line", StringComparison.Ordinal) && h.Contains("`lines`", StringComparison.Ordinal));
  }

  // The remedy must be the tool-domain primitive, not the in-script array-join
  // workaround the hints used to prescribe (issue #260's whole point).
  [Fact]
  public void Hints_Do_Not_Prescribe_The_InScript_Array_Workaround()
  {
    string program = "var s = " + new string('"', 4) + "done" + new string('"', 4) + ";";
    IReadOnlyList<string> hints = ExecParseHints.Analyze(program);
    Assert.DoesNotContain(hints, h => h.Contains("string array joined with newlines", StringComparison.Ordinal));
  }

  // A reserved keyword used as a variable name makes Roslyn cascade into 'The name var does
  // not exist' - the surface hint then taught a model that `var` was banned, and it wrote
  // explicit types for the rest of the session. The keyword must be named, not the surface.
  [Fact]
  public void KeywordAsVariableName_NamesTheKeyword_AndSuppressesTheSurfaceHint()
  {
    ExecParseError[] errors =
    [
      new ExecParseError(1, 9, "Invalid expression term '='"),
      new ExecParseError(2, 19, "Invalid expression term 'out'"),
      new ExecParseError(1, 1, "The name 'var' does not exist in the current context"),
    ];
    IReadOnlyList<string> hints = ExecParseHints.Analyze("var out = Shell(\"git\", \"status\");\nOutput(out.Stdout);", errors);

    Assert.Contains(hints, h => h.Contains("'out' is a C# keyword", StringComparison.Ordinal));
    Assert.DoesNotContain(hints, h => h.Contains("top-level members", StringComparison.Ordinal));
  }

  [Fact]
  public void KeywordNotAvailableDiagnostic_NamesTheKeyword()
  {
    ExecParseError[] errors =
    [
      new ExecParseError(1, 8, "Invalid token 'base' in a member declaration"),
      new ExecParseError(1, 8, "Keyword 'base' is not available in the current context"),
    ];
    IReadOnlyList<string> hints = ExecParseHints.Analyze("string base = \"https://example.com/\";", errors);

    Assert.Contains(hints, h => h.Contains("'base' is a C# keyword", StringComparison.Ordinal));
    Assert.DoesNotContain(hints, h => h.Contains("top-level members", StringComparison.Ordinal));
  }

  [Fact]
  public void SyntaxErrorCascade_DoesNotEmitTheSurfaceHint()
  {
    ExecParseError[] errors =
    [
      new ExecParseError(4, 35, "Syntax error, ',' expected"),
      new ExecParseError(4, 35, "The name 'url' does not exist in the current context"),
    ];
    IReadOnlyList<string> hints = ExecParseHints.Analyze("var x = 1;", errors);

    Assert.DoesNotContain(hints, h => h.Contains("top-level members", StringComparison.Ordinal));
  }

  [Fact]
  public void ShellResultDiagnostic_NamesTheShellResultMembers()
  {
    ExecParseError[] errors =
    [
      new ExecParseError(1, 14, "Cannot implicitly convert type 'eThangAgent.Roslyn.ACL.ShellResult' to 'string'"),
    ];
    IReadOnlyList<string> hints = ExecParseHints.Analyze("string res = Shell(\"git\", \"status\");", errors);

    Assert.Contains(hints, h => h.Contains("r.Stdout", StringComparison.Ordinal) && h.Contains("r.ExitCode", StringComparison.Ordinal));
    Assert.DoesNotContain(hints, h => h.Contains("top-level members", StringComparison.Ordinal));
  }

  [Fact]
  public void MissingNamespaceDiagnostic_DoesNotEmitTheSurfaceHint()
  {
    ExecParseError[] errors =
    [
      new ExecParseError(1, 14, "The type or namespace name 'Web' does not exist in the namespace 'System'"),
      new ExecParseError(12, 28, "The name 'HttpUtility' does not exist in the current context"),
    ];
    IReadOnlyList<string> hints = ExecParseHints.Analyze("using System.Web;", errors);

    Assert.DoesNotContain(hints, h => h.Contains("top-level members", StringComparison.Ordinal));
  }
}
