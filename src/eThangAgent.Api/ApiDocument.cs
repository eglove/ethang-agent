using Microsoft.OpenApi;

namespace eThangAgent.Api;

/// <summary>What the generated document says about the surface as a whole: its title, and the
///     framing rules a client cannot read off the operations.</summary>
internal static class ApiDocument
{
  /// <summary>The document's title.</summary>
  internal const string Title = "eThangAgent Agent API";

  /// <summary>The document's description: the server's posture, and how to read a turn.
  ///     </summary>
  internal const string Description = """
    A loopback-only HTTP surface over one agent, serving the same tools, workspace and
    database the desktop serves. Every request carries 'Authorization: Bearer <token>'
    when the server was started with a token.

    GET /v1/health names the path of this document and reports whether a provider
    credential is configured. A session runs under a model choice: the ordered model list
    with its vendors, the routing variant, the retention tier, reasoning effort, and the
    sampling knobs. POST /v1/sessions takes that choice as a 'choice' object and applies it
    over the workspace's stored choice - the same choice the desktop's pickers write - so a
    caller that names nothing inherits the workspace's choice in full and one that names
    only some members overrides those. A session must end up naming a model (read
    GET /v1/models for the ids), because the harness never substitutes one.

    A session runs one turn at a time: a second POST to its messages endpoint while a
    turn is running answers 409 TurnInFlight. That endpoint streams text/event-stream,
    and every 'data:' line is one JSON frame of the shape {kind, payload}. The kinds are
    delta, reasoning, notice, tool, context, usage, progress, rewind and model-dropped,
    and the last frame is settled (payload is the answer) or error (payload is
    {code, message}).

    A dropped connection does not stop the turn: the answer is persisted as it runs, so
    read it back from GET /v1/sessions/{id}/messages. Stopping work is
    POST /v1/sessions/{id}/interrupt.
    """;

  /// <summary>Writes the title and the description onto the document being generated.</summary>
  /// <param name="document">The document to describe.</param>
  internal static void Describe(OpenApiDocument document)
  {
    ArgumentNullException.ThrowIfNull(document);

    document.Info.Title = Title;
    document.Info.Description = Description;
  }
}
