using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>file_dialog's wire route: the method is an input method, so it is gated by the
///     controller lease and the serializer like every other one, and a broker with no driver
///     wired answers the typed refusal rather than a fabricated receipt.</summary>
public class FileDialogWireTests
{
  private static PipeServer Wired()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    return server;
  }

  /// <summary>file_dialog is an input method, so a connection that does not hold control
  ///     cannot drive another connection's dialog.</summary>
  [Fact]
  public void FileDialog_OnAConnectionWithoutTheLease_IsRefused()
  {
    PipeServer server = FakeConnectionFactory.Authorized(1, 2);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);

    BrokerResponse reply = server.Dispatch(3, "file_dialog",
        JsonElement.Parse("{\"path\":\"C:\\\\work\\\\report.pdf\"}"), connectionId: 2);

    _ = Assert.NotNull(reply.Error);
    Assert.Equal("controller_busy", reply.Error.Value.Code);
  }

  /// <summary>A broker with no dialog driver wired answers the typed refusal: it does not
  ///     claim a dialog was driven, and it names the manual sequence that does work.
  ///     </summary>
  [Fact]
  public void FileDialog_WithoutADriverWired_IsTypedActionUnavailable()
  {
    PipeServer server = Wired();

    BrokerResponse reply = server.Dispatch(3, "file_dialog",
        JsonElement.Parse("{\"path\":\"C:\\\\work\\\\report.pdf\"}"), connectionId: 1);

    _ = Assert.NotNull(reply.Error);
    Assert.Equal("action_unavailable", reply.Error.Value.Code);
    Assert.Contains("set_value", reply.Error.Value.Message, StringComparison.Ordinal);
    Assert.Equal(0, server.InputDispatch.SendInputCalls);
    Assert.Equal(0, server.InputDispatch.ClickCalls);
  }

  /// <summary>The method is routed at all: without the InputMethods entry it would answer
  ///     method_not_found, so the code proves the route exists.</summary>
  [Fact]
  public void FileDialog_IsARoutedInputMethod()
  {
    PipeServer server = Wired();

    BrokerResponse reply = server.Dispatch(3, "file_dialog",
        JsonElement.Parse("{\"path\":\"C:\\\\work\\\\report.pdf\"}"), connectionId: 1);

    _ = Assert.NotNull(reply.Error);
    Assert.NotEqual("method_not_found", reply.Error.Value.Code);
  }
}
