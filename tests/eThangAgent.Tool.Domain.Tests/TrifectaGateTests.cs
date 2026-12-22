namespace eThangAgent.ToolDomain.Tests;

/// <summary>The lethal trifecta: untrusted content plus private data turns the outbound
///     channel into a refusal, and the user's quoted URL is the grant that reopens it.
///     </summary>
public class TrifectaGateTests
{
  private const string FetchArguments = /*lang=json,strict*/ "{\"url\":\"https://example.test\"}";
  private const string DatabaseArguments = /*lang=json,strict*/ "{\"sql\":\"SELECT 1\"}";

  [Fact]
  public void Observe_OutboundBeforeAnyTaint_IsAllowed()
  {
    TrifectaGate gate = new();

    Assert.Null(gate.Observe("web_fetch", FetchArguments));
    Assert.True(gate.HasUntrustedContent);
  }

  [Fact]
  public void Observe_OutboundAfterUntrustedContentOnly_IsAllowed()
  {
    TrifectaGate gate = new();
    Assert.Null(gate.Observe("web_fetch", FetchArguments));

    Assert.Null(gate.Observe("web_fetch", FetchArguments));
    Assert.False(gate.HasPrivateData);
  }

  [Fact]
  public void Observe_OutboundAfterPrivateDataOnly_IsAllowed()
  {
    TrifectaGate gate = new();
    Assert.Null(gate.Observe("db_query", DatabaseArguments));

    Assert.Null(gate.Observe("web_fetch", FetchArguments));
    Assert.True(gate.HasPrivateData);
  }

  [Fact]
  public void Observe_OutboundAfterUntrustedContentAndPrivateData_IsRefused()
  {
    TrifectaGate gate = new();
    Assert.Null(gate.Observe("web_fetch", FetchArguments));
    Assert.Null(gate.Observe("db_query", DatabaseArguments));

    string? refusal = gate.Observe("web_fetch", FetchArguments);

    Assert.NotNull(refusal);
    Assert.StartsWith(TrifectaGate.RefusalPrefix, refusal, StringComparison.Ordinal);
  }

  [Fact]
  public void Observe_ShellAfterTheTrifecta_IsRefused()
  {
    TrifectaGate gate = new();
    Assert.Null(gate.Observe("mcp", "{}"));
    Assert.Null(gate.Observe("computer", "{}"));

    Assert.NotNull(gate.Observe("exec", "{}"));
  }

  [Fact]
  public void Observe_OutboundAfterBoth_WithTheUsersGrant_IsAllowed()
  {
    TrifectaGate gate = new();
    Assert.Null(gate.Observe("web_fetch", FetchArguments));
    Assert.Null(gate.Observe("db_query", DatabaseArguments));

    gate.GrantOutbound();

    Assert.Null(gate.Observe("web_fetch", FetchArguments));
    Assert.True(gate.OutboundGranted);
  }

  [Fact]
  public void Observe_RootedReadOutsideTheWorkspace_CountsAsPrivateData()
  {
    TrifectaGate gate = new(@"C:\work\ws");

    Assert.Null(gate.Observe("read", /*lang=json,strict*/ "{\"path\":\"C:\\\\vault\\\\notes.md\"}"));

    Assert.True(gate.HasPrivateData);
  }

  [Fact]
  public void Observe_ReadInsideTheWorkspace_IsNotPrivateData()
  {
    TrifectaGate gate = new(@"C:\work\ws");

    Assert.Null(gate.Observe("read", /*lang=json,strict*/ "{\"path\":\"C:\\\\work\\\\ws\\\\notes.md\"}"));
    Assert.Null(gate.Observe("read", /*lang=json,strict*/ "{\"path\":\"notes.md\"}"));

    Assert.False(gate.HasPrivateData);
  }

  [Fact]
  public void Observe_RootedReadWithNoKnownWorkspace_FailsClosed()
  {
    TrifectaGate gate = new();

    Assert.Null(gate.Observe("read", /*lang=json,strict*/ "{\"path\":\"C:\\\\work\\\\ws\\\\notes.md\"}"));

    Assert.True(gate.HasPrivateData);
  }

  [Theory]
  [InlineData("https://example.test/page", true)]
  [InlineData("http://example.test", true)]
  [InlineData(@"C:\work\ws\notes.md", false)]
  [InlineData("notes.md", false)]
  public void IsOutboundGrant_RecognizesOnlyHttpUrls(string token, bool expected) =>
      Assert.Equal(expected, TrifectaGate.IsOutboundGrant(token));
}
