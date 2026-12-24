using System.Net;
using System.Text;
using System.Text.Json;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

#pragma warning disable CA2213 // _http is injected (DI-owned); only _gate is owned and disposed
namespace eThangAgent.Local.ACL;

/// <summary>Implements <see cref="IModelCatalog"/> by reading the model list a local server
///     publishes.
///     <para>TWO LISTS ARE READ, AND THEY ANSWER DIFFERENT QUESTIONS. <c>/api/v0/models</c> is
///     LM Studio's own list: it carries each model's context length, whether it is a chat model
///     or an embedding model, and whether it accepts images - the facts a selector needs.
///     <c>/v1/models</c> is the OpenAI-compatible list, which every such server publishes; it
///     carries ids and, on some servers, the model's context window and modalities too. The rich
///     list is preferred and the compatible one is the fallback, because a server that is not
///     LM Studio serves only the compatible one, and a catalog that demanded the rich one would
///     report such a server as broken.</para>
///     <para>A FAILED READ IS A NAMED FAILURE AND NEVER AN EMPTY CATALOG. 'This server serves no
///     chat models' and 'the server could not be reached' are different facts, and a surface that
///     showed the second as the first would tell the user their server has nothing to offer when
///     it is simply not running.</para>
///     <para>NO CURATED LIST IS EVER SUBSTITUTED: a static list is a claim about someone else's
///     machine that goes stale silently, so a failed read stays a failed read.</para></summary>
/// <param name="http">The HTTP client every read goes through.</param>
/// <param name="config">The address this catalog reads.</param>
/// <param name="cache">The persisted snapshot store, or null for a memory-only catalog.</param>
public sealed class LocalModelCatalog(
    HttpClient http,
    LocalServerConfiguration config,
    IModelCatalogCache? cache = null) : IModelCatalog, IDisposable
{
  /// <summary>The provider key this catalog's persisted snapshot is stored under.</summary>
  public const string ProviderKey = ModelVendors.Local;

  /// <summary>LM Studio's own model list, which carries the facts the compatible one omits.
  ///     </summary>
  private const string RichListPath = "api/v0/models";

  /// <summary>The OpenAI-compatible model list, which every such server serves.</summary>
  private const string CompatibleListPath = "v1/models";

  /// <summary>The running-model list Ollama publishes, stating each loaded model's window.
  ///     </summary>
  private const string RunningPath = "api/ps";

  /// <summary>The per-model detail endpoint Ollama publishes, stating the model's metadata.
  ///     </summary>
  private const string ShowPath = "api/show";

  private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
  private readonly LocalServerConfiguration _config =
      config ?? throw new ArgumentNullException(nameof(config));
  private readonly IModelCatalogCache? _cache = cache;
  private readonly SemaphoreSlim _gate = new(1, 1);

  /// <summary>The cache key: the provider id AND the address it was read from, so two servers
  ///     never serve each other's catalog.
  ///     <para>THE KEY IS REBUILT PER READ, not fixed at construction: the address can be
  ///     replaced live, and a key computed once would keep writing one server's catalog under the
  ///     address the container was built with.</para></summary>
  private string CacheKey => $"{ProviderKey}|{_config.BaseUrl.AbsoluteUri}";

  private IReadOnlyList<ModelProviderEntry>? _cached;
  private DateTimeOffset _fetchedAt;

  /// <inheritdoc />
  public async Task<Result<IReadOnlyList<ModelProviderEntry>>> GetAsync(CancellationToken ct = default)
  {
    if (_cached is not null && IsFresh())
    {
      return Result.Success(_cached);
    }

    await _gate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      // Named decision (CA1508): the double-check is load-bearing - another caller may have
      // completed the read while this one waited on the gate.
      if (_cached is not null && IsFresh())
      {
        return Result.Success(_cached);
      }

      await HydrateAsync(ct).ConfigureAwait(false);
      return _cached is not null && IsFresh()
          ? Result.Success(_cached)
          : await FetchAsync(ct).ConfigureAwait(false);
    }
    finally
    {
      _ = _gate.Release();
    }
  }

  /// <inheritdoc />
  public async Task<Result<IReadOnlyList<ModelProviderEntry>>> RefreshAsync(
      CancellationToken ct = default)
  {
    await _gate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      return await FetchAsync(ct).ConfigureAwait(false);
    }
    finally
    {
      _ = _gate.Release();
    }
  }

  /// <inheritdoc />
  public async Task<Result<IReadOnlyList<ModelProviderEntry>>> AdoptAsync(
      IReadOnlyList<ModelProviderEntry> entries, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(entries);
    await _gate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      _cached = entries;
      _fetchedAt = DateTimeOffset.UtcNow;
      await PersistAsync(ct).ConfigureAwait(false);
      return Result.Success(entries);
    }
    finally
    {
      _ = _gate.Release();
    }
  }

  /// <summary>Releases the gate this catalog owns. The injected client is DI-owned and is not
  ///     disposed here.</summary>
  public void Dispose()
  {
    _gate.Dispose();
    GC.SuppressFinalize(this);
  }

  /// <summary>True when the in-memory catalog is inside the configured freshness window.
  ///     </summary>
  private bool IsFresh()
      => _cached is not null && DateTimeOffset.UtcNow - _fetchedAt < _config.CatalogCacheTtl;

  /// <summary>Reads the persisted snapshot into memory when no in-memory copy exists. A miss or
  ///     a fault leaves the cache cold, and the caller then reads the source.</summary>
  /// <param name="ct">Cancellation.</param>
  private async Task HydrateAsync(CancellationToken ct)
  {
    if (_cache is null || _cached is not null)
    {
      return;
    }

    Result<ModelCatalogSnapshot> stored = await _cache.ReadAsync(CacheKey, ct).ConfigureAwait(false);
    if (stored.IsSuccess)
    {
      _cached = stored.Value.Entries;
      _fetchedAt = stored.Value.FetchedAt;
    }
  }

  /// <summary>Reads the server, translates every chat model, and stores the result in memory and
  ///     (when wired) on disk. The caller MUST hold <see cref="_gate"/>.</summary>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<IReadOnlyList<ModelProviderEntry>>> FetchAsync(CancellationToken ct)
  {
    Result<List<ModelProviderEntry>> read = await ReadAsync(ct).ConfigureAwait(false);
    if (!read.IsSuccess)
    {
      return Result.Failure<IReadOnlyList<ModelProviderEntry>>(read.Error);
    }

    _cached = read.Value;
    _fetchedAt = DateTimeOffset.UtcNow;
    await PersistAsync(ct).ConfigureAwait(false);
    return Result.Success(_cached);
  }

  /// <summary>Stores the current catalog through the persisted snapshot store, when one is
  ///     wired. A store fault never fails the read: the catalog in memory is already the answer.
  ///     </summary>
  /// <param name="ct">Cancellation.</param>
  private async Task PersistAsync(CancellationToken ct)
  {
    if (_cache is null || _cached is null)
    {
      return;
    }

    _ = await _cache.WriteAsync(CacheKey,
        new ModelCatalogSnapshot(_cached, _fetchedAt, ModelCatalogSnapshot.CurrentShapeVersion), ct)
        .ConfigureAwait(false);
  }

  /// <summary>One read of the server: the rich list when it answers, the compatible one
  ///     otherwise.
  ///     <para>THE FALLBACK IS FOR A MISSING LIST, NOT FOR A FAILED SERVER. A rich list that
  ///     answers 404 is a server that does not publish it, so the compatible list is read; a rich
  ///     list that answers 500 is a server in trouble, and reading the other list would report a
  ///     partial answer as the whole one.</para></summary>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<List<ModelProviderEntry>>> ReadAsync(CancellationToken ct)
  {
    Result<List<ModelProviderEntry>> listed = await ReadListAsync(ct).ConfigureAwait(false);
    return listed.IsSuccess
        ? Result.Success(await FillUnknownWindowsAsync(listed.Value, ct).ConfigureAwait(false))
        : listed;
  }

  /// <summary>One read of the server's model list: the rich list when it answers, the
  ///     compatible one otherwise.</summary>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<List<ModelProviderEntry>>> ReadListAsync(CancellationToken ct)
  {
    Result<string> rich = await ReadBodyAsync(RichListPath, ct).ConfigureAwait(false);
    if (rich.IsSuccess)
    {
      return Parse(rich.Value, rich: true);
    }

    if (rich.Error.Code != NotFound)
    {
      return Result.Failure<List<ModelProviderEntry>>(rich.Error);
    }

    Result<string> compatible = await ReadBodyAsync(CompatibleListPath, ct).ConfigureAwait(false);
    return compatible.IsSuccess
        ? Parse(compatible.Value, rich: false)
        : Result.Failure<List<ModelProviderEntry>>(compatible.Error);
  }

  /// <summary>The list's entries with the window filled in from the server's own detail
  ///     endpoints for every model the list stated none for.
  ///     <para>A LIST THAT STATES NO WINDOW IS NOT A MODEL WITHOUT ONE: Ollama's
  ///     <c>/v1/models</c> carries ids only, while its <c>/api/ps</c> states the window each
  ///     loaded model is served at and its <c>/api/show</c> states the model's trained window.
  ///     The loaded window is preferred over the trained one because a server that loaded a
  ///     model at a smaller context can only serve the smaller one.</para>
  ///     <para>A DETAIL READ THAT FAILS LEAVES THE WINDOW UNKNOWN: the list is the answer, and
  ///     a server that does not publish these endpoints simply answers nothing.</para></summary>
  /// <param name="entries">The entries the list described.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<List<ModelProviderEntry>> FillUnknownWindowsAsync(
      List<ModelProviderEntry> entries, CancellationToken ct)
  {
    if (!entries.Exists(entry => entry.ContextLength <= 0))
    {
      return entries;
    }

    IReadOnlyDictionary<string, int> loaded = await LoadedWindowsAsync(ct).ConfigureAwait(false);
    for (int index = 0; index < entries.Count; index++)
    {
      ModelProviderEntry entry = entries[index];
      if (entry.ContextLength > 0)
      {
        continue;
      }

      int window = loaded.TryGetValue(entry.ModelId, out int running)
          ? running
          : await DetailWindowAsync(entry.ModelId, ct).ConfigureAwait(false);
      if (window > 0)
      {
        entries[index] = entry with { ContextLength = window };
      }
    }

    return entries;
  }

  /// <summary>The window each model the server is running is served at, or empty when the
  ///     server publishes no running-model list.</summary>
  /// <param name="ct">Cancellation.</param>
  private async Task<IReadOnlyDictionary<string, int>> LoadedWindowsAsync(CancellationToken ct)
  {
    using HttpRequestMessage request = new(HttpMethod.Get, _config.Endpoint(RunningPath));
    using JsonDocument? document = await ReadJsonAsync(request, ct).ConfigureAwait(false);
    return document is null
        ? new Dictionary<string, int>()
        : LocalModelFacts.LoadedContextLengths(document.RootElement);
  }

  /// <summary>The window one model's detail answer states, or zero when the server publishes
  ///     no detail endpoint or states none.</summary>
  /// <param name="modelId">The model id the list named.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<int> DetailWindowAsync(string modelId, CancellationToken ct)
  {
    using HttpRequestMessage request = new(HttpMethod.Post, _config.Endpoint(ShowPath))
    {
      Content = new StringContent(
          JsonSerializer.Serialize(new Dictionary<string, string> { ["model"] = modelId }),
          Encoding.UTF8, "application/json"),
    };
    using JsonDocument? document = await ReadJsonAsync(request, ct).ConfigureAwait(false);
    return document is null ? 0 : LocalModelFacts.DetailContextLength(document.RootElement);
  }

  /// <summary>One detail answer, or null when the server does not answer it with JSON.
  ///     </summary>
  /// <param name="request">The request to send.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<JsonDocument?> ReadJsonAsync(HttpRequestMessage request, CancellationToken ct)
  {
    try
    {
      using HttpResponseMessage response = await _http.SendAsync(request, ct).ConfigureAwait(false);
      if (!response.IsSuccessStatusCode)
      {
        return null;
      }

      string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
      return JsonDocument.Parse(body);
    }
    catch (HttpRequestException)
    {
      return null;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  /// <summary>The failure code a list the server does not publish reports.</summary>
  private const string NotFound = "ListNotPublished";

  /// <summary>Reads one list's body, or the named failure that says why it could not be read.
  ///     </summary>
  /// <param name="path">The server-relative path.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<string>> ReadBodyAsync(string path, CancellationToken ct)
  {
    using HttpRequestMessage request = new(HttpMethod.Get, _config.Endpoint(path));
    HttpResponseMessage response;
    try
    {
      response = await _http.SendAsync(request, ct).ConfigureAwait(false);
    }
    catch (HttpRequestException ex)
    {
      return Result.Failure<string>(new DomainError("CatalogUnavailable",
          $"the local model server at {_config.BaseUrl.Authority} could not be reached: {ex.Message}"));
    }

    using (response)
    {
      if (response.StatusCode is HttpStatusCode.NotFound)
      {
        return Result.Failure<string>(new DomainError(NotFound, $"{path} is not published."));
      }

      string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
      return response.IsSuccessStatusCode
          ? Result.Success(body)
          : Result.Failure<string>(new DomainError("CatalogUnavailable",
              $"the local model server at {_config.BaseUrl.Authority} returned "
              + $"{(int)response.StatusCode}: {LocalErrorText.Of(body)}"));
    }
  }

  /// <summary>The entries a list describes: one per chat model, in the order the server lists
  ///     them.
  ///     <para>NON-CHAT MODELS ARE EXCLUDED BEFORE ANY ENTRY IS PRODUCED, so nothing downstream
  ///     ever sees an embedding model. The compatible list states no type at all, so every id it
  ///     carries is offered and the picker's own tool-support refusal is what filters it.</para>
  ///     <para>A BODY THAT IS NOT THE DOCUMENTED ENVELOPE IS A NAMED FAILURE, never an empty
  ///     catalog: a response this catalog cannot read is a read that failed.</para></summary>
  /// <param name="body">The response body.</param>
  /// <param name="rich">True when the body is LM Studio's own list.</param>
  private static Result<List<ModelProviderEntry>> Parse(string body, bool rich)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(body);
      if (document.RootElement.ValueKind != JsonValueKind.Object
          || !document.RootElement.TryGetProperty("data", out JsonElement data)
          || data.ValueKind != JsonValueKind.Array)
      {
        return Result.Failure<List<ModelProviderEntry>>(new DomainError("CatalogUnavailable",
            "the local model server's model list is not the documented shape."));
      }

      List<ModelProviderEntry> entries = [];
      foreach (JsonElement model in data.EnumerateArray())
      {
        ModelProviderEntry? entry = rich
            ? LocalModelFacts.ToEntry(model)
            : LocalModelFacts.CompatibleEntry(model);
        if (entry is not null)
        {
          entries.Add(entry);
        }
      }

      return Result.Success(entries);
    }
    catch (JsonException ex)
    {
      return Result.Failure<List<ModelProviderEntry>>(new DomainError("CatalogUnavailable",
          $"the local model server's model list is not valid JSON: {ex.Message}"));
    }
  }
}
