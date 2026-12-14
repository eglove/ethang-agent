using System.Net.Http.Headers;
using System.Text.Json;
using eThangAgent.Composition;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;

namespace eThangAgent.Api.Tests;

/// <summary>The server's own contract: it starts over a real database, answers on loopback,
///     and refuses a caller that does not present the configured token.
///     <para>EVERY TEST HERE OPENS A LISTENER, which is why the class carries the Process
///     trait: the fast tier is a negative filter over the suite, so an untagged listener test
///     would run on every edit.</para></summary>
[Trait("Category", "Process")]
public class ApiServerTests
{
  [Fact]
  public Task Health_AnswersWithTheDatabaseItServes()
      => WithServerAsync(serverToken: null, clientToken: null, async (server, client) =>
      {
        using HttpResponseMessage response = await client
            .GetAsync(new Uri("/v1/health", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content
            .ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
        Assert.Equal("ok", body.RootElement.GetProperty("status").GetString());
        Assert.Equal(server.Composition.Database.DatabasePath,
            body.RootElement.GetProperty("database").GetString());
      });

  [Fact]
  public Task Requests_AreRefused_WhenATokenIsConfiguredAndNotPresented()
      => WithServerAsync(serverToken: "s3cret", clientToken: null, async (_, client) =>
      {
        using HttpResponseMessage response = await client
            .GetAsync(new Uri("/v1/health", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content
            .ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
        Assert.Equal("Unauthorized", body.RootElement.GetProperty("code").GetString());
      });

  [Fact]
  public Task Requests_AreServed_WhenTheConfiguredTokenIsPresented()
      => WithServerAsync(serverToken: "s3cret", clientToken: "s3cret", async (_, client) =>
      {
        using HttpResponseMessage response = await client
            .GetAsync(new Uri("/v1/health", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
      });

  [Fact]
  public Task Requests_AreRefused_WhenThePresentedTokenIsWrong()
      => WithServerAsync(serverToken: "s3cret", clientToken: "s3cret-but-longer", async (_, client) =>
      {
        using HttpResponseMessage response = await client
            .GetAsync(new Uri("/v1/health", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
      });

  [Fact]
  public Task Models_ReportANamedFailure_WhenTheProviderCannotBeReached()
      => WithServerAsync(serverToken: null, clientToken: null, async (_, client) =>
      {
        using HttpResponseMessage response = await client
            .GetAsync(new Uri("/v1/models", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content
            .ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("code").GetString()));
      }, seed: async preferences =>
      {
        // A closed loopback port: the catalog cannot be fetched, so the failure is the
        // endpoint's own and the test never depends on the network.
        _ = await preferences.SetAsync(AgentPreferenceKeys.OpenRouterBaseUrl,
            "http://127.0.0.1:1/", TestContext.Current.CancellationToken).ConfigureAwait(false);
      });

  /// <summary>Starts a server on a free loopback port over a database of its own, so two tests
  ///     never contend for one file, and tears both down whatever the body does.</summary>
  /// <param name="serverToken">The token the server demands, or null for none.</param>
  /// <param name="clientToken">The token the client presents, or null for none.</param>
  /// <param name="body">What to assert against the running server.</param>
  /// <param name="seed">Preferences to store before the composition reads them, or null.</param>
  private static async Task WithServerAsync(string? serverToken, string? clientToken,
      Func<ApiServer, HttpClient, Task> body, Func<SqliteAppPreferenceStore, Task>? seed = null)
  {
    ArgumentNullException.ThrowIfNull(body);
    CancellationToken ct = TestContext.Current.CancellationToken;
    string databasePath = TestTempRoot.FilePath("api-" + Guid.NewGuid().ToString("N") + ".db");

    if (seed is not null)
    {
      await seed(new SqliteAppPreferenceStore(new AppDatabase(databasePath))).ConfigureAwait(false);
    }

    ApiComposition composition = await ApiComposition.CreateAsync(databasePath, report: null, ct)
        .ConfigureAwait(false);
    ApiServer server = await ApiServer
        .StartAsync(composition, new ApiOptions(0, serverToken, databasePath), null, ct)
        .ConfigureAwait(false);

    try
    {
      using HttpClient client = new() { BaseAddress = server.BaseAddress };
      if (clientToken is not null)
      {
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", clientToken);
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
