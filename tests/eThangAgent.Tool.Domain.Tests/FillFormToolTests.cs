using eThangAgent.SharedKernel;

// JSON002 fires only in the format/IDE host; the fixtures below are deliberately JSON -
// they are the arguments the parser is given, and the pragma pair is the repo's named pattern.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.ToolDomain.Tests;

/// <summary>fill_form's contract: the action parses with its fields array, the field shape is
///     validated one entry at a time, the count bounds are 1..50 with nothing clamped, the
///     description documents the action, the field shape, the failure isolation, and the
///     closing scan, and the receipt renders every detail line.</summary>
public class FillFormToolTests
{
  private const string Timeout = "\"timeoutSeconds\":30,";
  private const string Edit = """
    {"type":"element","role":"Edit","name":"Email"}
    """;

  private sealed class ScriptedComputerAccess(ComputerOutcome next) : IComputerAccess
  {
    public List<ComputerCommand> Commands { get; } = [];

    public Task<ComputerOutcome> ExecuteAsync(ComputerCommand command, CancellationToken ct = default)
    {
      Commands.Add(command);
      return Task.FromResult(next);
    }
  }

  private sealed class NoImageInput : IImageInputCapability
  {
    public bool AcceptsImages => false;
  }

  private static ComputerToolInput Parse(string json)
  {
    Result<ComputerToolInput> parsed = ComputerToolInput.Create(json);
    Assert.True(parsed.IsSuccess, parsed.IsSuccess ? "" : parsed.Error.Message);
    return parsed.Value;
  }

  private static DomainError ErrorOf(string json)
  {
    Result<ComputerToolInput> parsed = ComputerToolInput.Create(json);
    Assert.False(parsed.IsSuccess, "the parse was expected to fail");
    return parsed.Error;
  }

  private static string Field(string action, string? value = null) =>
    "{\"target\":" + Edit + ",\"action\":\"" + action + "\""
    + (value is null ? "" : ",\"value\":\"" + value + "\"") + "}";

  private static string Call(params string[] fields) =>
    "{" + Timeout + "\"action\":\"fill_form\",\"fields\":[" + string.Join(",", fields) + "]}";

  private static string CallOfCount(int count) =>
    Call([.. Enumerable.Range(0, count).Select(i => Field("set_value", "v" + i))]);

  /// <summary>The action parses with its fields and builds the command the ACL dispatches,
  ///     every field keeping its target, action, and value in the order given.</summary>
  [Fact]
  public void FillForm_ParsesTheFieldsInOrder()
  {
    ComputerToolInput input = Parse(Call(Field("set_value", "ada@example.com"), Field("check")));

    ComputerCommand.FillForm command = Assert.IsType<ComputerCommand.FillForm>(input.ToCommand());
    Assert.Equal(2, command.Fields.Count);
    Assert.Equal("set_value", command.Fields[0].Action);
    Assert.Equal("ada@example.com", command.Fields[0].Value);
    Assert.Equal("Email", command.Fields[0].Target.Name);
    Assert.Equal("check", command.Fields[1].Action);
    Assert.Null(command.Fields[1].Value);
    Assert.Null(command.App);
  }

  /// <summary>An app_ref travels with the command, so the form is filled in the window the
  ///     caller named rather than whichever one is in front.</summary>
  [Fact]
  public void FillForm_CarriesTheAppReference()
  {
    ComputerToolInput input = Parse("{" + Timeout + "\"action\":\"fill_form\",\"app_ref\":{\"pid\":4242},\"fields\":[" + Field("type", "hi") + "]}");

    Assert.Equal(4242, Assert.IsType<ComputerCommand.FillForm>(input.ToCommand()).App!.Pid);
  }

  /// <summary>Every documented field action parses, and 'type' is the one that reaches the
  ///     keyboard - which is what the broker's foreground gate keys on.</summary>
  [Theory]
  [InlineData("type", true)]
  [InlineData("set_value", false)]
  [InlineData("select_option", false)]
  [InlineData("check", false)]
  [InlineData("uncheck", false)]
  public void FillForm_AdmitsEveryDocumentedFieldAction(string action, bool reachesKeyboard)
  {
    string? value = action is "check" or "uncheck" ? null : "v";
    ComputerCommand.FillForm command = Assert.IsType<ComputerCommand.FillForm>(Parse(Call(Field(action, value))).ToCommand());

    Assert.Equal(action, command.Fields[0].Action);
    Assert.Equal(reachesKeyboard, command.Fields[0].ReachesKeyboard);
  }

  /// <summary>An action outside the documented set is a typed error naming the field and the
  ///     admitted names, never a field the broker has to guess at.</summary>
  [Fact]
  public void FillForm_AnUnknownFieldAction_IsATypedError()
  {
    DomainError error = ErrorOf(Call(Field("submit")));

    Assert.Equal(ToolErrorCodes.InvalidParameterValue, error.Code);
    Assert.Contains("'fields[0]'", error.Message, StringComparison.Ordinal);
    Assert.Contains("select_option", error.Message, StringComparison.Ordinal);
    Assert.Contains("uncheck", error.Message, StringComparison.Ordinal);
  }

  /// <summary>A field that names no target is a typed error naming its position, so a caller
  ///     filling fifty fields is told which one is wrong.</summary>
  [Fact]
  public void FillForm_AFieldWithoutATarget_NamesItsPosition()
  {
    DomainError error = ErrorOf(Call(Field("set_value", "a"), """
      {"action":"set_value","value":"b"}
      """));

    Assert.Equal(ToolErrorCodes.InvalidParameterValue, error.Code);
    Assert.Contains("'fields[1]'", error.Message, StringComparison.Ordinal);
  }

  /// <summary>A field whose action writes a value and was given none is a typed error: the
  ///     alternative is a field that silently writes an empty string.</summary>
  [Fact]
  public void FillForm_AFieldWithoutTheValueItsActionNeeds_Fails()
  {
    DomainError error = ErrorOf(Call(Field("set_value")));

    Assert.Equal(ToolErrorCodes.InvalidParameterValue, error.Code);
    Assert.Contains("'fields[0]'", error.Message, StringComparison.Ordinal);
    Assert.Contains("non-empty", error.Message, StringComparison.Ordinal);
  }

  /// <summary>The count bounds: 1 and 50 parse, 0 and 51 are refused naming the limit and
  ///     never clamped to it.</summary>
  [Theory]
  [InlineData(1, true)]
  [InlineData(50, true)]
  [InlineData(0, false)]
  [InlineData(51, false)]
  public void FillForm_TheFieldCountBounds_AreOneToFifty(int count, bool accepted)
  {
    Result<ComputerToolInput> parsed = ComputerToolInput.Create(CallOfCount(count));

    if (accepted)
    {
      Assert.True(parsed.IsSuccess, parsed.IsSuccess ? "" : parsed.Error.Message);
      Assert.Equal(count, Assert.IsType<ComputerCommand.FillForm>(parsed.Value.ToCommand()).Fields.Count);
    }
    else
    {
      Assert.False(parsed.IsSuccess, "a field count outside the bounds must be refused");
      Assert.Equal(ToolErrorCodes.InvalidParameterValue, parsed.Error.Code);
      Assert.Contains("between 1 and 50", parsed.Error.Message, StringComparison.Ordinal);
      Assert.Contains($"got {count}", parsed.Error.Message, StringComparison.Ordinal);
    }
  }

  /// <summary>A call with no fields key at all is MissingParameter naming the key.</summary>
  [Fact]
  public void FillForm_WithoutFields_IsMissingParameter()
  {
    DomainError error = ErrorOf("{" + Timeout + "\"action\":\"fill_form\"}");

    Assert.Equal("MissingParameter", error.Code);
    Assert.Contains("fields", error.Message, StringComparison.Ordinal);
  }

  /// <summary>A key the action does not take is UnknownParameter: a caller that supplies
  ///     one believes something the tool cannot honour.</summary>
  [Fact]
  public void FillForm_AnUnknownTopLevelKey_IsRefused()
  {
    DomainError error = ErrorOf("{" + Timeout + "\"action\":\"fill_form\",\"path\":\"C:\\\\x.txt\",\"fields\":[" + Field("type", "hi") + "]}");

    Assert.Contains("path", error.Message, StringComparison.Ordinal);
  }

  /// <summary>The description IS the contract: it documents the action, the field shape, the
  ///     failure isolation, the closing scan and its reusable selector, and that the form is
  ///     never submitted.</summary>
  [Fact]
  public void FillForm_IsDocumentedVerbatim()
  {
    string description = new ComputerTool(new ScriptedComputerAccess(new ComputerOutcome.Receipt(true, "accepted", null, null)), new NoImageInput())
      .Definition.Description;

    Assert.Contains("fill_form", description, StringComparison.Ordinal);
    Assert.Contains("fields, an array of between 1 and 50 {target, action, value} objects", description, StringComparison.Ordinal);
    Assert.Contains("exactly one of type, set_value, select_option, check, or uncheck", description, StringComparison.Ordinal);
    Assert.Contains("a field that FAILS does not stop the rest", description, StringComparison.Ordinal);
    Assert.Contains("ONE closing scan of the same window listing every editable control that is STILL EMPTY", description, StringComparison.Ordinal);
    Assert.Contains("That scan runs once, after the last field, never per field.", description, StringComparison.Ordinal);
    Assert.Contains("fill_form NEVER submits the form", description, StringComparison.Ordinal);
    Assert.Contains("A field count outside 1..50 is INVALID_APP naming the limit", description, StringComparison.Ordinal);
  }

  /// <summary>The receipt renders every detail line with the tool's own prefix, so a
  ///     multi-line account of a form reads as one block rather than as stray output.
  ///     </summary>
  [Fact]
  public async Task FillForm_RendersEveryDetailLine()
  {
    ComputerOutcome.Receipt receipt = new(true, "accepted", null, null)
    {
      Detail = "2 of 2 field(s) filled.\nfield 1 set_value element 0: ok reads=Ada\nstill empty: none",
    };
    ComputerTool tool = new(new ScriptedComputerAccess(receipt), new NoImageInput());

    ToolResult result = await tool.ExecuteAsync(
      new RawToolInput("computer", "{" + Timeout + "\"action\":\"fill_form\",\"fields\":[" + Field("set_value", "Ada") + "]}"),
      TestContext.Current.CancellationToken);

    Assert.False(result.IsError);
    Assert.Contains("[computer] 2 of 2 field(s) filled.", result.Content, StringComparison.Ordinal);
    Assert.Contains("[computer] field 1 set_value element 0: ok reads=Ada", result.Content, StringComparison.Ordinal);
    Assert.Contains("[computer] still empty: none", result.Content, StringComparison.Ordinal);
  }
}
