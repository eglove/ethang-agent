using eThangAgent.LlamaCpp.ACL;

namespace eThangAgent.Desktop;

/// <summary>The process's llama.cpp runtime: one HTTP client, one locator, and the one server
///     process host. A server started from the settings window keeps running after the dialog
///     closes, and the workspace host stops it when the workspace or the app closes.</summary>
internal sealed class LocalModelsHost : IDisposable
{
  private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(30) };
  private bool _disposed;

  public LocalModelsHost()
  {
    Locator = new LlamaCppLocator();
    Server = new LlamaCppServer(_http);
  }

  /// <summary>Finds llama.cpp's server executable on this machine.</summary>
  public LlamaCppLocator Locator { get; }

  /// <summary>The one llama.cpp server process this app runs.</summary>
  public LlamaCppServer Server { get; }

  /// <summary>A Hugging Face catalog over this process's client, with the user's token when
  ///     one is configured.</summary>
  /// <param name="token">The Hugging Face access token, or null for anonymous requests.</param>
  public HuggingFaceCatalog Catalog(string? token)
      => new(_http, new Uri(HuggingFaceCatalog.DefaultBaseUrl), token);

  /// <summary>A model downloader over this process's client, with the user's token when one
  ///     is configured.</summary>
  /// <param name="token">The Hugging Face access token, or null for anonymous downloads.</param>
  public ModelDownloader Downloader(string? token)
      => new(_http, new Uri(ModelDownloader.DefaultBaseUrl), token);

  /// <summary>Stops the running server and releases the HTTP client.</summary>
  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    Server.Dispose();
    _http.Dispose();
  }
}
