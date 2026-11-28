using System.Text.Json;
using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>file_dialog's wire shape: the method it dispatches, the two parameters it
///     carries, and that no element index or coordinate travels with it - the action
///     addresses a dialog window, not an element of an observation.</summary>
public class FileDialogWireShapeTests
{
  private static ComputerCommand.FileDialog Command(string button = "open") =>
    new("C:\\work\\report.pdf", button, null);

  /// <summary>The parameters carry the path and the button under the keys the broker reads,
  ///     so the host never has to guess which field is which.</summary>
  [Fact]
  public void ParametersFor_CarriesThePathAndTheButton()
  {
    JsonElement wire = BrokerComputerAccess.ParametersFor(Command("save"),
      BrokerComputerAccess.ResolvedTarget.None, BrokerComputerAccess.ResolvedTarget.None);

    Assert.Equal("C:\\work\\report.pdf", wire.GetProperty("path").GetString());
    Assert.Equal("save", wire.GetProperty("dialog_button").GetString());
  }

  /// <summary>No element index and no coordinate travel with the command: a dialog is
  ///     addressed by its window, so a stale element can never refuse this action.</summary>
  [Fact]
  public void ParametersFor_CarriesNoElementIndexAndNoCoordinate()
  {
    JsonElement wire = BrokerComputerAccess.ParametersFor(Command(),
      BrokerComputerAccess.ResolvedTarget.None, BrokerComputerAccess.ResolvedTarget.None);

    Assert.False(wire.TryGetProperty("element", out _));
    Assert.False(wire.TryGetProperty("x", out _));
    Assert.False(wire.TryGetProperty("y", out _));
  }

  /// <summary>An app_ref travels when one is given, so the dialog search is scoped to the
  ///     app the caller named rather than the foreground app.</summary>
  [Fact]
  public void ParametersFor_CarriesTheAppRefWhenOneIsGiven()
  {
    ComputerCommand.FileDialog command = new("C:\\work\\report.pdf", "open", ComputerAppRef.ByPid(4242));

    JsonElement wire = BrokerComputerAccess.ParametersFor(command,
      BrokerComputerAccess.ResolvedTarget.None, BrokerComputerAccess.ResolvedTarget.None);

    Assert.Equal(4242, wire.GetProperty("app_ref").GetProperty("pid").GetInt32());
  }
}
