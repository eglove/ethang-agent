using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Local.ACL;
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

  /// <summary>A discovery that reports the servers named, and counts how often it was asked.
  ///     </summary>
  /// <param name="calls">Receives one count per probe.</param>
  /// <param name="servers">The servers to report.</param>
  private static Func<CancellationToken, Task<IReadOnlyList<DiscoveredLocalServer>>> Discovery(
      List<int> calls, params DiscoveredLocalServer[] servers)
      => ct =>
      {
        _ = ct;
        calls.Add(1);
        return Task.FromResult<IReadOnlyList<DiscoveredLocalServer>>(servers);
      };

  private static DiscoveredLocalServer Found(string name, string address, int models)
      => new(name, new Uri(address), models);

  [Fact]
  public void AHostWithNoDiscovery_OffersNoDetect()
  {
    SettingsViewModel vm = new(new SettingsValues());

    Assert.False(vm.CanDetectLocalServer);
  }

  [Fact]
  public void AHostWithADiscovery_OffersDetect()
  {
    SettingsViewModel vm = new(new SettingsValues { LocalServerDiscovery = Discovery([]) });

    Assert.True(vm.CanDetectLocalServer);
  }

  [Fact]
  public async Task Detect_ListsWhatAnswered_WithItsAddressAndModelCount()
  {
    SettingsViewModel vm = new(new SettingsValues
    {
      LocalServerDiscovery = Discovery([],
          Found("Llama (llama.app)", "http://127.0.0.1:9931/", 1),
          Found("LM Studio", "http://127.0.0.1:1234/", 3)),
    });

    await vm.DetectLocalServerCommand.ExecuteAsync(null);

    Assert.Equal(2, vm.LocalServerCandidates.Count);
    Assert.Equal("Llama (llama.app)", vm.LocalServerCandidates[0].Name);
    Assert.Equal("http://127.0.0.1:9931", vm.LocalServerCandidates[0].Address);
    Assert.Equal("1 model", vm.LocalServerCandidates[0].ModelCountText);
    Assert.Equal("3 models", vm.LocalServerCandidates[1].ModelCountText);
    Assert.True(vm.HasLocalServerDetectResult);
  }

  [Fact]
  public async Task Detect_ThatFindsNothing_SaysSo_AndLeavesTheVendorUnconfigured()
  {
    SettingsViewModel vm = new(new SettingsValues { LocalServerDiscovery = Discovery([]) });

    await vm.DetectLocalServerCommand.ExecuteAsync(null);

    Assert.Empty(vm.LocalServerCandidates);
    Assert.Contains("No local model server answered", vm.LocalServerDetectResult,
        StringComparison.Ordinal);
    Assert.Equal(string.Empty, vm.LocalServerBaseUrl);
  }

  [Fact]
  public async Task Use_FillsTheAddressField_AndNothingIsConfiguredUntilTheSave()
  {
    SettingsViewModel vm = new(new SettingsValues
    {
      LocalServerDiscovery = Discovery([], Found("Llama (llama.app)", "http://127.0.0.1:9931/", 1)),
    });
    await vm.DetectLocalServerCommand.ExecuteAsync(null);

    vm.UseLocalServerCommand.Execute(vm.LocalServerCandidates[0]);

    Assert.Equal("http://127.0.0.1:9931", vm.LocalServerBaseUrl);
    SettingsUpdate? saved = null;
    vm.SaveRequested += (_, update) => saved = update;
    vm.SaveCommand.Execute(null);
    Assert.Equal("http://127.0.0.1:9931", saved!.LocalServerBaseUrl);
  }

  [Fact]
  public async Task OpeningTheDialogWithABlankAddress_ProbesOnce()
  {
    List<int> calls = [];
    SettingsViewModel vm = new(new SettingsValues
    {
      LocalServerDiscovery = Discovery(calls, Found("Ollama", "http://127.0.0.1:11434/", 2)),
    });

    await vm.LoadPagesAsync();
    await vm.LoadPagesAsync();

    Assert.Equal(1, Assert.Single(calls));
    Assert.Equal("Ollama", Assert.Single(vm.LocalServerCandidates).Name);
  }

  [Fact]
  public async Task OpeningTheDialogWithAnAddress_NeverProbesOverIt()
  {
    List<int> calls = [];
    SettingsViewModel vm = new(new SettingsValues
    {
      LocalServerBaseUrl = "http://192.168.1.9:8080",
      LocalServerDiscovery = Discovery(calls, Found("Ollama", "http://127.0.0.1:11434/", 2)),
    });

    await vm.LoadPagesAsync();

    Assert.Empty(calls);
    Assert.Equal("http://192.168.1.9:8080", vm.LocalServerBaseUrl);
  }
}
