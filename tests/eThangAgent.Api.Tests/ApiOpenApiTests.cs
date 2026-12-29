using System.Text.Json;
using eThangAgent.TestSupport;

namespace eThangAgent.Api.Tests;

/// <summary>The document a client in another language reads to learn the surface: it is
///     served over the same listener, behind the same token, and describes every operation,
///     its request body and its response bodies.
///     <para>EVERY TEST HERE OPENS A LISTENER, which is why the class carries the Process
///     trait: the fast tier is a negative filter over the suite, so an untagged listener test
///     would run on every edit.</para></summary>
[Trait("Category", "Process")]
public class ApiOpenApiTests
{
  /// <summary>Every operation the surface serves, as the document keys them.</summary>
  private static readonly string[] ExpectedOperations =
  [
      "GET /v1/health",
      "GET /v1/models",
      "GET /v1/sessions",
      "GET /v1/sessions/{id}",
      "GET /v1/sessions/{id}/messages",
      "POST /v1/sessions",
      "POST /v1/sessions/{id}/interrupt",
      "POST /v1/sessions/{id}/messages",
      "POST /v1/sessions/{id}/plan-mode",
      "POST /v1/sessions/{id}/model",
      "DELETE /v1/sessions/{id}",
  ];

  [Fact]
  public Task OpenApi_ServesADocumentThatNamesEveryOperation()
      => WithServerAsync(serverToken: null, clientToken: null, async (_, client) =>
      {
        using JsonDocument document = await ReadDocumentAsync(client).ConfigureAwait(false);
        Assert.False(string.IsNullOrWhiteSpace(
            document.RootElement.GetProperty("openapi").GetString()));
        Assert.Equal(ExpectedOperations.Order(StringComparer.Ordinal),
            Operations(document.RootElement));

        // The document says what it is and how to read the stream, not just which routes exist.
        Assert.Equal(ApiDocument.Title, document.RootElement.GetProperty("info")
            .GetProperty("title").GetString());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("info")
            .GetProperty("description").GetString()));
      });

  [Fact]
  public Task OpenApi_DescribesWhatEveryOperationReturns()
      => WithServerAsync(serverToken: null, clientToken: null, async (_, client) =>
      {
        using JsonDocument document = await ReadDocumentAsync(client).ConfigureAwait(false);

        string[] undescribed =
        [
            .. document.RootElement.GetProperty("paths").EnumerateObject()
                .Where(path => path.Name.StartsWith("/v1", StringComparison.Ordinal))
                .SelectMany(path => path.Value.EnumerateObject()
                    .Where(operation => !DescribesAResponse(operation.Value))
                    .Select(operation => operation.Name.ToUpperInvariant() + " " + path.Name)),
        ];

        Assert.Empty(undescribed);
        Assert.Contains("ErrorResponse", Schemas(document.RootElement));
      });

  [Fact]
  public Task OpenApi_IsBehindTheSameTokenAsTheSurface()
      => WithServerAsync(serverToken: "s3cret", clientToken: null, async (server, client) =>
      {
        CancellationToken ct = TestContext.Current.CancellationToken;

        using HttpResponseMessage refused = await client
            .GetAsync(new Uri(ApiEndpoints.OpenApiDocumentPath, UriKind.Relative), ct)
            .ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        using HttpClient authorised = new() { BaseAddress = server.BaseAddress };
        authorised.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "s3cret");
        using HttpResponseMessage served = await authorised
            .GetAsync(new Uri(ApiEndpoints.OpenApiDocumentPath, UriKind.Relative), ct)
            .ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
      });

  /// <summary>Whether an operation states a response body a client can generate a type for.
  ///     </summary>
  /// <param name="operation">One operation object from the document.</param>
  private static bool DescribesAResponse(JsonElement operation)
      => operation.TryGetProperty("responses", out JsonElement responses)
          && responses.EnumerateObject().Any(response =>
              response.Value.TryGetProperty("content", out JsonElement content)
              && content.EnumerateObject().Any(media => media.Value.TryGetProperty("schema", out _)));

  /// <summary>The document the server publishes, read the way a client finds it: the health
  ///     answer names the path.</summary>
  /// <param name="client">The client dialling the running server.</param>
  private static async Task<JsonDocument> ReadDocumentAsync(HttpClient client)
  {
    ArgumentNullException.ThrowIfNull(client);
    CancellationToken ct = TestContext.Current.CancellationToken;

    using HttpResponseMessage health = await client
        .GetAsync(new Uri("/v1/health", UriKind.Relative), ct).ConfigureAwait(false);
    using JsonDocument healthBody = JsonDocument.Parse(await health.Content
        .ReadAsStringAsync(ct).ConfigureAwait(false));
    string? path = healthBody.RootElement.GetProperty("openApi").GetString();
    Assert.False(string.IsNullOrWhiteSpace(path));

    using HttpResponseMessage document = await client
        .GetAsync(new Uri(path, UriKind.Relative), ct).ConfigureAwait(false);
    Assert.Equal(HttpStatusCode.OK, document.StatusCode);
    return JsonDocument.Parse(await document.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
  }

  /// <summary>Every "METHOD /path" the document describes under the versioned prefix.</summary>
  /// <param name="document">The parsed document.</param>
  private static string[] Operations(JsonElement document)
      =>
      [
          .. document.GetProperty("paths").EnumerateObject()
              .Where(path => path.Name.StartsWith("/v1", StringComparison.Ordinal))
              .SelectMany(path => path.Value.EnumerateObject().Select(operation =>
                  operation.Name.ToUpperInvariant() + " " + path.Name))
              .Order(StringComparer.Ordinal),
      ];

  /// <summary>Every named schema the document defines.</summary>
  /// <param name="document">The parsed document.</param>
  private static string[] Schemas(JsonElement document)
      => document.TryGetProperty("components", out JsonElement components)
          && components.TryGetProperty("schemas", out JsonElement schemas)
              ? [.. schemas.EnumerateObject().Select(schema => schema.Name)]
              : [];

  /// <summary>Starts a server on a free loopback port over a database of its own, so two tests
  ///     never contend for one file, and tears both down whatever the body does.</summary>
  /// <param name="serverToken">The token the server demands, or null for none.</param>
  /// <param name="clientToken">The token the client presents, or null for none.</param>
  /// <param name="body">What to assert against the running server.</param>
  private static async Task WithServerAsync(string? serverToken, string? clientToken,
      Func<ApiServer, HttpClient, Task> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    CancellationToken ct = TestContext.Current.CancellationToken;
    string databasePath = TestTempRoot.FilePath("api-" + Guid.NewGuid().ToString("N") + ".db");

    ApiComposition composition = await ApiComposition.CreateAsync(databasePath, report: null, ct)
        .ConfigureAwait(false);
    ApiServer server = await ApiServer
        .StartAsync(composition, new ApiOptions(0, serverToken, databasePath), ct)
        .ConfigureAwait(false);

    try
    {
      using HttpClient client = new() { BaseAddress = server.BaseAddress };
      if (clientToken is not null)
      {
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", clientToken);
      }

      await body(server, client).ConfigureAwait(false);
    }
    finally
    {
      await server.DisposeAsync().ConfigureAwait(false);
      await composition.DisposeAsync().ConfigureAwait(false);
    }
  }
}
