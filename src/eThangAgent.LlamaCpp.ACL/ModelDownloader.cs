using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using eThangAgent.SharedKernel;

namespace eThangAgent.LlamaCpp.ACL;

/// <summary>Downloads one GGUF file from Hugging Face into the models directory.
///     <para>A PARTIAL FILE IS RESUMED, NOT RESTARTED: the bytes land in a '.part' file and
///     the request asks for the remainder with a Range header, so an interrupted multi-gigabyte
///     download continues where it stopped. The finished file is renamed into place in one
///     move, so a model the picker lists is always a complete file.</para>
///     <para>DISK SPACE IS CHECKED BEFORE THE FIRST BYTE IS ASKED FOR: running out halfway
///     through a download wastes the bytes already fetched, and the refusal names the shortfall.
///     </para></summary>
/// <param name="http">The HTTP client every download goes through.</param>
/// <param name="baseUrl">The host every download is built on.</param>
/// <param name="token">The Hugging Face access token, or null for anonymous downloads.</param>
public sealed class ModelDownloader(HttpClient http, Uri baseUrl, string? token = null)
{
  /// <summary>Hugging Face's public host.</summary>
#pragma warning disable S1075 // the service's documented public host, not a machine-local path
  public const string DefaultBaseUrl = "https://huggingface.co/";
#pragma warning restore S1075

  /// <summary>The failure code a download that could not be completed reports.</summary>
  public const string DownloadFailedCode = "DownloadFailed";

  /// <summary>The failure code a download the disk cannot hold reports.</summary>
  public const string NotEnoughSpaceCode = "NotEnoughDiskSpace";

  /// <summary>The suffix a file carries while it is still arriving.</summary>
  public const string PartialSuffix = ".part";

  private const int BufferSize = 81920;

  private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
  private readonly Uri _baseUrl = baseUrl ?? throw new ArgumentNullException(nameof(baseUrl));
  private readonly string? _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();

  /// <summary>The downloader over Hugging Face's public host.</summary>
  /// <param name="http">The HTTP client every download goes through.</param>
  /// <param name="token">The Hugging Face access token, or null for anonymous downloads.
  ///     </param>
  public ModelDownloader(HttpClient http, string? token = null)
      : this(http, new Uri(DefaultBaseUrl), token)
  {
  }

  /// <summary>Downloads one file into <paramref name="modelsDirectory"/>, resuming a partial
  ///     file when one is there.</summary>
  /// <param name="file">The file to download.</param>
  /// <param name="modelsDirectory">The directory the finished file lands in.</param>
  /// <param name="progress">The progress sink, or null when nothing is watching.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<InstalledModel>> DownloadAsync(ModelRepoFile file,
      string modelsDirectory, IProgress<ModelDownloadProgress>? progress = null,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentException.ThrowIfNullOrWhiteSpace(modelsDirectory);
    Result<string> name = ValidatedName(file);
    if (!name.IsSuccess)
    {
      return Result.Failure<InstalledModel>(name.Error);
    }

    string fileName = name.Value;
    string target = Path.Combine(modelsDirectory, fileName);
    string partial = target + PartialSuffix;
    _ = Directory.CreateDirectory(modelsDirectory);

    long already = File.Exists(partial) ? new FileInfo(partial).Length : 0;
    if (file.SizeBytes > 0 && already >= file.SizeBytes)
    {
      return Finish(fileName, target, partial);
    }

    Result<bool> space = CheckSpace(target, file.SizeBytes, already);
    return !space.IsSuccess
        ? Result.Failure<InstalledModel>(space.Error)
        : await TransferAsync(file, fileName, target, partial, already, progress, ct)
            .ConfigureAwait(false);
  }

  /// <summary>The file's own name, or the refusal that says why it cannot be downloaded.
  ///     </summary>
  /// <param name="file">The file to check.</param>
  private static Result<string> ValidatedName(ModelRepoFile file)
  {
    if (!HuggingFaceCatalog.IsValidRepoId(file.RepoId))
    {
      return Result.Failure<string>(new DomainError(HuggingFaceCatalog.InvalidRepoCode,
          $"'{file.RepoId}' is not a Hugging Face repository id of the form owner/name."));
    }

    string fileName = Path.GetFileName(file.FileName);
    return fileName.Length == 0 || !fileName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
        ? Result.Failure<string>(new DomainError(DownloadFailedCode,
            $"'{file.FileName}' is not a GGUF file."))
        : Result.Success(fileName);
  }

  /// <summary>Sends the download request and writes the response body into the partial file.
  ///     </summary>
  /// <param name="file">The file being downloaded.</param>
  /// <param name="fileName">The file's name.</param>
  /// <param name="target">The path the finished file takes.</param>
  /// <param name="partial">The partial file the bytes land in.</param>
  /// <param name="already">The bytes already in the partial file.</param>
  /// <param name="progress">The progress sink, or null.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<InstalledModel>> TransferAsync(ModelRepoFile file, string fileName,
      string target, string partial, long already, IProgress<ModelDownloadProgress>? progress,
      CancellationToken ct)
  {
    using HttpRequestMessage request = Request(file.RepoId, fileName, already);
    HttpResponseMessage response;
    try
    {
      response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
          .ConfigureAwait(false);
    }
    catch (HttpRequestException ex)
    {
      return Result.Failure<InstalledModel>(new DomainError(DownloadFailedCode,
          $"the download could not start: {ex.Message}"));
    }

    using (response)
    {
      if (response.StatusCode is HttpStatusCode.RequestedRangeNotSatisfiable && already > 0)
      {
        return Finish(fileName, target, partial);
      }

      if (!response.IsSuccessStatusCode)
      {
        return Result.Failure<InstalledModel>(new DomainError(DownloadFailedCode,
            Refusal(response.StatusCode)));
      }

      bool append = response.StatusCode is HttpStatusCode.PartialContent && already > 0;
      long offset = append ? already : 0;
      long total = TotalBytes(response, file.SizeBytes, offset);
      Result<bool> written = await WriteAsync(response, partial, offset, total, progress, ct)
          .ConfigureAwait(false);
      if (!written.IsSuccess)
      {
        return Result.Failure<InstalledModel>(written.Error);
      }
    }

    return Finish(fileName, target, partial);
  }

  /// <summary>The GET request for one file, asking for the remainder when a partial file is
  ///     already there.</summary>
  /// <param name="repoId">The repository the file belongs to.</param>
  /// <param name="fileName">The file's name.</param>
  /// <param name="already">The bytes already downloaded.</param>
  private HttpRequestMessage Request(string repoId, string fileName, long already)
  {
    UriBuilder builder = new(_baseUrl)
    {
      Path = $"{_baseUrl.AbsolutePath.TrimEnd('/')}/{repoId}/resolve/main/{fileName}",
    };
    HttpRequestMessage request = new(HttpMethod.Get, builder.Uri);
    if (_token is not null)
    {
      request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
    }

    if (already > 0)
    {
      request.Headers.Range = new RangeHeaderValue(already, null);
    }

    return request;
  }

  /// <summary>The file's total size, from the response when it states one and from the file's
  ///     own listing otherwise.</summary>
  /// <param name="response">The download response.</param>
  /// <param name="listed">The size the file listing stated, or zero.</param>
  /// <param name="offset">The bytes already downloaded before this response.</param>
  private static long TotalBytes(HttpResponseMessage response, long listed, long offset)
      => response.Content.Headers.ContentLength is { } stated ? offset + stated : listed;

  /// <summary>Why the service refused the download, in the user's terms.</summary>
  /// <param name="status">The status the service answered with.</param>
  private static string Refusal(HttpStatusCode status)
      => status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
          ? "Hugging Face refused the download; a gated repository needs an access token."
          : $"Hugging Face returned {(int)status}.";

  /// <summary>Streams the response body into the partial file, reporting progress as it goes.
  ///     </summary>
  /// <param name="response">The response whose body is the file.</param>
  /// <param name="partial">The partial file to write.</param>
  /// <param name="offset">The bytes already in the partial file.</param>
  /// <param name="total">The file's total size, or zero when unknown.</param>
  /// <param name="progress">The progress sink, or null.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<Result<bool>> WriteAsync(HttpResponseMessage response, string partial,
      long offset, long total, IProgress<ModelDownloadProgress>? progress, CancellationToken ct)
  {
    try
    {
      using Stream body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
      using FileStream file = new(partial, offset > 0 ? FileMode.Append : FileMode.Create,
          FileAccess.Write, FileShare.None, BufferSize);
      byte[] buffer = new byte[BufferSize];
      long received = offset;
      while (true)
      {
        int read = await body.ReadAsync(buffer, ct).ConfigureAwait(false);
        if (read == 0)
        {
          break;
        }

        await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        received += read;
        progress?.Report(new ModelDownloadProgress(received, total));
      }

      return Result.Success(true);
    }
    catch (Exception ex) when (ex is HttpRequestException or IOException)
    {
      return Result.Failure<bool>(new DomainError(DownloadFailedCode,
          $"the download was interrupted: {ex.Message}"));
    }
  }

  /// <summary>Moves the finished partial file into place and describes it.</summary>
  /// <param name="fileName">The file's name.</param>
  /// <param name="target">The path the finished file takes.</param>
  /// <param name="partial">The partial file the bytes are in.</param>
  private static Result<InstalledModel> Finish(string fileName, string target, string partial)
  {
    if (!File.Exists(partial))
    {
      return Result.Failure<InstalledModel>(new DomainError(DownloadFailedCode,
          $"the download of '{fileName}' left no file behind."));
    }

    File.Move(partial, target, overwrite: true);
    long size = new FileInfo(target).Length;
    return Result.Success(new InstalledModel(fileName, target, size, ModelQuant.Of(fileName)));
  }

  /// <summary>Refuses a download the destination drive cannot hold.</summary>
  /// <param name="target">The path the finished file takes.</param>
  /// <param name="totalBytes">The file's size, or zero when unknown.</param>
  /// <param name="already">The bytes already downloaded.</param>
  private static Result<bool> CheckSpace(string target, long totalBytes, long already)
  {
    if (totalBytes <= 0)
    {
      return Result.Success(true);
    }

    string root = Path.GetPathRoot(Path.GetFullPath(target)) ?? string.Empty;
    if (root.Length == 0)
    {
      return Result.Success(true);
    }

    long needed = totalBytes - already;
    long free = new DriveInfo(root).AvailableFreeSpace;
    return free >= needed
        ? Result.Success(true)
        : Result.Failure<bool>(new DomainError(NotEnoughSpaceCode,
            $"the download needs {Gigabytes(needed)} more, and the drive at {root} has "
            + $"{Gigabytes(free)} free."));
  }

  /// <summary>A byte count in gigabytes, to one decimal place, for a refusal the user reads.
  ///     </summary>
  /// <param name="bytes">The byte count.</param>
  private static string Gigabytes(long bytes)
      => (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
}
