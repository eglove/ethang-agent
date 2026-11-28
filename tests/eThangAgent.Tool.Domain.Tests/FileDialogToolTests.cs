using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>file_dialog's contract: the action parses with its two keys, a relative or
///     missing path is a typed error, the description documents the action and states that it
///     replaces the observe-set_value-click sequence, and the receipt renders the action's own
///     account of what it did.</summary>
public class FileDialogToolTests
{
  private const string Timeout = "\"timeoutSeconds\":30,";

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
  private const string Absolute = "C:\\\\work\\\\report.pdf";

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

  /// <summary>The action parses with its path and its button, and builds the command the
  ///     ACL dispatches.</summary>
  [Fact]
  public void FileDialog_ParsesThePathAndTheButton()
  {
    ComputerToolInput input = Parse("{" + Timeout + "\"action\":\"file_dialog\",\"path\":\"" + Absolute + "\",\"dialog_button\":\"save\"}");

    ComputerCommand.FileDialog command = Assert.IsType<ComputerCommand.FileDialog>(input.ToCommand());
    Assert.Equal("C:\\work\\report.pdf", command.Path);
    Assert.Equal("save", command.DialogButton);
    Assert.Null(command.App);
  }

  /// <summary>The button defaults to open, so the common upload needs only the path.
  ///     </summary>
  [Fact]
  public void FileDialog_DefaultsTheButtonToOpen()
  {
    ComputerToolInput input = Parse("{" + Timeout + "\"action\":\"file_dialog\",\"path\":\"" + Absolute + "\"}");

    Assert.Equal("open", Assert.IsType<ComputerCommand.FileDialog>(input.ToCommand()).DialogButton);
  }

  /// <summary>A missing path is a typed error naming the key, never a dialog driven with
  ///     nothing in its field.</summary>
  [Fact]
  public void FileDialog_WithoutAPath_Fails()
  {
    DomainError error = ErrorOf("{" + Timeout + "\"action\":\"file_dialog\"}");

    Assert.Equal("MissingParameter", error.Code);
    Assert.Contains("path", error.Message, StringComparison.Ordinal);
  }

  /// <summary>A relative path is refused at the parser: the dialog would resolve it against
  ///     its own current folder, which is not the caller's.</summary>
  [Fact]
  public void FileDialog_WithARelativePath_Fails()
  {
    DomainError error = ErrorOf("{" + Timeout + "\"action\":\"file_dialog\",\"path\":\"report.pdf\"}");

    Assert.Equal(ToolErrorCodes.InvalidParameterValue, error.Code);
    Assert.Contains("must be absolute", error.Message, StringComparison.Ordinal);
  }

  /// <summary>The button membership is exactly open and save, so a typo is a typed error
  ///     rather than a dialog whose button was never pressed.</summary>
  [Fact]
  public void FileDialog_WithAnUnknownButton_Fails()
  {
    DomainError error = ErrorOf("{" + Timeout + "\"action\":\"file_dialog\",\"path\":\"" + Absolute + "\",\"dialog_button\":\"submit\"}");

    Assert.Equal(ToolErrorCodes.InvalidParameterValue, error.Code);
    Assert.Contains("open, save", error.Message, StringComparison.Ordinal);
  }

  /// <summary>file_dialog addresses a dialog, not an element, so the keys that belong to
  ///     other actions are refused.</summary>
  [Fact]
  public void FileDialog_RejectsKeysThatBelongToOtherActions()
  {
    DomainError error = ErrorOf("{" + Timeout + "\"action\":\"file_dialog\",\"path\":\"" + Absolute + "\",\"target\":{\"type\":\"element\",\"index\":3}}");

    Assert.Equal(ToolErrorCodes.UnknownParameter, error.Code);
  }

  /// <summary>The description IS the contract: it documents the action, both keys, that it
  ///     replaces the observe-set_value-click sequence, that the button is never clicked by
  ///     coordinate, and every failure code the action can produce.</summary>
  [Fact]
  public void Definition_DocumentsFileDialogAndThatItReplacesTheManualSequence()
  {
    string d = new ComputerTool(new ScriptedComputerAccess(new ComputerOutcome.Receipt(false, "accepted", null, null)), new NoImageInput()).Definition.Description;

    Assert.Contains("file_dialog", d, StringComparison.Ordinal);
    Assert.Contains("REPLACES the observe-set_value-click sequence", d, StringComparison.Ordinal);
    Assert.Contains("dialog_button", d, StringComparison.Ordinal);
    Assert.Contains("file-name field through the Value pattern", d, StringComparison.Ordinal);
    Assert.Contains("READS THE FIELD BACK", d, StringComparison.Ordinal);
    Assert.Contains("AutomationId 1", d, StringComparison.Ordinal);
    Assert.Contains("NEVER clicked by coordinate", d, StringComparison.Ordinal);
    Assert.Contains("waits up to 10 seconds", d, StringComparison.Ordinal);
    Assert.Contains("#32770", d, StringComparison.Ordinal);
    Assert.Contains("listing the window titles that app does show", d, StringComparison.Ordinal);
    Assert.Contains("TIMEOUT naming the dialog's title", d, StringComparison.Ordinal);
  }

  /// <summary>The description's action list carries the new action, so the model is told it
  ///     exists in the same place every other action is named.</summary>
  [Fact]
  public void Definition_ListsFileDialogAmongTheActions()
  {
    string d = new ComputerTool(new ScriptedComputerAccess(new ComputerOutcome.Receipt(false, "accepted", null, null)), new NoImageInput()).Definition.Description;

    Assert.Contains("read_text, file_dialog, fill_form (case-sensitive)", d, StringComparison.Ordinal);
  }

  /// <summary>The receipt renders the action's own account of what it did on its own line,
  ///     after the ok line and its reads, so a caller sees the dialog, the verified path, the
  ///     button, and the replacing window rather than only that something was sent.</summary>
  [Fact]
  public async Task FileDialog_ReceiptRendersTheDetailLine()
  {
    ScriptedComputerAccess access = new(new ComputerOutcome.Receipt(true, "accepted", null, null)
    {
      Reads = "C:\\work\\report.pdf",
      Detail = "dialog 'Open' found; path verified; Open button invoked; replaced by the window 'Main'.",
    });
    ComputerTool tool = new(access, new NoImageInput());

    ToolResult result = await tool.ExecuteAsync(new RawToolInput("computer",
      "{" + Timeout + "\"action\":\"file_dialog\",\"path\":\"" + Absolute + "\"}"), TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal(
      "[computer] ok file_dialog action_sent=true dispatch=accepted reads=C:\\work\\report.pdf"
      + "\n[computer] dialog 'Open' found; path verified; Open button invoked; replaced by the window 'Main'.",
      result.Content);
  }
}
