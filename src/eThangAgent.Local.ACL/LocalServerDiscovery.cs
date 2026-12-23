using System.Text.Json;

namespace eThangAgent.Local.ACL;

/// <summary>One local model server app and the address it listens on out of the box.
///     <para>THE LIST IS DATA, NOT AN INTEGRATION. Every one of these servers answers the same
///     OpenAI-compatible model list, so a server is found because it answered that list and not
///     because the harness knows anything about it. Supporting another server is adding a row.
///     </para></summary>
/// <param name="Name">The app's name as a surface renders it.</param>
/// <param name="Address">The loopback address the app listens on by default.</param>
public sealed record KnownLocalServer(string Name, Uri Address);

/// <summary>One server that answered the OpenAI-compatible model list, with how many models it
///     offers.</summary>
/// <param name="Name">The app's name as a surface renders it.</param>
/// <param name="Address">The address that answered.</param>
/// <param name="ModelCount">How many models its list carries.</param>
public sealed record DiscoveredLocalServer(string Name, Uri Address, int ModelCount)
{
  /// <summary>The address as a settings field shows it: without a trailing slash, so what Use
  ///     fills in is what the user would have typed.</summary>
  public string AddressText => Address.AbsoluteUri.TrimEnd('/');

  /// <summary>How many models answered, in words.</summary>
  public string ModelCountText => ModelCount == 1 ? "1 model" : $"{ModelCount} models";
}

/// <summary>Finds the local model servers running on this machine by asking each well-known
///     loopback address for its OpenAI-compatible model list.
///     <para>ONLY LOOPBACK ADDRESSES ARE PROBED. A server elsewhere on the network is reached by
///     typing its address, not by a probe the user did not aim at it, so an address that is not
///     loopback is skipped rather than called.</para>
///     <para>A DETECTION CONFIGURES NOTHING. It reports what answered; pointing the vendor at
///     one of them is the user's own act.</para></summary>
/// <param name="http">The client every probe goes through. The bound a probe waits on is
///     this class's own, not the client's, so a client shared with reads that legitimately take
///     minutes cannot make a stalled server hang the dialog.</param>
/// <param name="probeTimeout">The bound one probe waits on, or null for
///     <see cref="ProbeTimeout"/>.</param>
public sealed class LocalServerDiscovery(HttpClient http, TimeSpan? probeTimeout = null)
{
  /// <summary>The model list every one of these servers publishes.</summary>
  private const string ModelListPath = "v1/models";

  /// <summary>The bound one probe waits on. A local server answers in milliseconds or is not
  ///     running, so this is a ceiling on a server that accepted the connection and stalled.
  ///     </summary>
  public static TimeSpan ProbeTimeout => TimeSpan.FromSeconds(2);

  /// <summary>The servers this build knows the default address of.</summary>
#pragma warning disable S1075 // each server's published default loopback address, not a machine-local path
  public static IReadOnlyList<KnownLocalServer> KnownServers { get; } =
  [
    new("Llama (llama.app)", new Uri("http://127.0.0.1:9931/")),
    new("LM Studio", new Uri("http://127.0.0.1:1234/")),
    new("Ollama", new Uri("http://127.0.0.1:11434/")),
    new("vLLM", new Uri("http://127.0.0.1:8000/")),
  ];
#pragma warning restore S1075

  private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
  private readonly TimeSpan _probeTimeout = probeTimeout ?? ProbeTimeout;

  /// <summary>Probes every server this build knows, in the order they are listed.</summary>
  /// <param name="ct">Cancellation.</param>
  public Task<IReadOnlyList<DiscoveredLocalServer>> DiscoverAsync(CancellationToken ct = default)
      => DiscoverAsync(KnownServers, ct);

  /// <summary>Probes the servers named, in the order they are named, and reports the ones that
  ///     answered the compatible model list.</summary>
  /// <param name="servers">The addresses to probe.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<IReadOnlyList<DiscoveredLocalServer>> DiscoverAsync(
      IReadOnlyList<KnownLocalServer> servers, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(servers);
    Task<DiscoveredLocalServer?>[] probes = [.. servers
        .Where(server => server.Address.IsLoopback)
        .Select(server => ProbeAsync(server, ct))];
    DiscoveredLocalServer?[] answers = await Task.WhenAll(probes).ConfigureAwait(false);
    return [.. answers.OfType<DiscoveredLocalServer>()];
  }

  /// <summary>One server's answer, or null when it did not answer the compatible model list.
  ///     </summary>
  /// <param name="server">The server to probe.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<DiscoveredLocalServer?> ProbeAsync(KnownLocalServer server,
      CancellationToken ct)
  {
    // THE BOUND IS PER PROBE, NOT THE CLIENT'S: a client shared with catalog reads that
    // legitimately take minutes would let one stalled server hold the dialog for its whole
    // timeout, and a probe that answers or does not is a fact about a loopback port.
    using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
    bound.CancelAfter(_probeTimeout);
    using HttpRequestMessage request = new(HttpMethod.Get, Endpoint(server.Address));
    try
    {
      using HttpResponseMessage response = await _http.SendAsync(request, bound.Token)
          .ConfigureAwait(false);
      if (!response.IsSuccessStatusCode)
      {
        return null;
      }

      string body = await response.Content.ReadAsStringAsync(bound.Token).ConfigureAwait(false);
      return ModelCount(body) is { } count
          ? new DiscoveredLocalServer(server.Name, server.Address, count)
          : null;
    }
    catch (HttpRequestException)
    {
      return null; // nothing is listening there
    }
    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
    {
      return null; // the per-request timeout elapsed: something accepted and stalled
    }
  }

  /// <summary>The model list's endpoint on one address.</summary>
  /// <param name="address">The server's address.</param>
  private static Uri Endpoint(Uri address)
      => new UriBuilder(address)
      {
        Path = $"{address.AbsolutePath.TrimEnd('/')}/{ModelListPath}",
      }.Uri;

  /// <summary>How many models a compatible model list carries, or null when the body is not one.
  ///     <para>A BODY THAT IS NOT THE DOCUMENTED ENVELOPE IS NOT AN ANSWER: a server that
  ///     answered something else is not a model server, and reporting it as one would point the
  ///     user at an address that fails on its first turn.</para></summary>
  /// <param name="body">The response body.</param>
  private static int? ModelCount(string body)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(body);
      return document.RootElement.ValueKind == JsonValueKind.Object
          && document.RootElement.TryGetProperty("data", out JsonElement data)
          && data.ValueKind == JsonValueKind.Array
              ? data.EnumerateArray().Count(model => model.ValueKind == JsonValueKind.Object
                  && model.TryGetProperty("id", out JsonElement id)
                  && id.ValueKind == JsonValueKind.String
                  && id.GetString() is { Length: > 0 })
              : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }
}
