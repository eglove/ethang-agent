using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using eThangAgent.Windows.ACL;

namespace eThangAgent.Api.Tests;

/// <summary>The session surface end to end: a session opens over a real composed container, its
///     model can be changed, and closing it releases the workspace claim.
///     <para>THE WORKSPACE CLAIM IS THE INTERESTING PART. A session claims its directory through
///     the same named gate the desktop uses, so a second process cannot drive one folder's
///     history - and the claim is refcounted, so two sessions in one folder are ordinary while
///     another process's claim is a refusal.</para></summary>
[Trait("Category", "Process")]
public class ApiSessionTests
{
  [Fact]
  public Task CreateSession_OpensOnTheNamedModel()
      => WithServerAsync(async (server, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;

        using HttpResponseMessage response = await PostSessionAsync(client, workspace, "model-a")
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal(workspace, body.RootElement.GetProperty("workspace").GetString());
        Assert.Equal("model-a", body.RootElement.GetProperty("model").GetString());
        Assert.True(Guid.TryParse(body.RootElement.GetProperty("id").GetString(), out _));
        Assert.Equal(workspace, server.Composition.Sessions.Open.Single().WorkspaceRoot);
      });

  [Fact]
  public Task CreateSession_RefusesARelativeWorkspace()
      => WithServerAsync(async (_, client) =>
      {
        using HttpResponseMessage response = await PostSessionAsync(client, @"relative\path", "m")
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("InvalidWorkspace", body.RootElement.GetProperty("code").GetString());
      });

  [Fact]
  public Task CreateSession_RefusesADirectoryThatIsNotThere()
      => WithServerAsync(async (_, client) =>
      {
        string missing = Path.Combine(TestTempRoot.Root, "absent-" + Guid.NewGuid().ToString("N"));

        using HttpResponseMessage response = await PostSessionAsync(client, missing, "m")
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("WorkspaceNotFound", body.RootElement.GetProperty("code").GetString());
      });

  [Fact]
  public Task CreateSession_RefusesAMissingModel()
      => WithServerAsync(async (_, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;

        using HttpResponseMessage response = await PostSessionAsync(client, workspace, model: null)
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("MissingModel", body.RootElement.GetProperty("code").GetString());
      });

  [Fact]
  public Task CreateSession_WithNoChoice_InheritsTheWorkspaceStoredChoice()
      => WithServerAsync(async (server, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        string normalized = WorkspaceIdentity.Normalize(workspace);
        _ = await server.Composition.Preferences.SetAsync(
            $"model_provider_choice:openrouter:{normalized}",
            ModelSelection.Create(["stored/model"], ModelVariant.Nitro,
                RetentionPolicy.SafetyRetention).Value!.Serialize(),
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        using HttpResponseMessage response = await PostSessionAsync(client, workspace, model: null)
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("stored/model", body.RootElement.GetProperty("model").GetString());
        JsonElement choice = body.RootElement.GetProperty("choice");
        Assert.Equal("Nitro", choice.GetProperty("Variant").GetString());
        Assert.Equal("SafetyRetention", choice.GetProperty("Retention").GetString());
      });

  [Fact]
  public Task SelectModel_AppliesTheNamedChoiceOverTheSessionsChoice()
      => WithServerAsync(async (_, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        Guid id = await CreateSessionAsync(client, workspace, "model-a").ConfigureAwait(false);

        using StringContent content = Json(new SelectModelRequest(
            JsonSerializer.Deserialize<JsonElement>(
                /*lang=json,strict*/ "{\"models\":[\"model-b\"],\"variant\":\"Cheapest\",\"retention\":\"SafetyRetention\"}")));
        using HttpResponseMessage response = await client.PostAsync(
            new Uri($"/v1/sessions/{id}/model", UriKind.Relative), content,
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("model-b", body.RootElement.GetProperty("model").GetString());
        JsonElement choice = body.RootElement.GetProperty("choice");
        Assert.Equal("Cheapest", choice.GetProperty("Variant").GetString());
        Assert.Equal("SafetyRetention", choice.GetProperty("Retention").GetString());
      });

  [Fact]
  public Task TwoSessions_ShareOneWorkspaceClaim()
      => WithServerAsync(async (server, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;

        using HttpResponseMessage first = await PostSessionAsync(client, workspace, "m")
            .ConfigureAwait(false);
        using HttpResponseMessage second = await PostSessionAsync(client, workspace, "m")
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(2, server.Composition.Sessions.Open.Count());
      });

  [Fact]
  public Task CreateSession_RefusesAWorkspaceAnotherProcessHolds()
      => WithServerAsync(async (_, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        using SingleInstanceGate held = SingleInstanceGate.TryAcquire(
            SingleInstanceGate.NameFor(workspace))
            ?? throw new InvalidOperationException("the test could not take the workspace claim.");

        using HttpResponseMessage response = await PostSessionAsync(client, workspace, "m")
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("WorkspaceLocked", body.RootElement.GetProperty("code").GetString());
      });

  [Fact]
  public Task SelectModel_ChangesWhatTheNextTurnRuns()
      => WithServerAsync(async (_, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        Guid id = await CreateSessionAsync(client, workspace, "model-a").ConfigureAwait(false);

        using StringContent content = Json(new SelectModelRequest(Choice("model-b")));
        using HttpResponseMessage response = await client.PostAsync(
            new Uri($"/v1/sessions/{id}/model", UriKind.Relative), content,
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("model-b", body.RootElement.GetProperty("model").GetString());
      });

  [Fact]
  public Task DeleteSession_ClosesItAndReleasesTheWorkspace()
      => WithServerAsync(async (server, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        Guid id = await CreateSessionAsync(client, workspace, "m").ConfigureAwait(false);

        using HttpResponseMessage deleted = await client.DeleteAsync(
            new Uri($"/v1/sessions/{id}", UriKind.Relative),
            TestContext.Current.CancellationToken).ConfigureAwait(false);
        using HttpResponseMessage again = await client.GetAsync(
            new Uri($"/v1/sessions/{id}", UriKind.Relative),
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Empty(server.Composition.Sessions.Open);

        // The claim is released with the last session, so another process could take it now.
        using SingleInstanceGate reclaimed = SingleInstanceGate.TryAcquire(
            SingleInstanceGate.NameFor(workspace))
            ?? throw new InvalidOperationException("closing the session did not release the workspace claim.");
      });

  [Fact]
  public Task Interrupt_Refuses_WhenNoTurnIsRunning()
      => WithServerAsync(async (_, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        Guid id = await CreateSessionAsync(client, workspace, "m").ConfigureAwait(false);

        using HttpResponseMessage response = await client.PostAsync(
            new Uri($"/v1/sessions/{id}/interrupt", UriKind.Relative), content: null,
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("NoTurnInFlight", body.RootElement.GetProperty("code").GetString());
      });

  [Fact]
  public Task History_ReadsTheSessionsPersistedTranscript()
      => WithServerAsync(async (_, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        Guid id = await CreateSessionAsync(client, workspace, "m").ConfigureAwait(false);

        using HttpResponseMessage response = await client.GetAsync(
            new Uri($"/v1/sessions/{id}/messages", UriKind.Relative),
            TestContext.Current.CancellationToken).ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal(JsonValueKind.Array,
            body.RootElement.GetProperty("messages").ValueKind);
      });

  [Fact]
  public Task PlanMode_EntersAndExitsThroughTheEndpoint()
      => WithServerAsync(async (server, client) =>
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        Guid id = await CreateSessionAsync(client, workspace, "model-a").ConfigureAwait(false);

        using HttpResponseMessage entered = await PostPlanModeAsync(client, id, /*lang=json,strict*/ "{\"enabled\":true}")
            .ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, entered.StatusCode);
        using JsonDocument enteredBody = await ReadAsync(entered).ConfigureAwait(false);
        Assert.True(enteredBody.RootElement.GetProperty("planMode").GetBoolean());
        PlanModeState state = (PlanModeState)server.Composition.Sessions.Open.Single()
            .Session.Services.GetService(typeof(PlanModeState))!;
        Assert.True(state.Enabled);

        using HttpResponseMessage exited = await PostPlanModeAsync(client, id, /*lang=json,strict*/ "{\"enabled\":false}")
            .ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, exited.StatusCode);
        using JsonDocument exitedBody = await ReadAsync(exited).ConfigureAwait(false);
        Assert.False(exitedBody.RootElement.GetProperty("planMode").GetBoolean());
        Assert.False(state.Enabled);

        using HttpResponseMessage missing = await PostPlanModeAsync(client, id, "{}")
            .ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
      });

  private static async Task<HttpResponseMessage> PostPlanModeAsync(HttpClient client, Guid id,
      string body)
  {
    using StringContent content = new(body, Encoding.UTF8, "application/json");
    return await client.PostAsync(new Uri($"/v1/sessions/{id}/plan-mode", UriKind.Relative), content,
        TestContext.Current.CancellationToken).ConfigureAwait(false);
  }

  private static async Task<HttpResponseMessage> PostSessionAsync(HttpClient client,
      string workspace, string? model)
  {
    using StringContent content = Json(new CreateSessionRequest(workspace, null, Choice(model)));
    return await client.PostAsync(new Uri("/v1/sessions", UriKind.Relative), content,
        TestContext.Current.CancellationToken).ConfigureAwait(false);
  }

  /// <summary>The model choice document a request carries, or null when it names no choice.
  ///     </summary>
  private static JsonElement? Choice(string? model)
      => model is null
          ? null
          : JsonSerializer.Deserialize<JsonElement>("{\"models\":[\"" + model + "\"]}");

  private static async Task<Guid> CreateSessionAsync(HttpClient client, string workspace,
      string model)
  {
    using HttpResponseMessage response = await PostSessionAsync(client, workspace, model)
        .ConfigureAwait(false);
    using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
    return Guid.Parse(body.RootElement.GetProperty("id").GetString()!);
  }

  private static StringContent Json<T>(T value) =>
      new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

  private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response) =>
      JsonDocument.Parse(await response.Content
          .ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));

  /// <summary>Starts a server whose database already holds a provider credential, because a
  ///     session cannot be composed on an unconfigured provider. The credential is sealed with
  ///     the real protector, so the composition reads it exactly as it reads a saved one.
  ///     </summary>
  private static async Task WithServerAsync(Func<ApiServer, HttpClient, Task> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    CancellationToken ct = TestContext.Current.CancellationToken;
    string databasePath = TestTempRoot.FilePath("api-" + Guid.NewGuid().ToString("N") + ".db");

    SqliteAppPreferenceStore preferences = new(new AppDatabase(databasePath));
    _ = await preferences.SetAsync(OpenRouterSettings.PreferenceKey,
        new DpapiKeyProtector().Protect("sk-or-v1-test"), ct).ConfigureAwait(false);

    ApiComposition composition = await ApiComposition.CreateAsync(databasePath, report: null, ct)
        .ConfigureAwait(false);
    try
    {
      ApiServer server = await ApiServer
          .StartAsync(composition, new ApiOptions(0, null, databasePath), ct)
          .ConfigureAwait(false);
      try
      {
        using HttpClient client = new() { BaseAddress = server.BaseAddress };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "none");
        await body(server, client).ConfigureAwait(false);
      }
      finally
      {
        await server.DisposeAsync().ConfigureAwait(false);
      }
    }
    finally
    {
      await composition.DisposeAsync().ConfigureAwait(false);
    }
  }
}
