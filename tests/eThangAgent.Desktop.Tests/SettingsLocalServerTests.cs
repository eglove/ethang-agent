using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Tests;

// The local model server's setup surface: one address field and one Test button, under API Keys.
// A blank field is an unconfigured vendor rather than LM Studio's default, so the test reads the
// server the user named and reports that none is configured when they named none.
public class SettingsLocalServerTests
{
  private static ModelProviderEntry Entry(string id) => new(
      id, null, 0.000001m, null, 0.000002m, 8192, 4096, true, false, true,
      null, null, null, null, null, null);

  private static ProviderProbeResult Probe(int models) => new(ModelVendors.Local,
      [.. Enumerable.Range(0, models).Select(i => Entry($"local/model-{i}"))]);

  [Fact]
  public void ABlankAddress_IsALegalSave_AndLeavesTheVendorUnconfigured()
  {
    SettingsViewModel vm = new(new SettingsValues { LocalServerBaseUrl = null });
    SettingsUpdate? saved = null;
    vm.SaveRequested += (_, update) => saved = update;

    Assert.True(vm.CanSave);
    vm.SaveCommand.Execute(null);

    Assert.NotNull(saved);
    Assert.Null(saved.LocalServerBaseUrl);
  }

  [Fact]
  public void AnAddressThatIsNotAnHttpUrl_BlocksTheSave_AndNamesWhatWasTyped()
  {
    SettingsViewModel vm = new(new SettingsValues { LocalServerBaseUrl = "ftp://host" });

    Assert.False(vm.CanSave);
    Assert.Contains("ftp://host", vm.ValidationError, StringComparison.Ordinal);
  }

  [Fact]
  public void AUsableAddress_SavesAsTyped_Trimmed()
  {
    SettingsViewModel vm = new(new SettingsValues { LocalServerBaseUrl = "  http://192.168.1.9:8080  " });
    SettingsUpdate? saved = null;
    vm.SaveRequested += (_, update) => saved = update;

    vm.SaveCommand.Execute(null);

    Assert.NotNull(saved);
    Assert.Equal("http://192.168.1.9:8080", saved.LocalServerBaseUrl);
  }

  [Fact]
  public void TheTest_IsOfferedWithNoAddressAtAll_BecauseThereIsNoCredentialToRequire()
  {
    SettingsViewModel vm = new(new SettingsValues { ProviderProbe = NeverCalled });

    Assert.True(vm.CanTestLocalServer);
  }

  [Fact]
  public void AHostWithNoProbe_OffersNoLocalTest()
  {
    SettingsViewModel vm = new(new SettingsValues());

    Assert.False(vm.CanTestLocalServer);
  }

  [Fact]
  public async Task TheTest_ReadsTheAddressInTheField_AndStatesTheModelCount()
  {
    ProviderProbeRequest? asked = null;
    SettingsViewModel vm = new(new SettingsValues
    {
      ProviderProbe = (request, _) =>
      {
        asked = request;
        return Task.FromResult(Result.Success(Probe(2)));
      },
    })
    {
      LocalServerBaseUrl = "http://192.168.1.9:8080",
    };

    await vm.TestLocalServerCommand.ExecuteAsync(null);

    Assert.NotNull(asked);
    Assert.Equal(ModelVendors.Local, asked.Vendor);
    Assert.Equal(new Uri("http://192.168.1.9:8080"), asked.LocalServerAddress);
    // The OpenRouter host is a DIFFERENT setting and must not be smuggled into this slot.
    Assert.Null(asked.OpenRouterBaseUrl);
    Assert.Equal("Local server works: 2 models are available.", vm.LocalServerTestResult);
    Assert.True(vm.HasLocalServerTestResult);
  }

  [Fact]
  public async Task TheTest_WithABlankField_AsksForNoAddress_SoTheRefusalIsTheSetupGap()
  {
    ProviderProbeRequest? asked = null;
    SettingsViewModel vm = new(new SettingsValues
    {
      ProviderProbe = (request, _) =>
      {
        asked = request;
        return Task.FromResult(Result.Failure<ProviderProbeResult>(new DomainError(
            "ProviderNotConfigured", "no local model server address is configured.")));
      },
    });

    await vm.TestLocalServerCommand.ExecuteAsync(null);

    Assert.NotNull(asked);
    Assert.Null(asked.LocalServerAddress);
    Assert.Contains("address is configured", vm.LocalServerTestResult, StringComparison.Ordinal);
  }

  [Fact]
  public async Task EditingTheAddress_RetiresTheVerdictBesideIt()
  {
    SettingsViewModel vm = new(new SettingsValues
    {
      ProviderProbe = (_, _) => Task.FromResult(Result.Success(Probe(1))),
    })
    {
      LocalServerBaseUrl = "http://127.0.0.1:1234",
    };
    await vm.TestLocalServerCommand.ExecuteAsync(null);
    Assert.True(vm.HasLocalServerTestResult);

    vm.LocalServerBaseUrl = "http://127.0.0.1:1235";

    // A result describes the address that produced it.
    Assert.False(vm.HasLocalServerTestResult);
  }

  private static Task<Result<ProviderProbeResult>> NeverCalled(ProviderProbeRequest request,
      CancellationToken ct)
  {
    _ = request;
    _ = ct;
    return Task.FromResult(Result.Failure<ProviderProbeResult>(
        new DomainError("NotWired", "this test never pulls.")));
  }
}
