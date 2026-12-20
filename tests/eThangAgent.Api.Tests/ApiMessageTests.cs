using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using eThangAgent.Composition;
using eThangAgent.ModelDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.Windows.ACL;

namespace eThangAgent.Api.Tests;

/// <summary>The message surface: one turn per session, streamed as server-sent events, with the
///     refusals a caller can act on.
///     <para>THE STREAM IS TESTED WITHOUT A MODEL. The provider is pointed at a closed loopback
///     port, so the turn itself fails - and what these tests pin is the surface around it: the
///     framing, the content type, the final frame, and the refusals. A turn that succeeds is the
///     provider's contract, already covered where the provider lives.</para></summary>
[Trait("Category", "Process")]
public class ApiMessageTests
{
  [Fact]
  public Task SendMessage_RefusesASessionThatIsNotOpen()
      => WithSessionAsync(async (_, client) =>
      {
        using HttpResponseMessage response = await PostMessageAsync(client, Guid.NewGuid(), "hi")
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("SessionNotFound", body.RootElement.GetProperty("code").GetString());
      });

  [Fact]
  public Task SendMessage_RefusesAnEmptyMessage()
      => WithSessionAsync(async (session, client) =>
      {
        using HttpResponseMessage response = await PostMessageAsync(client, session.Id, "  ")
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
        Assert.Equal("MissingText", body.RootElement.GetProperty("code").GetString());
      });

  [Fact]
  public Task SendMessage_RefusesASecondTurnWhileOneIsRunning()
      => WithSessionAsync(async (session, client) =>
      {
        await session.TurnGate.WaitAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        try
        {
          using HttpResponseMessage response = await PostMessageAsync(client, session.Id, "hi")
              .ConfigureAwait(false);

          Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
          using JsonDocument body = await ReadAsync(response).ConfigureAwait(false);
          Assert.Equal("TurnInFlight", body.RootElement.GetProperty("code").GetString());
        }
        finally
        {
          _ = session.TurnGate.Release();
        }
      });

  [Fact]
  public Task SendMessage_StreamsFramesAndEndsWithAnOutcome()
      => WithSessionAsync(async (session, client) =>
      {
        using HttpResponseMessage response = await PostMessageAsync(client, session.Id, "hello")
            .ConfigureAwait(false);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content
            .ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        IReadOnlyList<SseFrame> frames = Frames(body);

        Assert.NotEmpty(frames);
        Assert.Contains(frames, frame => frame.Kind is "settled" or "error");

        // The document describes a frame as {kind, payload}, so the wire spells it that way.
        Assert.Contains("\"kind\":", body, StringComparison.Ordinal);
      });

  /// <summary>Every frame in a stream body, decoded from its one-line JSON payload.</summary>
  private static IReadOnlyList<SseFrame> Frames(string body)
      =>
      [
          .. body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
              .Select(block => block.Trim())
              .Where(block => block.StartsWith("data: ", StringComparison.Ordinal))
              .Select(block => JsonSerializer.Deserialize<SseFrame>(
                  block["data: ".Length..], JsonOptions)!),
      ];

  private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

  private static async Task<HttpResponseMessage> PostMessageAsync(HttpClient client, Guid sessionId,
      string text)
  {
    using StringContent content = new(JsonSerializer.Serialize(new SendMessageRequest(text)),
        Encoding.UTF8, "application/json");
    return await client.PostAsync(new Uri($"/v1/sessions/{sessionId}/messages", UriKind.Relative),
        content, TestContext.Current.CancellationToken).ConfigureAwait(false);
  }

  private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response) =>
      JsonDocument.Parse(await response.Content
          .ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));

  /// <summary>Starts a server with one open session over a workspace of its own, and a provider
  ///     pointed at a closed port so no test reaches the network.</summary>
  private static async Task WithSessionAsync(Func<ApiSession, HttpClient, Task> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    CancellationToken ct = TestContext.Current.CancellationToken;
    string databasePath = TestTempRoot.FilePath("api-" + Guid.NewGuid().ToString("N") + ".db");

    SqliteAppPreferenceStore preferences = new(new AppDatabase(databasePath));
    _ = await preferences.SetAsync(OpenRouterSettings.PreferenceKey,
        new DpapiKeyProtector().Protect("sk-or-v1-test"), ct).ConfigureAwait(false);
    _ = await preferences.SetAsync(AgentPreferenceKeys.OpenRouterBaseUrl,
        "http://127.0.0.1:1/", ct).ConfigureAwait(false);

    ApiComposition composition = await ApiComposition.CreateAsync(databasePath, report: null, ct)
        .ConfigureAwait(false);
    try
    {
      ApiServer server = await ApiServer
          .StartAsync(composition, new ApiOptions(0, null, databasePath), ct)
          .ConfigureAwait(false);
      try
      {
        string workspace = TestTempRoot.CreateDirectory("ws").FullName;
        Result<ApiSession> opened = await composition.Sessions
            .OpenAsync(workspace, ModelChoice.For("model-a"), provider: null, ct)
            .ConfigureAwait(false);
        ApiSession session = opened.Value
            ?? throw new InvalidOperationException("the test session did not open.");

        using HttpClient http = new() { BaseAddress = server.BaseAddress };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "none");
        await body(session, http).ConfigureAwait(false);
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
