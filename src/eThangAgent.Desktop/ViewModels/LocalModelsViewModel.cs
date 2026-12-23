using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eThangAgent.LlamaCpp.ACL;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>The address the running llama.cpp server answers on, or null when it stopped.
///     </summary>
/// <param name="Address">The address the local server vendor now answers on, or null.</param>
internal sealed record LocalServerAddressChanged(string? Address);

/// <summary>One Hugging Face repository the search found.</summary>
/// <param name="repo">The repository.</param>
internal sealed class ModelRepoRow(ModelRepo repo)
{
  /// <summary>The repository.</summary>
  public ModelRepo Repo { get; } = repo;

  /// <summary>The repository id, as owner/name.</summary>
  public string Id => Repo.Id;

  /// <summary>How many times the repository has been downloaded, in words.</summary>
  public string DownloadsText =>
      Repo.Downloads.ToString("N0", CultureInfo.InvariantCulture) + " downloads";
}

/// <summary>One downloadable GGUF file inside the selected repository.</summary>
/// <param name="file">The file.</param>
internal sealed class ModelFileRow(ModelRepoFile file)
{
  /// <summary>The file.</summary>
  public ModelRepoFile File { get; } = file;

  /// <summary>The file's name.</summary>
  public string FileName => File.FileName;

  /// <summary>The quantization the file name states.</summary>
  public string Quant => File.Quant;

  /// <summary>The file's size, in words.</summary>
  public string SizeText => ModelSizeText.Format(File.SizeBytes);
}

/// <summary>One GGUF file already in the models directory.</summary>
/// <param name="model">The installed model.</param>
internal sealed class InstalledModelRow(InstalledModel model)
{
  /// <summary>The installed model.</summary>
  public InstalledModel Model { get; } = model;

  /// <summary>The name the server lists the model under.</summary>
  public string DisplayName => Model.DisplayName;

  /// <summary>The quantization the file name states.</summary>
  public string Quant => Model.Quant;

  /// <summary>The file's size, in words.</summary>
  public string SizeText => ModelSizeText.Format(Model.SizeBytes);
}

/// <summary>A byte count in the units a person reads it in.</summary>
internal static class ModelSizeText
{
  /// <summary>The count in GB or MB, to one decimal place, or 'unknown' when it is zero.
  ///     </summary>
  /// <param name="bytes">The byte count.</param>
  public static string Format(long bytes)
  {
    if (bytes <= 0)
    {
      return "unknown size";
    }

    double gigabytes = bytes / 1024.0 / 1024.0 / 1024.0;
    return gigabytes >= 1.0
        ? gigabytes.ToString("0.0", CultureInfo.InvariantCulture) + " GB"
        : (bytes / 1024.0 / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " MB";
  }
}

/// <summary>The Local models page of the settings window: finds llama.cpp on this machine,
///     searches Hugging Face for GGUF models, downloads them into the models directory, and
///     starts and stops a llama.cpp server for an installed model.
///     <para>RUNNING A MODEL IS AN ACTION WITH AN EFFECT, NOT A FORM FIELD: starting a server
///     points the local server vendor at the address it listens on immediately, through the
///     host's apply callback, so the model is in the picker without a restart. The address
///     field on the API Keys page is updated through <see cref="AddressChanged"/> so a later
///     Save writes the address the server actually answers on.</para>
///     <para>THE PAGE PERSISTS NOTHING ITSELF: the settings dialog's one Save writes the
///     server path, the models directory and the access token, exactly as it writes every
///     other field.</para></summary>
internal sealed partial class LocalModelsViewModel : ObservableObject
{
  private readonly LocalModelsHost _host;
  private readonly Func<string?, Task> _applyAddressAsync;
  private readonly Func<string?, Result<LlamaCppInstallation>> _locate;

  /// <summary>Raised when the running server's address changes: the address the local server
  ///     vendor now answers on, or null when the server stopped.</summary>
  public event EventHandler<LocalServerAddressChanged>? AddressChanged;

  /// <param name="host">The process's llama.cpp runtime.</param>
  /// <param name="applyAddressAsync">Applies the address a server answers on, or null when it
  ///     stopped, to the local server vendor.</param>
  /// <param name="locate">Finds llama-server for a configured path, or null to search this
  ///     machine. A test injects one so detection does not depend on what is installed.</param>
  public LocalModelsViewModel(LocalModelsHost host, Func<string?, Task> applyAddressAsync,
      Func<string?, Result<LlamaCppInstallation>>? locate = null)
  {
    _host = host ?? throw new ArgumentNullException(nameof(host));
    _applyAddressAsync = applyAddressAsync ?? throw new ArgumentNullException(nameof(applyAddressAsync));
    _locate = locate ?? host.Locator.Locate;
    LoadCommand = new AsyncRelayCommand(LoadAsync);
    DetectCommand = new AsyncRelayCommand(DetectAsync);
    SearchCommand = new AsyncRelayCommand(SearchAsync, () => CanSearch);
    SelectRepoCommand = new AsyncRelayCommand<ModelRepoRow>(SelectRepoAsync);
    DownloadCommand = new AsyncRelayCommand<ModelFileRow>(DownloadAsync);
    RunCommand = new AsyncRelayCommand<InstalledModelRow>(RunAsync);
    StopCommand = new AsyncRelayCommand(StopAsync, () => IsServerRunning && !IsBusy);
    RefreshInstalledCommand = new AsyncRelayCommand(RefreshInstalledAsync);
  }

  /// <summary>The llama-server path the user configured, or blank to search PATH and the
  ///     conventional install directories.</summary>
  [ObservableProperty]
  public partial string ServerPath { get; set; } = string.Empty;

  /// <summary>The directory downloaded models land in.</summary>
  [ObservableProperty]
  public partial string ModelsDirectory { get; set; } = ModelLibrary.DefaultDirectory;

  /// <summary>The Hugging Face access token, or blank for anonymous requests.</summary>
  [ObservableProperty]
  public partial string HuggingFaceToken { get; set; } = string.Empty;

  /// <summary>What the user typed into the Hugging Face search box.</summary>
  [ObservableProperty]
  public partial string SearchText { get; set; } = string.Empty;

  /// <summary>What the last llama.cpp detection found, or the refusal that says why nothing
  ///     was found.</summary>
  [ObservableProperty]
  public partial string? LlamaCppStatus { get; set; }

  /// <summary>The line under the page: what the last action did, or why it failed.</summary>
  [ObservableProperty]
  public partial string? StatusText { get; set; }

  /// <summary>How far the download in flight has got, or null when none is running.</summary>
  [ObservableProperty]
  public partial string? DownloadText { get; set; }

  /// <summary>True while a search, a file listing or a server start is in flight.</summary>
  [ObservableProperty]
  public partial bool IsBusy { get; set; }

  /// <summary>True while a model download is in flight.</summary>
  [ObservableProperty]
  public partial bool IsDownloading { get; set; }

  /// <summary>True while a llama.cpp server this app started is running.</summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ServerStatusText))]
  public partial bool IsServerRunning { get; set; }

  /// <summary>The model the running server was started with, or null when none is running.
  ///     </summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ServerStatusText))]
  public partial string? RunningModelName { get; set; }

  /// <summary>The address the running server answers on, or null when none is running.
  ///     </summary>
  [ObservableProperty]
  [NotifyPropertyChangedFor(nameof(ServerStatusText))]
  public partial string? ServerAddress { get; set; }

  /// <summary>What the running server is doing, in one line.</summary>
  public string ServerStatusText => IsServerRunning
      ? $"Running {RunningModelName} at {ServerAddress}."
      : "No llama.cpp server is running.";

  /// <summary>The repositories the last search found.</summary>
  public ObservableCollection<ModelRepoRow> SearchResults { get; } = [];

  /// <summary>The GGUF files the selected repository publishes.</summary>
  public ObservableCollection<ModelFileRow> RepoFiles { get; } = [];

  /// <summary>The models already in the models directory.</summary>
  public ObservableCollection<InstalledModelRow> InstalledModels { get; } = [];

  /// <summary>Reads the machine state the page opens on.</summary>
  public IAsyncRelayCommand LoadCommand { get; }

  /// <summary>Looks for llama-server again with the path in the field.</summary>
  public IAsyncRelayCommand DetectCommand { get; }

  /// <summary>Searches Hugging Face for GGUF repositories.</summary>
  public IAsyncRelayCommand SearchCommand { get; }

  /// <summary>Lists the GGUF files one repository publishes.</summary>
  public IAsyncRelayCommand<ModelRepoRow> SelectRepoCommand { get; }

  /// <summary>Downloads one file into the models directory.</summary>
  public IAsyncRelayCommand<ModelFileRow> DownloadCommand { get; }

  /// <summary>Starts a llama.cpp server for one installed model and points the local server
  ///     vendor at it.</summary>
  public IAsyncRelayCommand<InstalledModelRow> RunCommand { get; }

  /// <summary>Stops the running llama.cpp server.</summary>
  public IAsyncRelayCommand StopCommand { get; }

  /// <summary>Re-reads the models directory.</summary>
  public IAsyncRelayCommand RefreshInstalledCommand { get; }

  /// <summary>Whether a search can run: something is typed and nothing else is in flight.
  ///     </summary>
  public bool CanSearch => !IsBusy && SearchText.Trim().Length > 0;

  /// <summary>Reads the machine state the page opens on: the llama.cpp install, the installed
  ///     models, and whether a server is running.</summary>
  public async Task LoadAsync()
  {
    await DetectAsync().ConfigureAwait(true);
    await RefreshInstalledAsync().ConfigureAwait(true);
    IsServerRunning = _host.Server.IsRunning;
    RunningModelName = _host.Server.RunningModel?.DisplayName;
    ServerAddress = _host.Server.Address?.ToString();
  }

  private Task DetectAsync()
  {
    Result<LlamaCppInstallation> found = _locate(ServerPath);
    LlamaCppStatus = found.IsSuccess
        ? $"llama.cpp found: {found.Value.ServerPath}"
        : found.Error.Message;
    return Task.CompletedTask;
  }

  private async Task SearchAsync()
  {
    if (IsBusy)
    {
      return;
    }

    IsBusy = true;
    StatusText = "Searching Hugging Face...";
    try
    {
      Result<IReadOnlyList<ModelRepo>> found =
          await _host.Catalog(Token).SearchAsync(SearchText, CancellationToken.None);
      SearchResults.Clear();
      RepoFiles.Clear();
      if (found.IsSuccess)
      {
        foreach (ModelRepo repo in found.Value)
        {
          SearchResults.Add(new ModelRepoRow(repo));
        }

        StatusText = found.Value.Count == 0 ? "No GGUF repositories matched." : null;
      }
      else
      {
        StatusText = found.Error.Message;
      }
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task SelectRepoAsync(ModelRepoRow? row)
  {
    if (row is null || IsBusy)
    {
      return;
    }

    IsBusy = true;
    StatusText = $"Reading {row.Id}...";
    try
    {
      Result<IReadOnlyList<ModelRepoFile>> files =
          await _host.Catalog(Token).ListFilesAsync(row.Id, CancellationToken.None);
      RepoFiles.Clear();
      if (files.IsSuccess)
      {
        foreach (ModelRepoFile file in files.Value)
        {
          RepoFiles.Add(new ModelFileRow(file));
        }

        StatusText = files.Value.Count == 0
            ? "This repository publishes no whole GGUF files."
            : null;
      }
      else
      {
        StatusText = files.Error.Message;
      }
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task DownloadAsync(ModelFileRow? row)
  {
    if (row is null || IsDownloading)
    {
      return;
    }

    IsDownloading = true;
    StatusText = null;
    DownloadText = $"Starting {row.FileName}...";
    try
    {
      Progress<ModelDownloadProgress> progress = new(report => DownloadText =
          $"{row.FileName}: {ModelSizeText.Format(report.BytesReceived)} of "
          + ModelSizeText.Format(report.TotalBytes));
      Result<InstalledModel> downloaded = await _host.Downloader(Token).DownloadAsync(
          row.File, ModelsDirectory, progress, CancellationToken.None);
      DownloadText = null;
      if (downloaded.IsSuccess)
      {
        StatusText = $"Downloaded {downloaded.Value.DisplayName}.";
        await RefreshInstalledAsync().ConfigureAwait(true);
      }
      else
      {
        StatusText = downloaded.Error.Message;
      }
    }
    finally
    {
      IsDownloading = false;
    }
  }

  private async Task RunAsync(InstalledModelRow? row)
  {
    if (row is null || IsBusy)
    {
      return;
    }

    Result<LlamaCppInstallation> found = _locate(ServerPath);
    if (!found.IsSuccess)
    {
      StatusText = found.Error.Message;
      return;
    }

    IsBusy = true;
    StatusText = $"Starting {row.DisplayName}...";
    try
    {
      Result<Uri> started = await _host.Server.StartAsync(found.Value, row.Model,
          LlamaCppServer.DefaultContextLength, LlamaCppServer.DefaultGpuLayers, CancellationToken.None);
      if (!started.IsSuccess)
      {
        StatusText = started.Error.Message;
        return;
      }

      string address = started.Value.ToString();
      IsServerRunning = true;
      RunningModelName = row.DisplayName;
      ServerAddress = address;
      StatusText = $"{row.DisplayName} is running at {address}.";
      await _applyAddressAsync(address).ConfigureAwait(true);
      AddressChanged?.Invoke(this, new LocalServerAddressChanged(address));
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task StopAsync()
  {
    if (IsBusy)
    {
      return;
    }

    IsBusy = true;
    try
    {
      await _host.Server.StopAsync(CancellationToken.None);
      IsServerRunning = false;
      RunningModelName = null;
      ServerAddress = null;
      StatusText = "The llama.cpp server stopped.";
      await _applyAddressAsync(null).ConfigureAwait(true);
      AddressChanged?.Invoke(this, new LocalServerAddressChanged(null));
    }
    finally
    {
      IsBusy = false;
    }
  }

  private Task RefreshInstalledAsync()
  {
    InstalledModels.Clear();
    Result<IReadOnlyList<InstalledModel>> listed = ModelLibrary.List(ModelsDirectory);
    if (!listed.IsSuccess)
    {
      StatusText = listed.Error.Message;
      return Task.CompletedTask;
    }

    foreach (InstalledModel model in listed.Value)
    {
      InstalledModels.Add(new InstalledModelRow(model));
    }

    return Task.CompletedTask;
  }

  private string? Token => string.IsNullOrWhiteSpace(HuggingFaceToken) ? null : HuggingFaceToken.Trim();

  partial void OnSearchTextChanged(string value) => SearchCommand.NotifyCanExecuteChanged();

  partial void OnIsBusyChanged(bool value)
  {
    SearchCommand.NotifyCanExecuteChanged();
    StopCommand.NotifyCanExecuteChanged();
  }

  partial void OnIsServerRunningChanged(bool value) => StopCommand.NotifyCanExecuteChanged();
}
