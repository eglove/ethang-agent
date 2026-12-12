using System.Globalization;

namespace eThangAgent.Cli;

/// <summary>The instructions <c>--api</c> prints: how another agent starts the harness as an
///     HTTP service and reads the document that describes it.
///     <para>THE PATHS ARE THE DEPLOYMENT'S OWN, so the instructions name the executable that
///     is beside this launcher rather than a path the reader would have to work out.</para>
///     </summary>
internal static class ApiInstructions
{
  /// <summary>The port the service binds when neither the launch nor the stored preference
  ///     names one.</summary>
  internal const int DefaultPort = 8787;

  /// <summary>The path the generated OpenAPI document is served on.</summary>
  internal const string OpenApiPath = "/openapi/v1.json";

  /// <summary>The instructions for the deployment at <paramref name="layout"/>.</summary>
  /// <param name="layout">The executables this launcher ships beside.</param>
  internal static string Compose(DeploymentLayout layout)
  {
    ArgumentNullException.ThrowIfNull(layout);
    return string.Concat(Header(layout), Instructions(layout));
  }

  /// <summary>What the service is, where its executable and document are, and how a
  ///     deployment that carries only the desktop obtains it.</summary>
  private static string Header(DeploymentLayout layout) => string.Create(CultureInfo.InvariantCulture, $$"""
    eThang Agent - HTTP API

    The harness runs as a loopback HTTP service that serves the same agent the desktop
    serves: the same system prompt, the same tools, the same workspace, the same database.

      API executable    {{layout.ApiExecutable}}
      Default port      {{DefaultPort}}
      OpenAPI document  http://127.0.0.1:{{DefaultPort}}{{OpenApiPath}}

    THE SERVICE IS ITS OWN EXECUTABLE, not a mode of the desktop. A deployment that carries it
    has it beside this launcher, at the path above; a deployment that carries only the desktop
    publishes it from the repository, which writes it beside the desktop:

      dotnet publish src/eThangAgent.Api -c Release -o <the desktop's folder>


    """);

  /// <summary>Starting the service, reading its document, authenticating, and the shape of
  ///     the surface and of one turn.</summary>
  private static string Instructions(DeploymentLayout layout) => string.Create(CultureInfo.InvariantCulture, $$"""
    START THE SERVER

      {{layout.ApiExecutable}} [--port <n>] [--database <path>] [--token <value>]

      It prints one line on stdout once it is accepting requests:

        listening http://127.0.0.1:{{DefaultPort}}/

      Read that line for the address actually bound. The port is, in order of precedence,
      --port (1-65535), the stored 'api_port' preference, then {{DefaultPort}}. The service
      binds 127.0.0.1 only, so it is reachable from this machine and nowhere else. It serves
      until it is stopped: Ctrl+C, or killing the process. Exit code 2 means the launch was
      refused, and the reason is on stderr as "[Code] message".

    READ THE OPENAPI DOCUMENT

      curl http://127.0.0.1:{{DefaultPort}}{{OpenApiPath}}

      The document is generated from the mapped endpoints, so it is the authoritative
      description of every route, request and response. GET /v1/health names that path too,
      so a client never has to guess it, and reports whether a provider credential is
      configured:

        {"status":"ok","database":"<path>","provider":"openrouter",
         "credential":"configured","openApi":"{{OpenApiPath}}"}

      "credential":"unconfigured" means no provider key is stored, so no turn can run until
      one is configured in the desktop's Settings window.

    AUTHENTICATION

      A server started with --token, or one that has a stored token, requires
      "Authorization: Bearer <token>" on every request, the OpenAPI document included. A
      server with no token configured accepts any local caller.

    THE SURFACE

      GET    /v1/health                   the database served, and whether a credential is configured
      GET    /v1/models                   the model ids a session can be opened on
      POST   /v1/sessions                 {"workspace":"<absolute dir>","model":"<id>"}
      GET    /v1/sessions                 the sessions this server has open
      GET    /v1/sessions/{id}            one open session
      POST   /v1/sessions/{id}/model      {"modelId":"<id>"} - the next turn runs on it
      POST   /v1/sessions/{id}/messages   {"text":"..."} - one turn, streamed
      GET    /v1/sessions/{id}/messages   the persisted transcript, oldest first
      POST   /v1/sessions/{id}/interrupt  stop the turn that is running
      DELETE /v1/sessions/{id}            close the session

    READING A TURN

      A session runs one turn at a time: a second POST to its messages endpoint while a turn
      is running answers 409 TurnInFlight. That endpoint streams text/event-stream, and every
      'data:' line is one JSON frame of the shape {"kind":...,"payload":...}. The kinds are
      delta, reasoning, notice, tool, context, usage, progress, rewind and model-dropped, and
      the last frame is settled (payload is the answer) or error (payload is
      {"code":"...","message":"..."}).

      A dropped connection does not stop the turn: the answer is persisted as it runs, so read
      it back from GET /v1/sessions/{id}/messages.

    FIRST THREE CALLS

      {{layout.ApiExecutable}}
      curl http://127.0.0.1:{{DefaultPort}}{{OpenApiPath}}
      curl http://127.0.0.1:{{DefaultPort}}/v1/models

    """);
}
