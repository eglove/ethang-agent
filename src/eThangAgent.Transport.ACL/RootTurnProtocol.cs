using System.Text.Json;
using System.Text.Json.Serialization;

namespace eThangAgent.Transport.ACL;

/// <summary>One image the user attached to a turn (issue #20): the sniffed media type and
///     its base64 payload, carried so the host can rebuild the same MessagePart the app's
///     transcript already shows.</summary>
public sealed record RootTurnImage(string MediaType, string Base64Data);

/// <summary>One app-supplied message that must reach the host's conversation BEFORE the
///     turn's user input (spec D6). The app owns these mutations - a ! command's
///     model-facing line and the read output of a message's <c>@</c> references - and each is
///     a CONVERSATION mutation, so they travel as one rather than being re-derived host-side
///     (the host has no command runner and no workspace reader, and inventing either would be
///     a second implementation of the app's own surface). <see cref="Role"/> is
///     <c>system</c> for the command line and <c>user</c> for a reference's read output.
///     <para><see cref="Images"/> carries what the reference's read ATTACHED - a picture, or a
///     PDF page rendered to PNG. The app read the file and holds the bytes, so an image that
///     did not travel would leave the model reading a marker for a picture it never received.
///     Empty for every message that attaches nothing, which is every command line and every
///     text reference.</para></summary>
public sealed record RootTurnPreTurnMessage(string Role, string Text)
{
  /// <summary>The images this message carries, in the order the read attached them.</summary>
  public IReadOnlyList<RootTurnImage> Images { get; init; } = [];
}

/// <summary>Where a session-request puts the session it asks for. The values are the wire
///     vocabulary; a request that names none is a chain launch, which continues the session
///     that asked and keeps its card.</summary>
public static class SessionRequestPlacements
{
  /// <summary>A cell beside the requesting agent's cell: the user asked for this agent.</summary>
  public const string Sibling = "sibling";

  /// <summary>No cell: the agent runs in the background, and its spend rolls into the
  ///     requesting agent's statusline.</summary>
  public const string Background = "background";

  /// <summary>In place of the requesting agent's cell: the context handoff that ends it.
  ///     </summary>
  public const string Replace = "replace";
}

/// <summary>One host→app request to start a NEW session in the workspace (issue #234).
///     Emitted as a <c>session-request</c> root-turn event by a model's own
///     <c>agent.launch</c>; the app creates the session, places it as <see cref="Placement"/>
///     says, and answers over the <c>session-response</c> envelope kind.</summary>
public sealed record SessionRequestPayload(string RequestId, string Prompt)
{
  /// <summary>The workspace the new session lands in, or null when the request continues the
  ///     session that asked. It scopes a sibling and a background launch alike: the app answers
  ///     requests per tab, and a payload naming no workspace would leave it to guess which tab,
  ///     and guessing is how a session lands in a workspace the caller is not working in.
  ///     <para>IT IS A PLACEMENT FACT, NOT AN OWNERSHIP ONE. It says WHERE the session goes and
  ///     nothing about who it belongs to: there is no ancestor reference, no nesting fact, and no
  ///     relationship of any kind, because the row this produces must be indistinguishable from a
  ///     session the user opened by hand.</para>
  ///     <para>OMITTED FROM THE WIRE WHEN NULL, so a chain launch's and a handoff's serialized
  ///     form stays byte-identical to the one it produced before this member existed.</para>
  ///     </summary>
  [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  public string? WorkspaceId { get; init; }

  /// <summary>Where the new session goes, as one of <see cref="SessionRequestPlacements"/>,
  ///     or null for a chain launch - the shape that predates placements and continues the
  ///     session that asked. Omitted from the wire when null, like the workspace member above.
  ///     </summary>
  [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  public string? Placement { get; init; }

  /// <summary>The caption the new session's cell shows, or null for the workspace name the
  ///     cell falls back to (issue #338). A launch states a label because a model that started
  ///     several agents must be able to say which one it meant; a handoff's cell states
  ///     nothing. Omitted from the wire when null, like the two members above.</summary>
  [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  public string? Label { get; init; }

  /// <summary>The model choice to serve the new session, as a model choice document (the
  ///     opaque JSON shape <c>ModelChoiceJson</c> writes), or null to inherit the workspace's
  ///     own stored choice in full (issue #338). It rides beside the label for the same reason:
  ///     the app is where a session's model choice is set, and an omitted one is the ordinary
  ///     inheritance. Omitted from the wire when null, like the members above.</summary>
  [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  public string? Choice { get; init; }

  /// <summary>The agent a STOP request asks the app to stop, or null for a launch. When present
  ///     the request starts nothing: <see cref="Prompt"/> is empty, the app force-stops the agent
  ///     that id names wherever it is shown, and answers with the same id or its typed refusal
  ///     (<c>NotFound</c>, <c>NotRunning</c>). Omitted from the wire when null.</summary>
  [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  public string? StopAgentId { get; init; }
}

/// <summary>One root turn sent to a conversation host (spec D6): the user's input, the
///     images attached to it, the app-supplied messages that precede it, and the seed the app
///     already holds, so the host can run the turn without the app resending a whole
///     transcript per message.
/// <para>Equality is STRUCTURAL over every collection member (named decision): the
///     compiler-generated record equality compares them by REFERENCE, so a request that
///     survived a wire round trip would never equal the one that was sent, and a caller
///     comparing decoded requests would silently always see "different". A null member (a
///     peer that omitted the field) compares as empty.</para></summary>
public sealed record RootTurnRequest(string TurnId, string Input, IReadOnlyList<string> Seed, long Generation = 0)
{
  /// <summary>Images the user attached to THIS turn (issue #20). They ride the request
  ///     because the app is where they were staged: the host has no clipboard and no file
  ///     drop, so an image that did not travel here would be silently discarded while the
  ///     transcript still showed it attached.</summary>
  public IReadOnlyList<RootTurnImage> Images { get; init; } = [];

  /// <summary>App-supplied messages the host appends to its conversation BEFORE the user
  ///     input (slash invocation lines, ! command lines). Empty for an ordinary turn.</summary>
  public IReadOnlyList<RootTurnPreTurnMessage> PreTurn { get; init; } = [];

  /// <summary>The external paths this session has been granted by a quoted message path, as
  ///     absolute paths. They ride the request because the GRANT is made where the message is
  ///     parsed - in the app - while the tools that must honour it resolve paths in the host,
  ///     which is a different process with its own container. A grant that did not travel would
  ///     leave the host refusing the very file the user quoted.
  ///     <para>THE APP IS THE AUTHORITY, so the host applies the list rather than deriving one:
  ///     re-parsing the input host-side would be a second implementation of the quoting rule,
  ///     and the two would drift. Empty for an ordinary turn, and omitted from the wire when
  ///     empty, so a turn carrying no grant serializes exactly as it did before this existed.
  ///     </para></summary>
  public IReadOnlyList<string> GrantedPaths { get; init; } = [];

  /// <summary>The app's LIVE model preferences, as opaque JSON (the
  ///     <c>SessionModelPreferencesJson</c> wire form), or null for an ordinary turn.
  ///     <para>WHY THE TURN CARRIES IT (2026-10-22): the model picker lives in the app and
  ///     the conversation's agent lives in the host process, so a choice that did not
  ///     travel never reached the model that served the turn - every host turn resolved
  ///     from the persisted pin (the bootstrap routing id, i.e. "nothing selected") and
  ///     served the fallback while the app displayed the user's pick. Transport carries the
  ///     string verbatim and NEVER interprets it; the host decodes it.</para></summary>
  public string? ModelPreferences { get; init; }

  /// <summary>The app's live plan-mode flag, or null when the sender does not name one.
  ///     The host applies it before running the turn, so a resumed session's flag and the
  ///     exit that precedes an approval turn travel with the turn itself. Omitted from the
  ///     wire when null, so a turn carrying none serializes as it did before this existed.
  ///     </summary>
  [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  public bool? PlanMode { get; init; }

  /// <summary>The IDENTITY of the user message this turn delivers, or null when the sender
  ///     does not name one. The host treats it as the business key of the turn's input: a
  ///     hydrated conversation that already holds a message with this identity has ALREADY
  ///     received it, so a resent turn appends nothing.
  ///     <para>WHY AN IDENTITY AND NOT THE TEXT: the same sentence typed twice in one session
  ///     is two messages and must reach the model twice. Equality on text would silently drop
  ///     the second one. Null is the ordinary case for a peer that has no identity to offer,
  ///     and it keeps today's behaviour exactly - one append, no deduplication.</para></summary>
  [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
  public string? UserMessageId { get; init; }

  /// <summary>The idle window the APP will enforce on this turn, or null when the app
  ///     does not name one.
  ///     <para>WHY THE TURN CARRIES IT (2026-10-22): the app fails a turn whose host goes
  ///     SILENT for this long, and the host is the only side that knows whether it is
  ///     busy or dead. A long tool call (an exec script, a subagent wait) produces no
  ///     events at all, so silence meant "busy" and the app reported a HEALTHY host as
  ///     unaddressable - then abandoned the turn while the host kept running it, which
  ///     held the turn gate and bricked every later turn. The host now heartbeats inside
  ///     this window (<c>progress</c> events), so the window measures liveness instead of
  ///     busyness. The app owns the policy; the host is told the number it must beat.</para></summary>
  public TimeSpan? IdleTimeout { get; init; }

  /// <summary>Structural equality over the scalars AND every collection member. The
  ///     collection half is delegated so this method stays one readable expression (the
  ///     repository's complexity ceiling) - the comparison itself is unchanged.</summary>
  public bool Equals(RootTurnRequest? other)
      => other is not null
          && string.Equals(TurnId, other.TurnId, StringComparison.Ordinal)
          && string.Equals(Input, other.Input, StringComparison.Ordinal)
          && Generation == other.Generation
          && string.Equals(ModelPreferences, other.ModelPreferences, StringComparison.Ordinal)
          && Nullable.Equals(PlanMode, other.PlanMode)
          && string.Equals(UserMessageId, other.UserMessageId, StringComparison.Ordinal)
          && Nullable.Equals(IdleTimeout, other.IdleTimeout)
          && CollectionsEqual(other);

  private bool CollectionsEqual(RootTurnRequest other)
      => CollectionsEqual(this, other);

  /// <summary>The collection half, static so each family of members is compared in one place
  ///     and neither the equality nor the hash grows a branch per collection.</summary>
  private static bool CollectionsEqual(RootTurnRequest left, RootTurnRequest right)
      => SequenceEqual(left.Seed, right.Seed, StringComparer.Ordinal)
          && SequenceEqual(left.Images, right.Images, null)
          && SequenceEqual(left.PreTurn, right.PreTurn, null)
          && SequenceEqual(left.GrantedPaths, right.GrantedPaths, StringComparer.Ordinal);

  /// <summary>Element-wise comparison treating a null member as empty, which is how a peer
  ///     that omitted the field compares against one that sent it.</summary>
  private static bool SequenceEqual<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right,
      IEqualityComparer<T>? comparer)
      => (left ?? []).SequenceEqual(right ?? [], comparer);

  public override int GetHashCode()
  {
    HashCode hash = default;
    hash.Add(TurnId, StringComparer.Ordinal);
    hash.Add(Input, StringComparer.Ordinal);
    hash.Add(Generation);
    hash.Add(ModelPreferences, StringComparer.Ordinal);
    hash.Add(PlanMode);
    hash.Add(UserMessageId, StringComparer.Ordinal);
    hash.Add(IdleTimeout);
    foreach (string entry in Seed ?? [])
    {
      hash.Add(entry, StringComparer.Ordinal);
    }

    foreach (RootTurnImage image in Images ?? [])
    {
      hash.Add(image);
    }

    foreach (RootTurnPreTurnMessage message in PreTurn ?? [])
    {
      hash.Add(message);
    }

    foreach (string path in GrantedPaths ?? [])
    {
      hash.Add(path, StringComparer.Ordinal);
    }

    return hash.ToHashCode();
  }
}

/// <summary>One event streamed back for a root turn. Kinds are exactly `delta`,
///     `reasoning`, `notice`, `tool`, `settled`, `progress`, `session-request`, and
///     `context` - the first five are the surface the session view renders; `progress` is
///     the LIVENESS HEARTBEAT
///     (2026-10-22): the host emits it when a turn has been quiet, so the app can tell
///     "the host is busy" from "the host stopped answering" instead of failing a healthy
///     long turn; `session-request` is the host's app-ward request to start a NEW session
///     in the workspace (issue #234), emitted by a model's own launch;
///     `context` carries the session's context accounting (issue #255) as a
///     <see cref="RootTurnContextPayload"/> JSON object, so the status bar's CTX line
///     advances for a host-run turn exactly as it did in-process; `plan-mode` carries the
///     host session's plan-mode flag as a <see cref="RootTurnPlanModePayload"/> JSON object,
///     so the status bar's readout and exit control follow the host; `usage` carries one
///     recorded provider call's spend (issue #24) as a <see cref="RootTurnUsagePayload"/>
///     JSON object, so the status bar's session cost advances the same way; `rewind` carries
///     an EMPTY payload and means the text the failed attempt streamed is withdrawn before
///     the retry streams its own.
/// <para>PROTOCOL REQUIREMENT FOR HOST IMPLEMENTERS: <see cref="Generation"/> MUST be echoed
///     verbatim from the <see cref="RootTurnRequest"/> that produced the event. The app mints
///     a fresh generation per turn and delivers an event only when BOTH the turn id and the
///     generation match the live turn, so a host that omits or invents this value has every
///     event silently dropped and its turns fail on the idle bound. The echo is what makes a
///     reused turn id safe: a settle from a timed-out predecessor carries the OLD generation
///     and is ignored instead of completing the new turn with the old payload.</para></summary>
public sealed record RootTurnEvent(string TurnId, string Kind, string Payload, long Generation = 0);


/// <summary>The root-turn wire codec. Strict at both boundaries (spec error contract):
///     a missing turn id or an unknown event kind is a named protocol error, never a
///     silently dropped envelope.</summary>
public static class RootTurnProtocol
{
  /// <summary>The event kinds the wire carries: the five the session view renders,
  ///     `progress` the liveness heartbeat, `session-request` the host's app-ward
  ///     request to start a NEW session (issue #234), and `context` the session's context
  ///     accounting (issue #255), and `usage` one recorded provider call's spend (issue
  ///     #24), `rewind` the withdrawal of text a failed attempt streamed, and `model-dropped` one
  ///     model the turn's walk removed; anything
  ///     else is a protocol error, not a forward-compatible unknown.</summary>
  public static readonly IReadOnlySet<string> EventKinds = new HashSet<string>(StringComparer.Ordinal)
  {
    "delta", "reasoning", "notice", "tool", "settled", "progress", "session-request", "context",
    "usage", "rewind", "model-dropped", "plan-mode",
  };

  public static string SerializeRequest(RootTurnRequest request)
  {
    ArgumentNullException.ThrowIfNull(request);
    return JsonSerializer.Serialize(request);
  }

  public static RootTurnRequest ParseRequest(string json)
  {
    RootTurnRequest? parsed = JsonSerializer.Deserialize<RootTurnRequest>(json);
    return parsed is null || string.IsNullOrWhiteSpace(parsed.TurnId)
        ? throw new InvalidOperationException("root turn request is missing its turn id.")
        : parsed;
  }

  public static string SerializeEvent(RootTurnEvent evt)
  {
    ArgumentNullException.ThrowIfNull(evt);
    return JsonSerializer.Serialize(evt);
  }

  public static RootTurnEvent ParseEvent(string json)
  {
    RootTurnEvent? parsed = JsonSerializer.Deserialize<RootTurnEvent>(json);
    return parsed is null || string.IsNullOrWhiteSpace(parsed.TurnId) || !EventKinds.Contains(parsed.Kind)
        ? throw new InvalidOperationException(DescribeEventFault(parsed))
        : parsed;
  }

  /// <summary>Names WHICH boundary failed: a missing turn id and an unknown kind are
  ///     distinct protocol faults and must not collapse into one message.</summary>
  private static string DescribeEventFault(RootTurnEvent? parsed)
      => parsed is null || string.IsNullOrWhiteSpace(parsed.TurnId)
          ? "root turn event is missing its turn id."
          : "unknown root turn event kind '" + parsed.Kind + "'.";
}
