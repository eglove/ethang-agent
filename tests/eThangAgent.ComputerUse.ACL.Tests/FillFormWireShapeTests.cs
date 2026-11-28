using System.Text.Json;
using eThangAgent.ToolDomain;
using eThangAgent.Vision.ACL;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>fill_form's wire shape: every field's target resolves in the ACL against the
///     ledger's latest observation, and the broker receives RESOLVED element indices - so the
///     host is unchanged and a field naming an element the observation does not carry is
///     refused before anything is dispatched, rather than half-filling the form.</summary>
public class FillFormWireShapeTests
{
  private const int Pid = 1234;
  private const int WindowId = 77;

  private static string Row(int index, string role, string title) =>
      "{\"index\":" + index + ",\"role\":\"" + role + "\",\"kind\":\"control\","
      + "\"title\":\"" + title + "\",\"value\":null,\"bounds\":[100,100,200,24],"
      + "\"enabled\":true,\"editable\":true,\"actions\":[],\"focused\":false,\"selected\":false,"
      + "\"pressable\":false,\"has_menu\":false}";

  private static string CaptureJson(params string[] rows) =>
      "{\"id\":1,\"result\":{\"state_id\":\"s-1\",\"snapshot_mode\":\"full\","
      + "\"app\":{\"pid\":" + Pid + ",\"name\":\"app\"},"
      + "\"window\":{\"title\":\"w\",\"window_id\":" + WindowId + ",\"bounds\":[0,0,800,600],"
      + "\"surface_kind\":\"window\",\"surface_lifecycle\":\"stable\"},"
      + "\"elements\":[" + string.Join(",", rows) + "]}}";

  /// <summary>An access over a real ledger, populated by one capture the model saw. The
  ///     supervisor is never connected: nothing here takes a wire round trip.</summary>
  private static BrokerComputerAccess AccessWith(out BrokerSupervisor supervisor, params string[] rows)
  {
    supervisor = new BrokerSupervisor("C:\\no\\such\\host.exe", "ethang-fillform-test", "t");
    BrokerComputerAccess access = new(supervisor, new VisionAccess());
    BrokerReply reply = BrokerReply.Parse(CaptureJson(rows)) ?? throw new InvalidOperationException("fixture parse failed");
    _ = access.CaptureToObservation(reply);
    return access;
  }

  private static ComputerAppRef App => ComputerAppRef.ByPid(Pid, WindowId);

  private static ComputerFormField Field(ComputerTarget target, string action, string? value) =>
    new(target, action, value);

  /// <summary>Every field resolves to its element index, and those indices - not the
  ///     selectors - are what the broker receives, in the order the caller gave them.
  ///     </summary>
  [Fact]
  public async Task FillForm_EveryFieldResolves_AndTheResolvedIndicesTravelOnTheWire()
  {
    BrokerComputerAccess access = AccessWith(out _,
        Row(0, "window", "Form"),
        Row(3, "edit", "Email"),
        Row(9, "edit", "Company"));
    await using (access.ConfigureAwait(true))
    {
      ComputerCommand.FillForm command = new([
        Field(ComputerTarget.Selector("edit", "Email"), "set_value", "ada@example.com"),
        Field(ComputerTarget.Selector("edit", "Company"), "set_value", "Acme"),
      ], App);

      JsonElement wire = access.FillFormParameters(command, out ComputerOutcome.Failure? failure);
      Assert.Null(failure);

      JsonElement fields = wire.GetProperty("fields");
      Assert.Equal(2, fields.GetArrayLength());
      Assert.Equal(3, fields[0].GetProperty("element").GetInt32());
      Assert.Equal("set_value", fields[0].GetProperty("action").GetString());
      Assert.Equal("ada@example.com", fields[0].GetProperty("value").GetString());
      Assert.Equal(9, fields[1].GetProperty("element").GetInt32());
      Assert.DoesNotContain("\"target\"", wire.GetRawText(), StringComparison.Ordinal);
    }
  }

  /// <summary>A field naming an element the observation does not carry refuses the WHOLE
  ///     call before anything is dispatched: half-filling a form on a stale index is the
  ///     failure the resolve-everything-first rule exists to prevent.</summary>
  [Fact]
  public async Task FillForm_AFieldThatDoesNotResolve_RefusesBeforeAnyDispatch()
  {
    BrokerComputerAccess access = AccessWith(out _, Row(0, "window", "Form"), Row(3, "edit", "Email"));
    await using (access.ConfigureAwait(true))
    {
      ComputerCommand.FillForm command = new([
        Field(ComputerTarget.Selector("edit", "Email"), "set_value", "ada@example.com"),
        Field(ComputerTarget.Selector("edit", "Company"), "set_value", "Acme"),
      ], App);

      _ = access.FillFormParameters(command, out ComputerOutcome.Failure? failure);

      Assert.NotNull(failure);
      Assert.Equal(ComputerErrorCodes.ElementUnavailable, failure.Code);
      Assert.Contains("Company", failure.Message, StringComparison.Ordinal);
    }
  }

  /// <summary>A coordinate target is not a form field: fill_form addresses a control, and a
  ///     pixel names no control to read back.</summary>
  [Fact]
  public async Task FillForm_ACoordinateField_IsRefusedNamingTheField()
  {
    BrokerComputerAccess access = AccessWith(out _, Row(0, "window", "Form"), Row(3, "edit", "Email"));
    await using (access.ConfigureAwait(true))
    {
      ComputerCommand.FillForm command = new([
        Field(ComputerTarget.Selector("edit", "Email"), "set_value", "ada@example.com"),
        Field(ComputerTarget.Coordinate(10, 20), "set_value", "Acme"),
      ], App);

      _ = access.FillFormParameters(command, out ComputerOutcome.Failure? failure);

      Assert.NotNull(failure);
      Assert.Contains("field 2", failure.Message, StringComparison.Ordinal);
    }
  }
}
