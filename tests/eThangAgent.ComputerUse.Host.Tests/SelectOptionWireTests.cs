using System.Text.Json;

namespace eThangAgent.ComputerUse.Host.Tests;

/// <summary>select_option's wire route: the method reaches the element surface with the
///     option name it was given, a missing name is the typed refusal rather than a
///     selection of nothing, and the route is gated by the controller lease like every
///     other input method.</summary>
public class SelectOptionWireTests
{
  private static PipeServer Wired(CountingElementOps ops)
  {
    PipeServer server = FakeConnectionFactory.WithRecordingClick(foreground: 4242);
    server.InputDispatch.SetElementOps(ops);
    _ = server.Dispatch(0, "authenticate", JsonElement.Parse("{\"token\":\"t\"}"), connectionId: 1);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);
    return server;
  }

  [Fact]
  public void SelectOption_RoutesTheElementAndTheOptionNameToTheSurface()
  {
    CountingElementOps ops = new();
    PipeServer server = Wired(ops);

    BrokerResponse reply = server.Dispatch(3, "element_select_option",
        JsonElement.Parse("{\"element\":12,\"value\":\"Yes\"}"), connectionId: 1);

    Assert.Null(reply.Error);
    Assert.Equal([(12, "Yes")], ops.Selected);
    // The element path, never the pointer path: no coordinate was clicked.
    Assert.Equal(0, server.InputDispatch.ClickCalls);
  }

  /// <summary>The receipt the surface returned survives to the wire, so a caller reading the
  ///     reply sees what the control reads rather than only that something was sent.</summary>
  [Fact]
  public void SelectOption_CarriesTheReadBackOnTheReply()
  {
    PipeServer server = Wired(new CountingElementOps());

    BrokerResponse reply = server.Dispatch(3, "element_select_option",
        JsonElement.Parse("{\"element\":12,\"value\":\"Yes\"}"), connectionId: 1);

    _ = Assert.NotNull(reply.Result);
    Assert.Equal("Yes", reply.Result.Value.GetProperty("reads").GetString());
  }

  [Fact]
  public void SelectOption_WithoutAValue_IsTypedInvalidRequestAndSelectsNothing()
  {
    CountingElementOps ops = new();
    PipeServer server = Wired(ops);

    BrokerResponse reply = server.Dispatch(3, "element_select_option",
        JsonElement.Parse("{\"element\":12}"), connectionId: 1);

    _ = Assert.NotNull(reply.Error);
    Assert.Equal("invalid_request", reply.Error.Value.Code);
    Assert.Contains("params.value", reply.Error.Value.Message, StringComparison.Ordinal);
    Assert.Empty(ops.Selected);
  }

  [Fact]
  public void SelectOption_WithoutAnElement_IsTypedInvalidRequestAndSelectsNothing()
  {
    CountingElementOps ops = new();
    PipeServer server = Wired(ops);

    BrokerResponse reply = server.Dispatch(3, "element_select_option",
        JsonElement.Parse("{\"value\":\"Yes\"}"), connectionId: 1);

    _ = Assert.NotNull(reply.Error);
    Assert.Equal("invalid_request", reply.Error.Value.Code);
    Assert.Empty(ops.Selected);
  }

  /// <summary>select_option is an input method, so it is gated by the controller lease like
  ///     every other one: a connection that does not hold control cannot select an option in
  ///     another connection's app.</summary>
  [Fact]
  public void SelectOption_OnAConnectionWithoutTheLease_IsRefusedAndSelectsNothing()
  {
    CountingElementOps ops = new();
    PipeServer server = FakeConnectionFactory.Authorized(1, 2);
    server.InputDispatch.SetElementOps(ops);
    _ = server.Dispatch(2, "controller_takeover", null, connectionId: 1);

    BrokerResponse reply = server.Dispatch(3, "element_select_option",
        JsonElement.Parse("{\"element\":12,\"value\":\"Yes\"}"), connectionId: 2);

    _ = Assert.NotNull(reply.Error);
    Assert.Equal("controller_busy", reply.Error.Value.Code);
    Assert.Empty(ops.Selected);
  }
}
