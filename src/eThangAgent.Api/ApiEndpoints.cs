using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Api;

/// <summary>The wire contract of the local API: one stable JSON shape per operation, so a
///     client written in any language reads the same fields. Records are the contract; the
///     domain types behind them are free to change.</summary>
internal static class ApiEndpoints
{
  /// <summary>The path the generated document is served on, and the one a client is told
  ///     about by <c>GET /v1/health</c>.</summary>
  internal const string OpenApiDocumentPath = "/openapi/v1.json";

  /// <summary>Maps the whole surface: the credential gate first, then the endpoints.</summary>
  /// <param name="app">The application to map onto.</param>
  internal static void Map(WebApplication app)
  {
    ArgumentNullException.ThrowIfNull(app);

    _ = app.UseExceptionHandler(errorApp => errorApp.Run(WriteFaultAsync));
    _ = app.Use(RequireBearerTokenAsync);

    // The document is mapped after the gate, so it is behind the same token as the surface it
    // describes.
    _ = app.MapOpenApi();

    _ = app.MapGet("/v1/health", (ApiComposition composition) => Results.Ok(new HealthResponse(
            "ok", composition.Database.DatabasePath, Providers.OpenRouter,
            composition.Settings.HasOpenRouter ? "configured" : "unconfigured",
            OpenApiDocumentPath)))
        .Produces<HealthResponse>(StatusCodes.Status200OK)
        .WithSummary("Reports the database this server serves and whether a provider credential is configured.");

    _ = app.MapGet("/v1/models", ListModelsAsync)
        .Produces<ModelListResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .WithSummary("Lists the models a session can be opened on, one row per model id.");

    _ = app.MapPost("/v1/sessions", CreateSessionAsync)
        .Produces<SessionResponse>(StatusCodes.Status201Created)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
        .WithSummary("Opens a session in a workspace on a chosen model choice.")
        .WithDescription("The body names 'workspace', an optional 'provider', and an optional 'choice' - a model choice document: {\"models\": [...], \"variant\": \"...\", \"retention\": \"...\", \"effort\": \"...\", \"temperature\": 0.2, ...}. Omit 'choice' - or any member of it - to inherit the workspace's stored choice in full; a stated member overrides that member and nothing else.");

    _ = app.MapGet("/v1/sessions", ListSessions)
        .Produces<SessionListResponse>(StatusCodes.Status200OK)
        .WithSummary("Lists the sessions this server has open.");

    _ = app.MapGet("/v1/sessions/{id:guid}", GetSession)
        .Produces<SessionResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .WithSummary("Reads one open session.");

    _ = app.MapPost("/v1/sessions/{id:guid}/model", SelectModelAsync)
        .Produces<SessionResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
        .WithSummary("Changes the model choice the session's next turn runs on.")
        .WithDescription("The body carries 'choice', a model choice document naming at least one model: {\"models\": [...], \"variant\": \"...\", \"retention\": \"...\", \"effort\": \"...\"}. Stated members override the session's choice; unstated members keep it.");

    _ = app.MapPost("/v1/sessions/{id:guid}/plan-mode", SetPlanModeAsync)
        .Produces<SessionResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .WithSummary("Writes the session's plan-mode flag.")
        .WithDescription("The body carries 'enabled': true enters plan mode (the session is read-only until the user exits) and false exits it. Loading the plan skill enters plan mode on its own; only the user's exit action turns it off.");

    _ = app.MapPost("/v1/sessions/{id:guid}/messages", SendMessageAsync)
        .Produces<SseFrame>(StatusCodes.Status200OK, "text/event-stream")
        .Produces<ErrorResponse>(StatusCodes.Status400BadRequest)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
        .WithSummary("Runs one turn and streams its events as server-sent events.");

    _ = app.MapPost("/v1/sessions/{id:guid}/interrupt", InterruptSession)
        .Produces<InterruptResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .Produces<ErrorResponse>(StatusCodes.Status409Conflict)
        .WithSummary("Stops the turn the session is running.");

    _ = app.MapGet("/v1/sessions/{id:guid}/messages", GetHistoryAsync)
        .Produces<TranscriptResponse>(StatusCodes.Status200OK)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .WithSummary("Reads the session's persisted transcript, oldest first.");

    _ = app.MapDelete("/v1/sessions/{id:guid}", DeleteSessionAsync)
        .Produces(StatusCodes.Status204NoContent)
        .Produces<ErrorResponse>(StatusCodes.Status404NotFound)
        .WithSummary("Closes the session and releases its workspace claim.");
  }

  /// <summary>Every model the provider serves, one row per model id.</summary>
  /// <param name="composition">The composition holding the catalog.</param>
  /// <param name="refresh">True to revalidate against the provider instead of serving the
  ///     cached catalog.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<IResult> ListModelsAsync(ApiComposition composition, bool? refresh,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(composition);

    Result<IReadOnlyList<ModelProviderEntry>> entries;
    // Named decision (CA1031): the catalog's contract is a Result, but a transport fault
    // escapes it as an exception. An endpoint that let that through would answer a caller with
    // a bare 500 and a stack trace, so the boundary names it instead.
#pragma warning disable CA1031 // the endpoint is the fault boundary
    try
    {
      entries = refresh is true
          ? await composition.Catalog.RefreshAsync(ct).ConfigureAwait(false)
          : await composition.Catalog.GetAsync(ct).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      return Results.Json(new ErrorResponse("ProviderUnavailable",
          "the provider catalog could not be read: " + ex.Message),
          statusCode: StatusCodes.Status400BadRequest);
    }
#pragma warning restore CA1031

    return entries.IsSuccess
        ? Results.Ok(new ModelListResponse(DescribeModels(entries.Value)))
        : Fail(entries.Error);
  }

  /// <summary>Collapses the catalog's model+provider pairs into one row per model id.
  ///     <para>THE PROVIDER CATALOG IS PER ENDPOINT, and a client choosing a model does not want
  ///     the same id five times. The row kept is the endpoint with the largest context window,
  ///     and the count says how many endpoints serve the model - so a caller that wants the
  ///     detail knows there is detail, and one that wants an id gets exactly one.</para>
  ///     </summary>
  /// <param name="entries">The catalog's model+provider pairs.</param>
  internal static IReadOnlyList<ModelResponse> DescribeModels(
      IReadOnlyList<ModelProviderEntry> entries)
  {
    ArgumentNullException.ThrowIfNull(entries);

    return
    [
        .. entries
            .Where(entry => entry.SupportsTextOutput)
            .GroupBy(entry => entry.ModelId, StringComparer.Ordinal)
            .Select(ToModel)
            .OrderBy(model => model.Id, StringComparer.Ordinal),
    ];
  }

  /// <summary>One model row from the endpoints that serve it: the widest-context endpoint
  ///     describes the model, and the count says how many endpoints there were.</summary>
  /// <param name="endpoints">The catalog entries sharing one model id.</param>
  private static ModelResponse ToModel(IGrouping<string, ModelProviderEntry> endpoints)
  {
    ArgumentNullException.ThrowIfNull(endpoints);

    ModelProviderEntry best = endpoints
        .OrderByDescending(entry => entry.ContextLength)
        .ThenBy(entry => entry.PromptPricePerToken ?? decimal.MaxValue)
        .First();

    return new ModelResponse(best.ModelId, best.ProviderName, best.ContextLength,
        best.MaxCompletionTokens, best.SupportsToolUse, best.SupportsVision,
        best.PromptPricePerToken, best.CompletionPricePerToken, best.Description,
        endpoints.Count());
  }

  /// <summary>Opens one session in a workspace on a chosen model choice.</summary>
  private static async Task<IResult> CreateSessionAsync(CreateSessionRequest request,
      ApiComposition composition, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(composition);

    if (request.Workspace is null)
    {
      return Results.Json(new ErrorResponse("MissingWorkspace",
          "'workspace' is required: the absolute directory the session works in."),
          statusCode: StatusCodes.Status400BadRequest);
    }

    Result<ModelChoice?> choice = ParseChoice(request.Choice);
    if (!choice.IsSuccess)
    {
      return Fail(choice.Error);
    }

    Result<ApiSession> opened = await composition.Sessions
        .OpenAsync(request.Workspace, choice.Value, request.Provider, ct)
        .ConfigureAwait(false);

    return opened.IsSuccess
        ? Results.Json(Describe(opened.Value), statusCode: StatusCodes.Status201Created)
        : Fail(opened.Error);
  }

  /// <summary>Every session this server currently has open.</summary>
  private static IResult ListSessions(ApiComposition composition)
  {
    ArgumentNullException.ThrowIfNull(composition);
    return Results.Ok(new SessionListResponse(
        [.. composition.Sessions.Open.Select(Describe)]));
  }

  /// <summary>One open session, or a named 404.</summary>
  private static IResult GetSession(Guid id, ApiComposition composition)
  {
    ArgumentNullException.ThrowIfNull(composition);
    ApiSession? session = composition.Sessions.Find(id);
    return session is null ? NotFound(id) : Results.Ok(Describe(session));
  }

  /// <summary>Changes the model choice a session's next turn runs on. The turn resolver reads
  ///     the session's preferences at the start of every turn, so the change takes effect on the
  ///     next message.</summary>
  private static IResult SelectModelAsync(Guid id, SelectModelRequest request,
      ApiComposition composition)
  {
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(composition);

    ApiSession? session = composition.Sessions.Find(id);
    if (session is null)
    {
      return NotFound(id);
    }

    Result<ModelChoice?> choice = ParseChoice(request.Choice);
    if (!choice.IsSuccess)
    {
      return Fail(choice.Error);
    }

    if (choice.Value is not { NamesAModel: true } named)
    {
      return Results.Json(new ErrorResponse("MissingModel",
          "'choice' must name at least one model."), statusCode: StatusCodes.Status400BadRequest);
    }

    if (session.Session.Preferences is not { } preferences)
    {
      return Results.Json(new ErrorResponse("NoModelPreferences",
          "this session's container carries no model preferences, so its model cannot be changed."),
          statusCode: StatusCodes.Status409Conflict);
    }

    named.ApplyTo(preferences);
    return Results.Ok(Describe(session));
  }

  /// <summary>Writes the session's plan-mode flag and persists it on the root-agent row, so a
  ///     resumed session comes back read-only. The desktop's exit-plan control calls this
  ///     with 'enabled: false'; entering is done by the plan skill's own load, and the
  ///     endpoint accepts true so a client can restore the state explicitly.</summary>
  private static async Task<IResult> SetPlanModeAsync(Guid id, SetPlanModeRequest request,
      ApiComposition composition, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(composition);
    if (request.Enabled is not { } enabled)
    {
      return Results.Json(new ErrorResponse("MissingEnabled",
          "'enabled' is required: true to enter plan mode, false to exit it."),
          statusCode: StatusCodes.Status400BadRequest);
    }

    ApiSession? session = composition.Sessions.Find(id);
    if (session is null)
    {
      return NotFound(id);
    }

    if (session.Session.Services.GetService(typeof(IRootTurnChannel)) is IRootTurnChannel channel
        && !await channel.SetPlanModeAsync(enabled, ct).ConfigureAwait(false))
    {
      return Fail(new DomainError("HostUnavailable",
          "the plan-mode change could not be sent to the conversation host."));
    }

    PlanModeState state = session.Session.Services.GetRequiredService<PlanModeState>();
    if (enabled)
    {
      state.Enter();
    }
    else
    {
      state.Exit();
    }

    Result<string> saved = await session.Session.Services.GetRequiredService<IAgentStore>()
        .SetPlanModeAsync(session.Session.RootId, enabled, ct).ConfigureAwait(false);
    return saved.IsSuccess ? Results.Ok(Describe(session)) : Fail(saved.Error);
  }

  /// <summary>Closes one session: its row is completed and its host process is stopped.
  ///     </summary>
  private static async Task<IResult> DeleteSessionAsync(Guid id, ApiComposition composition)
  {
    ArgumentNullException.ThrowIfNull(composition);
    return await composition.Sessions.CloseAsync(id).ConfigureAwait(false)
        ? Results.NoContent()
        : NotFound(id);
  }

  /// <summary>The wire shape of one open session: its head model and the whole model choice it
  ///     currently runs under, as the same document a request carries.</summary>
  private static SessionResponse Describe(ApiSession session)
  {
    ArgumentNullException.ThrowIfNull(session);
    ModelChoice current = session.Session.Preferences is { } preferences
        ? ModelChoice.From(preferences)
        : ModelChoice.For(session.Session.ModelId);
    string model = current.Entries is { Count: > 0 } entries
        ? entries[0].ModelId
        : session.Session.ModelId;

    bool planMode = session.Session.Services.GetService<PlanModeState>()?.Enabled == true;
    return new SessionResponse(session.Id.ToString(), session.WorkspaceRoot,
        session.Session.ProviderName, model, ChoiceDocument(current), planMode);
  }

  /// <summary>The model choice a request carried, or null when it carried none. The document
  ///     goes through the one strict codec every surface shares.</summary>
  /// <param name="element">The request's 'choice' member, or null.</param>
  private static Result<ModelChoice?> ParseChoice(JsonElement? element)
      => element is { } value
          ? ModelChoiceJson.Parse(value.GetRawText()).Map(choice => (ModelChoice?)choice)
          : Result.Success<ModelChoice?>(null);

  /// <summary>One choice rendered as the response's JSON document.</summary>
  /// <param name="choice">The choice to render.</param>
  private static JsonElement ChoiceDocument(ModelChoice choice)
  {
    using JsonDocument document = JsonDocument.Parse(ModelChoiceJson.Serialize(choice));
    return document.RootElement.Clone();
  }

  private static IResult NotFound(Guid id) => Results.Json(new ErrorResponse("SessionNotFound",
      $"no session '{id}' is open on this server."),
      statusCode: StatusCodes.Status404NotFound);

  /// <summary>Maps a domain failure onto the one error shape, with the status its code earns.
  ///     </summary>
  private static IResult Fail(DomainError error)
  {
    ArgumentNullException.ThrowIfNull(error);
    int status = error.Code switch
    {
      "WorkspaceLocked" => StatusCodes.Status409Conflict,
      "SessionNotFound" => StatusCodes.Status404NotFound,
      _ => StatusCodes.Status400BadRequest,
    };

    return Results.Json(new ErrorResponse(error.Code, error.Message), statusCode: status);
  }

  /// <summary>Sends one message to a session and streams the turn's events back.</summary>
  /// <param name="id">The session to run the turn on.</param>
  /// <param name="request">The user's message.</param>
  /// <param name="composition">The composition holding the sessions.</param>
  /// <param name="http">The response the stream is written to.</param>
  /// <param name="ct">The caller's stop.</param>
  private static async Task SendMessageAsync(Guid id, SendMessageRequest request,
      ApiComposition composition, HttpContext http, CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(request);
    ArgumentNullException.ThrowIfNull(composition);
    ArgumentNullException.ThrowIfNull(http);

    ApiSession? session = composition.Sessions.Find(id);
    if (session is null)
    {
      await WriteErrorAsync(http, StatusCodes.Status404NotFound, new ErrorResponse(
          "SessionNotFound", $"no session '{id}' is open on this server."), ct).ConfigureAwait(false);
      return;
    }

    if (string.IsNullOrWhiteSpace(request.Text))
    {
      await WriteErrorAsync(http, StatusCodes.Status400BadRequest, new ErrorResponse("MissingText",
          "'text' is required."), ct).ConfigureAwait(false);
      return;
    }

    // ONE TURN AT A TIME. A conversation appends to one message list and walks one model, so a
    // second concurrent turn would interleave two transcripts; refusing is the honest answer.
    if (!await session.TurnGate.WaitAsync(0, ct).ConfigureAwait(false))
    {
      await WriteErrorAsync(http, StatusCodes.Status409Conflict, new ErrorResponse("TurnInFlight",
          "this session is already running a turn; wait for it to settle or interrupt it."), ct)
          .ConfigureAwait(false);
      return;
    }

    try
    {
      await ApiMessageStream.StreamAsync(http, session, request.Text, composition.Sessions, ct)
          .ConfigureAwait(false);
    }
    finally
    {
      _ = session.TurnGate.Release();
    }
  }

  /// <summary>Writes one error response directly, for the paths that run before a stream
  ///     starts and therefore cannot return an <see cref="IResult"/>.</summary>
  private static async Task WriteErrorAsync(HttpContext http, int status, ErrorResponse error,
      CancellationToken ct)
  {
    http.Response.StatusCode = status;
    await http.Response.WriteAsJsonAsync(error, ct).ConfigureAwait(false);
  }
  /// <summary>Stops the turn a session is running, in the host that is running it.</summary>
  /// <param name="id">The session whose turn is stopped.</param>
  /// <param name="composition">The composition holding the sessions.</param>
  private static IResult InterruptSession(Guid id, ApiComposition composition)
  {
    ArgumentNullException.ThrowIfNull(composition);

    ApiSession? session = composition.Sessions.Find(id);
    if (session is null)
    {
      return NotFound(id);
    }

    if (session.LiveTurnId is not { } turnId)
    {
      return Results.Json(new ErrorResponse("NoTurnInFlight",
          "this session is not running a turn."), statusCode: StatusCodes.Status409Conflict);
    }

    // THE INTERRUPT GOES TO THE HOST, not to the caller's stream: abandoning the stream leaves
    // the host executing the turn and persisting it.
    IRootTurnChannel channel = session.Session.Services.GetRequiredService<IRootTurnChannel>();
    channel.InterruptRootTurn(turnId);
    return Results.Ok(new InterruptResponse(turnId));
  }

  /// <summary>The session's persisted transcript, oldest first.</summary>
  /// <param name="id">The session to read.</param>
  /// <param name="composition">The composition holding the sessions.</param>
  /// <param name="ct">Cancellation.</param>
  private static async Task<IResult> GetHistoryAsync(Guid id, ApiComposition composition,
      CancellationToken ct)
  {
    ArgumentNullException.ThrowIfNull(composition);

    ApiSession? session = composition.Sessions.Find(id);
    if (session is null)
    {
      return NotFound(id);
    }

    IAgentStore store = session.Session.Services.GetRequiredService<IAgentStore>();
    Result<IReadOnlyList<Message>> transcript = await store
        .GetTranscriptAsync(session.Session.RootId, ct).ConfigureAwait(false);

    return transcript.IsSuccess
        ? Results.Ok(new TranscriptResponse([.. transcript.Value.Select(DescribeMessage)]))
        : Fail(transcript.Error);
  }

  /// <summary>One persisted message, in the wire shape.</summary>
  private static TranscriptMessage DescribeMessage(Message message)
  {
    ArgumentNullException.ThrowIfNull(message);
    return new TranscriptMessage(message.Role.ToString(), message.Content, message.Timestamp,
        message.IsSummary);
  }
  /// <summary>The last fault boundary: an endpoint that throws answers with the one error
  ///     shape rather than Kestrel's empty 500, so a client always has a code to branch on.
  ///     </summary>
  /// <param name="context">The request that faulted.</param>
  private static async Task WriteFaultAsync(HttpContext context)
  {
    ArgumentNullException.ThrowIfNull(context);

    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new ErrorResponse("InternalFault",
        "the server faulted while serving this request; its log carries the detail."),
        context.RequestAborted).ConfigureAwait(false);
  }

  /// <summary>Refuses a request that does not carry the configured bearer token. With no
  ///     token stored the server accepts every local caller, which is the documented default
  ///     for a loopback-only surface.</summary>
  /// <param name="context">The request being served.</param>
  /// <param name="next">The rest of the pipeline.</param>
  private static async Task RequireBearerTokenAsync(HttpContext context, RequestDelegate next)
  {
    ArgumentNullException.ThrowIfNull(context);
    ArgumentNullException.ThrowIfNull(next);

    ApiOptions options = context.RequestServices.GetRequiredService<ApiOptions>();
    if (options.BearerToken is { } expected)
    {
      string? presented = PresentedToken(context.Request.Headers.Authorization.ToString());
      if (!TokenEquals(presented, expected))
      {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new ErrorResponse("Unauthorized",
            "this server requires a bearer token; send 'Authorization: Bearer <token>'."),
            context.RequestAborted).ConfigureAwait(false);
        return;
      }
    }

    await next(context).ConfigureAwait(false);
  }

  /// <summary>The token behind an Authorization header, or null when the header names none.
  ///     </summary>
  private static string? PresentedToken(string header)
  {
    const string Scheme = "Bearer ";
    return header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
        ? header[Scheme.Length..].Trim()
        : null;
  }

  /// <summary>Compares a presented token to the expected one in fixed time, so a caller
  ///     cannot learn the token one byte at a time from response timing.</summary>
  private static bool TokenEquals(string? presented, string expected)
  {
    if (presented is null)
    {
      return false;
    }

    byte[] left = Encoding.UTF8.GetBytes(presented);
    byte[] right = Encoding.UTF8.GetBytes(expected);
    return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
  }
}

/// <summary>One health answer: whether the server is serving, which database it is a guest
///     in, and whether a provider credential is configured.</summary>
/// <param name="Status">Always <c>ok</c> for a request that was answered.</param>
/// <param name="Database">The absolute path of the app database the server reads.</param>
/// <param name="Provider">The provider a session opens on when a caller names none.</param>
/// <param name="Credential">Whether a provider credential is configured.</param>
/// <param name="OpenApi">The path of the generated document describing this surface.</param>
internal sealed record HealthResponse(string Status, string Database, string Provider,
    string Credential, string OpenApi);

/// <summary>One failure, in the shape every endpoint returns it.</summary>
/// <param name="Code">The stable machine-readable code a client branches on.</param>
/// <param name="Message">The human-readable explanation.</param>
internal sealed record ErrorResponse(string Code, string Message);

/// <summary>A request to open one session.</summary>
/// <param name="Workspace">The absolute workspace directory the session works in.</param>
/// <param name="Provider">The provider to compose the session on, or null for the default.
///     </param>
/// <param name="Choice">The model choice document to serve the session, or null to inherit the
///     workspace's stored choice in full.</param>
internal sealed record CreateSessionRequest(string? Workspace, string? Provider,
    JsonElement? Choice);

/// <summary>The turn an interrupt stopped.</summary>
/// <param name="TurnId">The id of the turn that was stopped.</param>
internal sealed record InterruptResponse(string TurnId);

/// <summary>One persisted message.</summary>
/// <param name="Role">The message's role: user, assistant, tool, or system.</param>
/// <param name="Content">The message's text.</param>
/// <param name="Timestamp">When it was appended.</param>
/// <param name="IsSummary">Whether this message is a chain step's brief.</param>
internal sealed record TranscriptMessage(string Role, string Content, DateTimeOffset Timestamp,
    bool IsSummary);

/// <summary>A session's persisted transcript.</summary>
/// <param name="Messages">The messages, oldest first.</param>
internal sealed record TranscriptResponse(IReadOnlyList<TranscriptMessage> Messages);
/// <summary>One message to send to a session.</summary>
/// <param name="Text">The user's message.</param>
internal sealed record SendMessageRequest(string? Text);
/// <summary>A request to change one session's model choice.</summary>
/// <param name="Choice">The model choice document to serve the next turn; it must name at
///     least one model, and unstated members keep the session's current choice.</param>
internal sealed record SelectModelRequest(JsonElement? Choice);

/// <summary>One open session, as every endpoint reports it.</summary>
/// <param name="Id">The session id every later call addresses.</param>
/// <param name="Workspace">The normalized workspace root.</param>
/// <param name="Provider">The provider the session is wired to.</param>
/// <param name="Model">The model its next turn will run on.</param>
/// <param name="Choice">The whole model choice the session runs under, as the same document a
///     request carries.</param>
/// <param name="PlanMode">Whether the session is in plan mode (read-only until the user exits).</param>
internal sealed record SessionResponse(string Id, string Workspace, string Provider, string Model,
    JsonElement Choice, bool PlanMode);

/// <summary>A request to write a session's plan-mode flag.</summary>
/// <param name="Enabled">True to enter plan mode, false to exit it; required.</param>
internal sealed record SetPlanModeRequest(bool? Enabled);

/// <summary>One model a client may choose, as the API reports it.</summary>
/// <param name="Id">The base catalog model id to send back as a session's model.</param>
/// <param name="Provider">The endpoint's own name, or null when it published none.</param>
/// <param name="ContextLength">The largest context window an endpoint serving this model offers.</param>
/// <param name="MaxCompletionTokens">The largest completion budget an endpoint offers.</param>
/// <param name="SupportsTools">Whether the model accepts tool calls.</param>
/// <param name="SupportsVision">Whether the model accepts image input.</param>
/// <param name="PromptPricePerToken">The prompt price per token, or null when none was advertised.</param>
/// <param name="CompletionPricePerToken">The completion price per token, or null when none was
///     advertised.</param>
/// <param name="Description">The provider's description, or null.</param>
/// <param name="Endpoints">How many endpoints serve this model.</param>
internal sealed record ModelResponse(string Id, string? Provider, int ContextLength,
    int MaxCompletionTokens, bool SupportsTools, bool SupportsVision,
    decimal? PromptPricePerToken, decimal? CompletionPricePerToken, string? Description,
    int Endpoints);

/// <summary>Every model the provider serves.</summary>
/// <param name="Models">The models, one row per id.</param>
internal sealed record ModelListResponse(IReadOnlyList<ModelResponse> Models);

/// <summary>Every session currently open.</summary>
/// <param name="Sessions">The open sessions.</param>
internal sealed record SessionListResponse(IReadOnlyList<SessionResponse> Sessions);
