using eThangAgent.Desktop.ViewModels;
using eThangAgent.LlamaCpp.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Desktop.Tests;

// The Local models page: it reads the models directory, reports a machine without llama.cpp
// rather than starting anything, and tells the settings dialog which address the local server
// vendor now answers on.
public class LocalModelsPageTests
{
  private static Result<LlamaCppInstallation> NotFound(string? _)
      => Result.Failure<LlamaCppInstallation>(new DomainError(LlamaCppLocator.NotFoundCode,
          LlamaCppLocator.NotFoundMessage));

  [Fact]
  public async Task Load_ListsTheModelsInTheModelsDirectory()
  {
    DirectoryInfo directory = TestTempRoot.CreateDirectory("models");
    await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "tiny-Q4_K_M.gguf"),
        new byte[8], TestContext.Current.CancellationToken);
    using LocalModelsHost host = new();
    LocalModelsViewModel page = new(host, _ => Task.CompletedTask, NotFound)
    {
      ModelsDirectory = directory.FullName,
    };

    await page.LoadAsync();

    InstalledModelRow row = Assert.Single(page.InstalledModels);
    Assert.Equal("tiny-Q4_K_M", row.DisplayName);
    Assert.Equal("Q4_K_M", row.Quant);
    Assert.Contains("llama-server.exe", page.LlamaCppStatus, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Run_WithoutLlamaCpp_ReportsTheRefusalAndLeavesTheAddressAlone()
  {
    using LocalModelsHost host = new();
    string? applied = "unchanged";
    LocalModelsViewModel page = new(host,
        address =>
        {
          applied = address;
          return Task.CompletedTask;
        },
        NotFound);
    InstalledModelRow row = new(new InstalledModel("tiny.gguf", "tiny.gguf", 8, "Q4_K_M"));

    await page.RunCommand.ExecuteAsync(row);

    Assert.Contains("llama-server.exe", page.StatusText, StringComparison.Ordinal);
    Assert.Equal("unchanged", applied);
    Assert.False(page.IsServerRunning);
  }

  [Fact]
  public async Task Stop_ClearsTheLocalServerAddressAndAnnouncesIt()
  {
    using LocalModelsHost host = new();
    string? applied = "http://127.0.0.1:1234/";
    LocalServerAddressChanged? changed = null;
    LocalModelsViewModel page = new(host,
        address =>
        {
          applied = address;
          return Task.CompletedTask;
        },
        NotFound);
    page.AddressChanged += (_, announcement) => changed = announcement;

    await page.StopCommand.ExecuteAsync(null);

    Assert.Null(applied);
    Assert.NotNull(changed);
    Assert.Null(changed.Address);
    Assert.Equal("No llama.cpp server is running.", page.ServerStatusText);
  }

  [Fact]
  public void ASave_CarriesThePagesServerPathModelsDirectoryAndToken()
  {
    using LocalModelsHost host = new();
    SettingsViewModel vm = new(new SettingsValues
    {
      LocalModelsPage = () => new LocalModelsViewModel(host, _ => Task.CompletedTask, NotFound),
    });
    SettingsUpdate? saved = null;
    vm.SaveRequested += (_, update) => saved = update;
    vm.LocalModelsPage!.ServerPath = "  C:\\llama\\llama-server.exe  ";
    vm.LocalModelsPage.ModelsDirectory = "  D:\\models  ";
    vm.LocalModelsPage.HuggingFaceToken = "  hf_token  ";

    vm.SaveCommand.Execute(null);

    Assert.NotNull(saved);
    Assert.Equal("C:\\llama\\llama-server.exe", saved.LlamaCppServerPath);
    Assert.Equal("D:\\models", saved.LlamaCppModelsDirectory);
    Assert.Equal("hf_token", saved.HuggingFaceToken);
  }

  [Fact]
  public void ASave_WithoutThePage_KeepsTheStoredValues()
  {
    SettingsViewModel vm = new(new SettingsValues
    {
      LlamaCppServerPath = "C:\\llama\\llama-server.exe",
      LlamaCppModelsDirectory = "D:\\models",
      HuggingFaceToken = "hf_token",
    });
    SettingsUpdate? saved = null;
    vm.SaveRequested += (_, update) => saved = update;

    vm.SaveCommand.Execute(null);

    Assert.NotNull(saved);
    Assert.Equal("C:\\llama\\llama-server.exe", saved.LlamaCppServerPath);
    Assert.Equal("D:\\models", saved.LlamaCppModelsDirectory);
    Assert.Equal("hf_token", saved.HuggingFaceToken);
  }

  [Fact]
  public async Task AnAddressChangeFromThePage_UpdatesTheLocalServerField()
  {
    using LocalModelsHost host = new();
    LocalModelsViewModel page = new(host, _ => Task.CompletedTask, NotFound);
    SettingsViewModel vm = new(new SettingsValues
    {
      LocalServerBaseUrl = "http://127.0.0.1:1234/",
      LocalModelsPage = () => page,
    });

    await page.StopCommand.ExecuteAsync(null);

    Assert.Equal(string.Empty, vm.LocalServerBaseUrl);
  }
}
