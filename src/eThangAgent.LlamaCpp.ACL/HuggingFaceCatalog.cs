using System.Net;
using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.LlamaCpp.ACL;

/// <summary>Searches Hugging Face for GGUF repositories and lists the files one repository
///     publishes.
///     <para>THE SEARCH IS LIVE, NEVER A CURATED LIST: a built-in list of models is a claim
///     about someone else's repository that goes stale silently, so every result comes from
///     what Hugging Face answers now.</para>
///     <para>A REPOSITORY ID IS VALIDATED BEFORE IT REACHES A URL. A model name is untrusted
///     input typed by the user, and only 'owner/name' with the characters Hugging Face allows
///     in each segment is accepted, so a name cannot steer the request at another endpoint.
///     </para></summary>
/// <param name="http">The HTTP client every request goes through.</param>
/// <param name="baseUrl">The host every request is built on.</param>
/// <param name="token">The Hugging Face access token, or null for anonymous requests.</param>
public sealed class HuggingFaceCatalog(HttpClient http, Uri baseUrl, string? token = null)
{
  /// <summary>Hugging Face's public host.</summary>
#pragma warning disable S1075 // the service's documented public host, not a machine-local path
  public const string DefaultBaseUrl = "https://huggingface.co/";
#pragma warning restore S1075

  /// <summary>The failure code a search or a file listing reports when the service could not
  ///     be read.</summary>
  public const string UnavailableCode = "HuggingFaceUnavailable";

  /// <summary>The failure code a repository id that is not 'owner/name' reports.</summary>
  public const string InvalidRepoCode = "InvalidRepoId";

  /// <summary>How many repositories one search returns.</summary>
  private const int SearchLimit = 20;

  private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
  private readonly Uri _baseUrl = baseUrl ?? throw new ArgumentNullException(nameof(baseUrl));
  private readonly string? _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();

  /// <summary>The catalog over Hugging Face's public host.</summary>
  /// <param name="http">The HTTP client every request goes through.</param>
  /// <param name="token">The Hugging Face access token, or null for anonymous requests.
  ///     A gated repository answers only with a token that has accepted its terms.</param>
  public HuggingFaceCatalog(HttpClient http, string? token = null)
      : this(http, new Uri(DefaultBaseUrl), token)
  {
  }

  /// <summary>One endpoint under the configured host, keeping whatever path the host carries.
  ///     </summary>
  /// <param name="relative">The server-relative path, with or without a leading slash.</param>
  private Uri Endpoint(string relative)
  {
    UriBuilder builder = new(_baseUrl)
    {
      Path = $"{_baseUrl.AbsolutePath.TrimEnd('/')}/{relative.TrimStart('/')}",
    };
    return builder.Uri;
  }

  /// <summary>Searches Hugging Face's GGUF repositories, most downloaded first.</summary>
  /// <param name="query">What the user typed. Blank is refused: there is nothing to search
  ///     for.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<IReadOnlyList<ModelRepo>>> SearchAsync(string query,
      CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(query))
    {
      return Result.Failure<IReadOnlyList<ModelRepo>>(new DomainError("EmptyQuery",
          "enter a model name to search Hugging Face for."));
    }

    Uri url = Endpoint(
        $"api/models?search={Uri.EscapeDataString(query.Trim())}&filter=gguf&sort=downloads"
        + $"&direction=-1&limit={SearchLimit}");
    Result<string> body = await ReadAsync(url, ct).ConfigureAwait(false);
    return body.IsSuccess
        ? ParseSearch(body.Value)
        : Result.Failure<IReadOnlyList<ModelRepo>>(body.Error);
  }

  /// <summary>Lists the downloadable GGUF files one repository publishes.
  ///     <para>MULTI-PART FILES ARE LEFT OUT: a split GGUF is only usable with every part
  ///     present, and offering one part alone would hand the user a file llama.cpp cannot
  ///     load.</para></summary>
  /// <param name="repoId">The repository, as 'owner/name'.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<IReadOnlyList<ModelRepoFile>>> ListFilesAsync(string repoId,
      CancellationToken ct = default)
  {
    if (!IsValidRepoId(repoId))
    {
      return Result.Failure<IReadOnlyList<ModelRepoFile>>(new DomainError(InvalidRepoCode,
          $"'{repoId}' is not a Hugging Face repository id of the form owner/name."));
    }

    Uri url = Endpoint($"api/models/{repoId}/tree/main");
    Result<string> body = await ReadAsync(url, ct).ConfigureAwait(false);
    return body.IsSuccess
        ? ParseFiles(repoId, body.Value)
        : Result.Failure<IReadOnlyList<ModelRepoFile>>(body.Error);
  }

  /// <summary>True when <paramref name="repoId"/> is 'owner/name' with only the characters
  ///     Hugging Face allows in a repository name.</summary>
  /// <param name="repoId">The id to check.</param>
  public static bool IsValidRepoId(string? repoId)
  {
    if (string.IsNullOrWhiteSpace(repoId))
    {
      return false;
    }

    string[] segments = repoId.Split('/');
    return segments.Length == 2
        && segments.All(segment => segment.Length > 0
            && segment is not "." and not ".."
            && segment.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or '.'));
  }

  /// <summary>Reads one URL, or the named failure that says why it could not be read.</summary>
  /// <param name="url">The URL to read.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<string>> ReadAsync(Uri url, CancellationToken ct)
  {
    using HttpRequestMessage request = new(HttpMethod.Get, url);
    if (_token is not null)
    {
      request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
          "Bearer", _token);
    }

    HttpResponseMessage response;
    try
    {
      response = await _http.SendAsync(request, ct).ConfigureAwait(false);
    }
    catch (HttpRequestException ex)
    {
      return Result.Failure<string>(new DomainError(UnavailableCode,
          $"Hugging Face could not be reached: {ex.Message}"));
    }

    using (response)
    {
      string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
      if (response.IsSuccessStatusCode)
      {
        return Result.Success(body);
      }

      string detail = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
          ? "Hugging Face refused the request; a gated repository needs an access token."
          : $"Hugging Face returned {(int)response.StatusCode}.";
      return Result.Failure<string>(new DomainError(UnavailableCode, detail));
    }
  }

  /// <summary>The repositories a search response describes.</summary>
  /// <param name="body">The response body.</param>
  private static Result<IReadOnlyList<ModelRepo>> ParseSearch(string body)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(body);
      if (document.RootElement.ValueKind != JsonValueKind.Array)
      {
        return Result.Failure<IReadOnlyList<ModelRepo>>(new DomainError(UnavailableCode,
            "Hugging Face's search answer is not the documented shape."));
      }

      List<ModelRepo> repos = [];
      foreach (JsonElement element in document.RootElement.EnumerateArray())
      {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty("id", out JsonElement id)
            && id.ValueKind == JsonValueKind.String
            && id.GetString() is { Length: > 0 } repoId
            && IsValidRepoId(repoId))
        {
          repos.Add(new ModelRepo(repoId, Integer(element, "downloads"),
              Integer(element, "likes")));
        }
      }

      return Result.Success<IReadOnlyList<ModelRepo>>(repos);
    }
    catch (JsonException ex)
    {
      return Result.Failure<IReadOnlyList<ModelRepo>>(new DomainError(UnavailableCode,
          $"Hugging Face's search answer is not valid JSON: {ex.Message}"));
    }
  }

  /// <summary>The GGUF files a repository's tree lists, smallest first.</summary>
  /// <param name="repoId">The repository the tree belongs to.</param>
  /// <param name="body">The response body.</param>
  private static Result<IReadOnlyList<ModelRepoFile>> ParseFiles(string repoId, string body)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(body);
      if (document.RootElement.ValueKind != JsonValueKind.Array)
      {
        return Result.Failure<IReadOnlyList<ModelRepoFile>>(new DomainError(UnavailableCode,
            "the repository's file list is not the documented shape."));
      }

      List<ModelRepoFile> files = [];
      foreach (JsonElement element in document.RootElement.EnumerateArray())
      {
        if (element.ValueKind == JsonValueKind.Object
            && StringMember(element, "type") == "file"
            && StringMember(element, "path") is { Length: > 0 } path
            && path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
            && !IsSplitPart(path))
        {
          files.Add(new ModelRepoFile(repoId, path, Long(element, "size"), ModelQuant.Of(path)));
        }
      }

      return Result.Success<IReadOnlyList<ModelRepoFile>>(
          [.. files.OrderBy(file => file.SizeBytes).ThenBy(file => file.FileName, StringComparer.Ordinal)]);
    }
    catch (JsonException ex)
    {
      return Result.Failure<IReadOnlyList<ModelRepoFile>>(new DomainError(UnavailableCode,
          $"the repository's file list is not valid JSON: {ex.Message}"));
    }
  }

  /// <summary>True when the file name is one part of a split GGUF.</summary>
  /// <param name="path">The file's path inside the repository.</param>
  private static bool IsSplitPart(string path)
      => Path.GetFileName(path).Contains("-of-", StringComparison.OrdinalIgnoreCase);

  /// <summary>A string member's value, or null when the element states none.</summary>
  /// <param name="element">The element.</param>
  /// <param name="name">The member name.</param>
  private static string? StringMember(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
          ? value.GetString()
          : null;

  /// <summary>An integer member's value, or zero when the element states none.</summary>
  /// <param name="element">The element.</param>
  /// <param name="name">The member name.</param>
  private static int Integer(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value)
          && value.ValueKind == JsonValueKind.Number
          && value.TryGetInt32(out int stated)
              ? stated
              : 0;

  /// <summary>A long member's value, or zero when the element states none.</summary>
  /// <param name="element">The element.</param>
  /// <param name="name">The member name.</param>
  private static long Long(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value)
          && value.ValueKind == JsonValueKind.Number
          && value.TryGetInt64(out long stated)
              ? stated
              : 0;
}
