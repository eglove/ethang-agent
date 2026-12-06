namespace eThangAgent.Local.ACL.Tests;

/// <summary>The host a local server is reached on: one address, and every endpoint built
///     through it. A local server needs no credential, so the address is the whole
///     configuration - and an unstated address is an UNCONFIGURED vendor rather than LM Studio's
///     default, so a harness that was never pointed at a server never reaches one.</summary>
public class LocalServerConfigurationTests
{
  [Fact]
  public void AnUnstatedAddress_IsRefused_NotDefaulted()
  {
    Assert.False(LocalServerConfiguration.TryParse(null, out Uri? parsed, out string? error));
    Assert.Null(parsed);
    Assert.Equal(LocalServerConfiguration.NotConfiguredMessage, error);
  }

  [Fact]
  public void AnUnstatedAddress_CannotConstructAConfiguration()
      => Assert.Throws<ArgumentException>(() => new LocalServerConfiguration(null));

  [Fact]
  public void TheDefaultAddress_IsTheLoopbackHostLMStudioListensOn()
      => Assert.Equal("http://127.0.0.1:1234/", LocalServerConfiguration.DefaultBaseUrl);

  [Fact]
  public void AConfiguredAddress_IsTheHostEveryEndpointIsBuiltOn()
  {
    LocalServerConfiguration configuration = new("http://192.168.1.9:8080");

    Assert.Equal("http://192.168.1.9:8080/v1/models", configuration.Endpoint("v1/models").AbsoluteUri);
  }

  [Fact]
  public void AHundredAndTwentyThreeFour_IsReadAsAPort_NotAsAnOctalIp()
  {
    // 01234 is a legal octal literal, so a URI parser that guessed would reach a different
    // host than the user typed.
    LocalServerConfiguration configuration = new("http://127.0.0.1:1234/v1");

    Assert.Equal("http://127.0.0.1:1234/v1/models", configuration.Endpoint("models").AbsoluteUri);
  }

  [Fact]
  public void ABaseWithAPath_KeepsIt_SoAReverseProxyUnderAPrefixWorks()
  {
    LocalServerConfiguration configuration = new("http://localhost:1234/lmstudio");

    Assert.Equal("http://localhost:1234/lmstudio/v1/chat/completions",
        configuration.Endpoint("v1/chat/completions").AbsoluteUri);
  }

  [Fact]
  public void ATrailingSlash_DoesNotDoubleTheSeparator()
  {
    LocalServerConfiguration configuration = new("http://127.0.0.1:1234/");

    Assert.Equal("http://127.0.0.1:1234/v1/models", configuration.Endpoint("/v1/models").AbsoluteUri);
  }

  [Theory]
  [InlineData("not a url")]
  [InlineData("ftp://127.0.0.1:1234")]
  [InlineData("/v1")]
  [InlineData("127.0.0.1:1234")]
  public void AnAddressThatIsNotAnHttpUrl_IsRefusedNamingTheValue(string address)
  {
    Assert.False(LocalServerConfiguration.TryParse(address, out Uri? parsed, out string? error));
    Assert.Null(parsed);
    Assert.False(string.IsNullOrWhiteSpace(error));
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void ABlankAddress_IsRefused_AsAnUnconfiguredVendor(string? address)
  {
    Assert.False(LocalServerConfiguration.TryParse(address, out Uri? parsed, out string? error));
    Assert.Null(parsed);
    Assert.Equal(LocalServerConfiguration.NotConfiguredMessage, error);
  }

  [Fact]
  public void TheRefusal_NamesTheSettingThatConfiguresIt()
      => Assert.Contains("Settings", LocalServerConfiguration.NotConfiguredMessage,
          StringComparison.Ordinal);

  [Fact]
  public void ARefusal_QuotesTheAddressThatWasRefused()
  {
    _ = LocalServerConfiguration.TryParse("ftp://host", out _, out string? error);

    Assert.Contains("ftp://host", error!, StringComparison.Ordinal);
  }

  [Fact]
  public void AConstructionFromAnInvalidAddress_Throws_BecauseTheCallerShouldHaveChecked()
      => Assert.Throws<ArgumentException>(() => new LocalServerConfiguration("ftp://host"));
}
