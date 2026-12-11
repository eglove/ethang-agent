using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>A display is a surface the tool can look at and act on: these pin the action that
///     names the displays, the app_ref selector that addresses one, and the refusals that keep
///     a display reference from meaning two things at once.</summary>
public class ComputerMonitorToolTests
{
  private sealed class ScriptedComputerAccess : IComputerAccess
  {
    public ComputerOutcome Next { get; set; } = new ComputerOutcome.Receipt(false, "accepted", null, null);
    public List<ComputerCommand> Commands { get; } = [];

    public Task<ComputerOutcome> ExecuteAsync(ComputerCommand command, CancellationToken ct = default)
    {
      Commands.Add(command);
      return Task.FromResult(Next);
    }
  }

  private sealed class FixedVision : IImageInputCapability
  {
    public bool AcceptsImages => true;
  }

  private static string Args(string inner) =>
      "{" + "\"timeoutSeconds\":120" + (inner.Length == 0 ? "" : "," + inner) + "}";

  private static Result<ComputerToolInput> Parse(string inner) =>
      ComputerToolInput.Create(Args(inner));

  private static async Task<ToolResult> Call(ScriptedComputerAccess fake, string inner)
  {
    ComputerTool tool = new(fake, new FixedVision());
    return await tool.ExecuteAsync(new RawToolInput("computer", Args(inner)),
        ct: TestContext.Current.CancellationToken).ConfigureAwait(true);
  }

  [Fact]
  public void ListMonitors_ParsesToTheCommand()
  {
    Result<ComputerToolInput> parsed = Parse("\"action\":\"list_monitors\"");

    Assert.True(parsed.IsSuccess);
    _ = Assert.IsType<ComputerCommand.ListMonitors>(parsed.Value.ToCommand());
  }

  [Fact]
  public void ListMonitors_RefusesAKeyThatBelongsToAnotherAction()
  {
    Result<ComputerToolInput> parsed = Parse("\"action\":\"list_monitors\",\"app_ref\":{\"monitor\":0}");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(ToolErrorCodes.UnknownParameter, parsed.Error.Code);
  }

  [Fact]
  public void Observe_AMonitorRef_AddressesTheDisplay()
  {
    Result<ComputerToolInput> parsed = Parse("\"action\":\"observe\",\"app_ref\":{\"monitor\":2}");

    Assert.True(parsed.IsSuccess);
    ComputerCommand.Observe observe = Assert.IsType<ComputerCommand.Observe>(parsed.Value.ToCommand());
    Assert.Equal(2, observe.App.Monitor);
    Assert.Null(observe.App.Name);
    Assert.Null(observe.App.Pid);
  }

  [Fact]
  public void Click_AMonitorRef_CarriesItIntoTheCommand()
  {
    Result<ComputerToolInput> parsed = Parse(
        "\"action\":\"click\",\"target\":{\"type\":\"coordinate\",\"x\":10,\"y\":20},\"app_ref\":{\"monitor\":0}");

    Assert.True(parsed.IsSuccess);
    ComputerCommand.Click click = Assert.IsType<ComputerCommand.Click>(parsed.Value.ToCommand());
    Assert.Equal(0, click.App!.Monitor);
  }

  [Fact]
  public void Monitor_WithASecondSelector_IsRefused()
  {
    Result<ComputerToolInput> parsed = Parse("\"action\":\"observe\",\"app_ref\":{\"monitor\":0,\"name\":\"Notepad\"}");

    Assert.False(parsed.IsSuccess);
    Assert.Contains("exactly one of name, pid, aumid, or monitor", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Monitor_WithAWindowId_IsRefused()
  {
    Result<ComputerToolInput> parsed = Parse("\"action\":\"observe\",\"app_ref\":{\"monitor\":0,\"window_id\":7}");

    Assert.False(parsed.IsSuccess);
    Assert.Contains("takes no window_id", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Monitor_ANegativeIndex_IsRefusedNamingTheActionThatListsThem()
  {
    Result<ComputerToolInput> parsed = Parse("\"action\":\"observe\",\"app_ref\":{\"monitor\":-1}");

    Assert.False(parsed.IsSuccess);
    Assert.Contains("non-negative display index", parsed.Error.Message, StringComparison.Ordinal);
    Assert.Contains("list_monitors", parsed.Error.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void Monitor_ANonIntegerIndex_IsATypeError()
  {
    Result<ComputerToolInput> parsed = Parse("\"action\":\"observe\",\"app_ref\":{\"monitor\":\"0\"}");

    Assert.False(parsed.IsSuccess);
    Assert.Equal(ToolErrorCodes.InvalidParameterType, parsed.Error.Code);
  }

  [Fact]
  public void Definition_AdvertisesListMonitorsAndTheMonitorSelector()
  {
    ComputerTool tool = new(new ScriptedComputerAccess(), new FixedVision());

    Assert.Contains("list_monitors", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("monitor (integer display index)", tool.Definition.Description, StringComparison.Ordinal);
    Assert.Contains("focus:", tool.Definition.Description, StringComparison.Ordinal);
  }

  [Fact]
  public async Task ListMonitors_RendersTheDisplayRowsTheBrokerReturned()
  {
    ScriptedComputerAccess fake = new()
    {
      Next = new ComputerOutcome.Observation(
          "monitor 0 \"\\\\DISPLAY1\" 1920x1080 at (1920,0) scale=1 primary", "s-list", [], null, null, null),
    };

    ToolResult result = await Call(fake, "\"action\":\"list_monitors\"");

    Assert.Contains("monitor 0", result.Content, StringComparison.Ordinal);
    _ = Assert.IsType<ComputerCommand.ListMonitors>(Assert.Single(fake.Commands));
  }

  [Fact]
  public void TheDeletedActions_AreNoLongerAdmitted()
  {
    Assert.False(Parse("\"action\":\"fill_form\",\"fields\":[]").IsSuccess);
    Assert.False(Parse("\"action\":\"file_dialog\",\"path\":\"C:\\\\a.txt\"").IsSuccess);

    ComputerTool tool = new(new ScriptedComputerAccess(), new FixedVision());
    Assert.DoesNotContain("fill_form", tool.Definition.Description, StringComparison.Ordinal);
    Assert.DoesNotContain("file_dialog", tool.Definition.Description, StringComparison.Ordinal);
    Assert.DoesNotContain(tool.Definition.Parameters, p => p.Name is "fields" or "path" or "dialog_button");
  }
}
