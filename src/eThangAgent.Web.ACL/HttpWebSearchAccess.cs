using System.Net;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Web.ACL;

/// <summary><see cref="IWebSearchAccess"/> over the free HTML endpoints of three engines:
///     DuckDuckGo (POST html.duckduckgo.com/html/), Bing (GET www.bing.com/search), and Brave
///     (GET search.brave.com/search). The engines are queried in that order; one that refuses
///     (rate limit, captcha, HTTP failure, transport error) is recorded and the next is tried.
///     A search every engine refused is a typed SearchFailed error naming each engine's
///     reason. Parsing is structural over each engine's result markup (HtmlAgilityPack), and
///     redirect wrappers are decoded to the destination URL.</summary>
public sealed class HttpWebSearchAccess : IWebSearchAccess, IDisposable
{
  private readonly HttpClient _client = new(new HttpClientHandler
  {
    AllowAutoRedirect = true,
    AutomaticDecompression = DecompressionMethods.All,
    CheckCertificateRevocationList = true,
  })
  {
    Timeout = Timeout.InfiniteTimeSpan, // budget authority is the tool's timeoutSeconds token
  };

  private readonly IReadOnlyList<ISearchEngine> _engines;

  public HttpWebSearchAccess()
      : this([new DuckDuckGoEngine(), new BingEngine(), new BraveEngine()])
  {
  }

  internal HttpWebSearchAccess(IReadOnlyList<ISearchEngine> engines) => _engines = engines;

  public void Dispose() => _client.Dispose();

  public async Task<Result<WebSearchResponse>> SearchAsync(string query, int maxResults, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(query);
    List<string> skipped = [];
    foreach (ISearchEngine engine in _engines)
    {
      Result<IReadOnlyList<WebSearchResult>> outcome = await SearchEngineAsync(engine, query, ct).ConfigureAwait(false);
      if (outcome.IsSuccess)
      {
        return Result.Success(new WebSearchResponse(engine.Name, [.. outcome.Value.Take(maxResults)], skipped));
      }

      skipped.Add($"{engine.Name}: {outcome.Error.Message}");
    }

    return Result.Failure<WebSearchResponse>(new DomainError("SearchFailed",
        "every search engine failed: " + string.Join("; ", skipped)));
  }

  private async Task<Result<IReadOnlyList<WebSearchResult>>> SearchEngineAsync(
      ISearchEngine engine, string query, CancellationToken ct)
  {
    try
    {
      return await engine.SearchAsync(_client, query, ct).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      throw; // the tool layer converts an elapsed budget into Error [ToolTimeout]
    }
    catch (HttpRequestException ex)
    {
      return Result.Failure<IReadOnlyList<WebSearchResult>>(new DomainError("Transport", ex.Message));
    }
    catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
    {
      return Result.Failure<IReadOnlyList<WebSearchResult>>(new DomainError("Transport", ex.Message));
    }
  }
}

/// <summary>One search engine behind <see cref="HttpWebSearchAccess"/>: a name for the
///     annotation and the query that returns its parsed results or the reason it refused.
///     </summary>
internal interface ISearchEngine
{
  string Name { get; }

  Task<Result<IReadOnlyList<WebSearchResult>>> SearchAsync(HttpClient client, string query, CancellationToken ct);
}

/// <summary>DuckDuckGo's HTML endpoint: a form POST of q= to html.duckduckgo.com/html/. A
///     202 is the anti-bot challenge (the same page the GET endpoint serves), reported as
///     rate-limited so the chain moves on.</summary>
internal sealed class DuckDuckGoEngine : ISearchEngine
{
  private const string Endpoint = "https://html.duckduckgo.com/html/";

  public string Name => "duckduckgo";

  public async Task<Result<IReadOnlyList<WebSearchResult>>> SearchAsync(HttpClient client, string query, CancellationToken ct)
  {
    using HttpRequestMessage request = new(HttpMethod.Post, Endpoint);
    request.Headers.UserAgent.ParseAdd(BrowserUserAgent.Value);
    request.Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("q", query)]);
    using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    return response.StatusCode != HttpStatusCode.OK
      ? Result.Failure<IReadOnlyList<WebSearchResult>>(new DomainError("RateLimited",
          $"rate-limited (HTTP {(int)response.StatusCode})"))
      : Result.Success(SearchResultParser.ParseDuckDuckGo(body));
  }
}

/// <summary>Bing's HTML results page. A non-200 is an HTTP failure; the page's redirect
///     wrappers (www.bing.com/ck/a?...&amp;u=a1&lt;base64url&gt;) are decoded to the destination.
///     </summary>
internal sealed class BingEngine : ISearchEngine
{
  private const string Endpoint = "https://www.bing.com/search?q=";

  public string Name => "bing";

  public async Task<Result<IReadOnlyList<WebSearchResult>>> SearchAsync(HttpClient client, string query, CancellationToken ct)
  {
    using HttpRequestMessage request = new(HttpMethod.Get, Endpoint + Uri.EscapeDataString(query));
    request.Headers.UserAgent.ParseAdd(BrowserUserAgent.Value);
    using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    return response.StatusCode != HttpStatusCode.OK
      ? Result.Failure<IReadOnlyList<WebSearchResult>>(new DomainError("HttpError",
          $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}"))
      : Result.Success(SearchResultParser.ParseBing(body));
  }
}

/// <summary>Brave's HTML results page. A captcha page is reported as a refusal so the chain
///     reports it rather than returning an empty success.</summary>
internal sealed class BraveEngine : ISearchEngine
{
  private const string Endpoint = "https://search.brave.com/search?q=";

  public string Name => "brave";

  public async Task<Result<IReadOnlyList<WebSearchResult>>> SearchAsync(HttpClient client, string query, CancellationToken ct)
  {
    using HttpRequestMessage request = new(HttpMethod.Get, Endpoint + Uri.EscapeDataString(query));
    request.Headers.UserAgent.ParseAdd(BrowserUserAgent.Value);
    using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    if (response.StatusCode != HttpStatusCode.OK)
    {
      return Result.Failure<IReadOnlyList<WebSearchResult>>(new DomainError("HttpError",
          $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}"));
    }

    IReadOnlyList<WebSearchResult> results = SearchResultParser.ParseBrave(body);
    return results.Count == 0 && body.Contains("captcha", StringComparison.OrdinalIgnoreCase)
      ? Result.Failure<IReadOnlyList<WebSearchResult>>(new DomainError("Captcha", "captcha challenge"))
      : Result.Success(results);
  }
}

/// <summary>The browser User-Agent the engines' HTML endpoints answer to; the default
///     eThangAgent UA is refused by all three.</summary>
internal static class BrowserUserAgent
{
  public const string Value =
      "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
}
