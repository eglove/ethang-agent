using System.Text;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Web.ACL;

/// <summary><see cref="IHttpRequestAccess"/> over HttpClient: sends one request with an
///     explicit method, headers, and optional body; follows redirects, enforces a body size
///     cap, decodes the response per its declared charset, and rejects binary bodies with a
///     typed error. Transport failures surface as typed errors, never exceptions.</summary>
public sealed class HttpRequestAccess : IHttpRequestAccess, IDisposable
{
  private const long MaxBodyBytes = 10 * 1024 * 1024;

  private readonly HttpClient _client = new(new HttpClientHandler
  {
    AllowAutoRedirect = true,
    AutomaticDecompression = System.Net.DecompressionMethods.All,
    CheckCertificateRevocationList = true,
  })
  {
    Timeout = Timeout.InfiniteTimeSpan, // budget authority is the tool's timeoutSeconds token
  };

  public void Dispose() => _client.Dispose();

  /// <inheritdoc />
  public async Task<Result<HttpResponse>> SendAsync(HttpRequestSpec spec, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(spec);
    try
    {
      return await SendCoreAsync(spec, ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      throw; // the tool layer converts an elapsed budget into Error [ToolTimeout]
    }
    catch (HttpRequestException ex)
    {
      return Failure(spec, ex);
    }
    catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
    {
      return Failure(spec, ex);
    }
  }

  private static Result<HttpResponse> Failure(HttpRequestSpec spec, Exception ex) =>
      Result.Failure<HttpResponse>(new DomainError("FetchFailed",
          $"Failed to send '{spec.Url}': {ex.Message}"));

  private async Task<Result<HttpResponse>> SendCoreAsync(HttpRequestSpec spec, CancellationToken ct)
  {
    using HttpRequestMessage request = new(new HttpMethod(spec.Method), spec.Url);
    request.Headers.UserAgent.ParseAdd("eThangAgent/1.0");
    if (spec.Body is not null)
    {
      request.Content = new StringContent(spec.Body, Encoding.UTF8);
    }

    ApplyHeaders(request, spec.Headers);

    using HttpResponseMessage response = await _client.SendAsync(
        request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

    string contentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
    if (!IsTextual(contentType))
    {
      return Result.Failure<HttpResponse>(new DomainError("UnsupportedMediaType",
          $"'{spec.Url}' responded with '{contentType}' (HTTP {(int)response.StatusCode} {response.ReasonPhrase}). " +
          "Only textual content is returned; binary bodies are rejected."));
    }

    Result<byte[]> body = await ReadBodyAsync(response, spec, ct).ConfigureAwait(false);
    return !body.IsSuccess
      ? Result.Failure<HttpResponse>(body.Error)
      : Result.Success(new HttpResponse(
          response.RequestMessage?.RequestUri ?? spec.Url,
          (int)response.StatusCode,
          response.ReasonPhrase ?? string.Empty,
          contentType,
          CollectHeaders(response),
          Decode(body.Value, contentType),
          body.Value.LongLength));
  }

  private static async Task<Result<byte[]>> ReadBodyAsync(
      HttpResponseMessage response, HttpRequestSpec spec, CancellationToken ct)
  {
    long declared = response.Content.Headers.ContentLength ?? -1;
    if (declared > MaxBodyBytes)
    {
      return Result.Failure<byte[]>(new DomainError("BodyTooLarge",
          $"'{spec.Url}' declares {declared} bytes, over the {MaxBodyBytes}-byte fetch cap."));
    }

    byte[] body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    return body.LongLength > MaxBodyBytes
      ? Result.Failure<byte[]>(new DomainError("BodyTooLarge",
          $"'{spec.Url}' transferred {body.LongLength} bytes, over the {MaxBodyBytes}-byte fetch cap."))
      : Result.Success(body);
  }

  private static void ApplyHeaders(HttpRequestMessage request, IReadOnlyDictionary<string, string> headers)
  {
    foreach (KeyValuePair<string, string> header in headers)
    {
      if (request.Headers.TryAddWithoutValidation(header.Key, header.Value))
      {
        continue;
      }

      request.Content ??= new StringContent(string.Empty, Encoding.UTF8);
      _ = request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
    }
  }

  private static Dictionary<string, string> CollectHeaders(HttpResponseMessage response)
  {
    Dictionary<string, string> headers = [];
    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers)
    {
      headers[header.Key] = string.Join(", ", header.Value);
    }

    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers)
    {
      headers[header.Key] = string.Join(", ", header.Value);
    }

    return headers;
  }

  private static bool IsTextual(string contentType)
  {
    string media = contentType.Split(';')[0].Trim().ToUpperInvariant();
    return media.StartsWith("TEXT/", StringComparison.Ordinal)
        || media.EndsWith("+XML", StringComparison.Ordinal)
        || media is "APPLICATION/JSON" or "APPLICATION/XML" or "APPLICATION/JAVASCRIPT"
            or "APPLICATION/YAML" or "APPLICATION/X-YAML" or "APPLICATION/XHTML+XML";
  }

  /// <summary>Decodes honoring a charset parameter when present; defaults to UTF-8,
  ///     falling back to replacement-safe UTF-8 for unknown charset names.</summary>
  private static string Decode(byte[] body, string contentType)
  {
    foreach (string part in contentType.Split(';'))
    {
      string trimmed = part.Trim();
      if (trimmed.StartsWith("charset=", StringComparison.OrdinalIgnoreCase))
      {
        string name = trimmed["charset=".Length..].Trim(' ', '"');
        try
        {
          return Encoding.GetEncoding(name).GetString(body);
        }
        catch (ArgumentException)
        {
          return Encoding.UTF8.GetString(body);
        }
      }
    }

    return Encoding.UTF8.GetString(body);
  }
}
