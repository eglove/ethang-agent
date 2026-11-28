using System.Text.Json;

// JSON002 fires only in the format/IDE host; the fixtures below are deliberately JSON -
// they are the wire frames the dispatcher is given, and the pragma pair is the repo's named pattern.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>fill_form's wire route: the method is an input method, so it is gated by the
///     controller lease and the serializer like every other one, and a broker with no form
///     surface wired answers the typed refusal rather than a fabricated receipt.</summary>
public class FillFormWireTests
{
  private const string Fields = """
    [{"element":3,"action":"set_value","value":"Ada"}]
    """;

  private static PipeServer Wired()
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    return server;
  }

  /// <summary>fill_form is an input method, so a connection that does not hold control cannot
  ///     drive another connection's form.</summary>
  [Fact]
  public void FillForm_OnAConnectionWithoutTheLease_IsRefused()
  {
    PipeServer server = FakeConnectionFactory.Authorized(1, 2);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);

    BrokerResponse reply = server.Dispatch(3, "fill_form",
        JsonElement.Parse("{\"fields\":" + Fields + "}"), connectionId: 2);

    Assert.True(reply.Error is not null, "a connection without the lease must be refused");
    Assert.Equal("controller_busy", reply.Error.Value.Code);
  }

  /// <summary>A broker with no form surface wired answers the typed refusal: it does not claim
  ///     a form was filled, and it names the manual sequence that does work.</summary>
  [Fact]
  public void FillForm_WithoutASurfaceWired_IsTypedActionUnavailable()
  {
    PipeServer server = Wired();

    BrokerResponse reply = server.Dispatch(3, "fill_form",
        JsonElement.Parse("{\"fields\":" + Fields + "}"), connectionId: 1);

    Assert.True(reply.Error is not null, "an unwired form surface must be refused");
    Assert.Equal("action_unavailable", reply.Error.Value.Code);
    Assert.Contains("set_value", reply.Error.Value.Message, StringComparison.Ordinal);
    Assert.Equal(0, server.InputDispatch.SendInputCalls);
    Assert.Equal(0, server.InputDispatch.ClickCalls);
  }

  /// <summary>The method is routed at all: without the InputMethods entry it would answer
  ///     method_not_found, so the code proves the route exists.</summary>
  [Fact]
  public void FillForm_IsARoutedInputMethod()
  {
    PipeServer server = Wired();

    BrokerResponse reply = server.Dispatch(3, "fill_form",
        JsonElement.Parse("{\"fields\":" + Fields + "}"), connectionId: 1);

    Assert.True(reply.Error is not null, "an unwired form surface must be refused");
    Assert.NotEqual("method_not_found", reply.Error.Value.Code);
  }

  /// <summary>A wired surface receives the call: the dispatcher hands the parameters to the
  ///     surface it was given, so the route reaches the form rather than a stub.</summary>
  [Fact]
  public void FillForm_WithASurfaceWired_ReachesIt()
  {
    PipeServer server = Wired();
    JsonElement? seen = null;
    server.InputDispatch.SetFormSurface(parameters =>
    {
      seen = parameters;
      return BrokerResponse.Accepted();
    });

    BrokerResponse reply = server.Dispatch(3, "fill_form",
        JsonElement.Parse("{\"fields\":" + Fields + "}"), connectionId: 1);

    Assert.True(reply.Error is null, reply.Error?.Message);
    Assert.True(seen is not null, "the wired surface must receive the call");
    Assert.Equal(3, seen.Value.GetProperty("fields")[0].GetProperty("element").GetInt32());
  }

  /// <summary>fill_form reaches the foreground gate only when a field carries the 'type'
  ///     action: a form of set_value and select_option fields is filled in a background window
  ///     because those are window-targeted UIA operations, so gating them would refuse a fill
  ///     for a reason that does not apply.</summary>
  [Theory]
  [InlineData("set_value", false)]
  [InlineData("type", true)]
  public void FillForm_GatesOnTheForeground_OnlyWhenAFieldTypes(string action, bool gated)
  {
    JsonElement parameters = JsonElement.Parse(
        "{\"fields\":[{\"element\":3,\"action\":\"" + action + "\",\"value\":\"Ada\"}]}");

    Assert.Equal(gated, InputDispatch.FillFormReachesKeyboard(parameters));
  }
}
