using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Composition;

/// <summary>Persists the root session around a turn loop: appends EVERY message the turn
///     added (user, assistant tool-call messages, tool results, continuation prompts,
///     nudges, turn-failure notices — the full slice from the already-persisted index) so the
///     transcript is a lossless resume source, and marks the row Completed on graceful
///     exit. Failed turns persist too: cancellation is protocol-repaired by the loop and
///     a provider failure appends the loop's "[turn failed]" System line — both leave
///     the transcript valid and self-describing, and dropping them would make resume
///     unfaithful. Persistence failures surface via reportError; the session
///     continues.</summary>
/// <remarks>Spec D9: the root agent also persists every message continuously, at the safe
///     point it is added (see <see cref="RootTranscriptSink"/>). The end-of-turn append is
///     therefore the BACKSTOP, not the primary write: it must append only what has not
///     already landed. A doubled turn corrupts resume — the exact failure continuous
///     persistence exists to prevent — so the skip is mandatory, never an optimization.
///     <para>The baseline is ABSOLUTE and comes from the CONVERSATION, never from a count of
///     what one sink instance happened to write. A sink's own tally is relative: it starts at
///     zero, so it coincides with the conversation index on a fresh session and diverges on
///     a resumed one (the hydrated prefix was persisted by the session that wrote it) and
///     while the sink is inert. The conversation is the only authority on its own length;
///     the sink is asked only how far it has advanced.</para></remarks>
public class RootSessionLifecycle(IAgentStore store, IAgentTranscriptStore? transcriptSink = null)
{
  /// <summary>Appends the messages that are not yet persisted, starting at the ABSOLUTE
  ///     conversation index <paramref name="alreadyPersisted"/>. When a sink is wired it can
  ///     only ever have advanced FURTHER than that index (it starts there), so the later of
  ///     the two is the truth: a fresh session, a resumed session, and an inert sink all
  ///     append exactly the unpersisted slice. An index outside the conversation's range is
  ///     reported and skipped rather than silently slicing the wrong messages.
  ///     <para>The sink's reported index is a LOWER BOUND, not the whole truth: its bounded
  ///     flush may leave a message queued while the count sits below it. Every message this
  ///     path writes is therefore reported back to the sink
  ///     (<see cref="RootTranscriptSink.NotePersistedByBackstop"/>), so the two writers can
  ///     never both persist the same message.</para>
  ///     <para><paramref name="assistantText"/> is the turn's final assistant text, part of
  ///     this operation's contract since the brief named it. It is deliberately NOT persisted
  ///     as a separate row: the assistant message is already in the conversation and lands
  ///     through the slice above, so writing it again would duplicate the turn. It is
  ///     validated (non-null) so a caller that forgets it fails at the boundary.</para></summary>
  public virtual async Task AppendExchangeAsync(AgentId rootId, Conversation conversation,
      int alreadyPersisted, string assistantText, Action<string> reportError)
  {
    ArgumentNullException.ThrowIfNull(conversation);
    ArgumentNullException.ThrowIfNull(assistantText);
    ArgumentNullException.ThrowIfNull(reportError);
    IReadOnlyList<Message> messages = conversation.Messages;
    int persisted = Math.Max(alreadyPersisted, await PersistedIndexAsync().ConfigureAwait(false));
    if (persisted < 0 || persisted > messages.Count)
    {
      reportError($"Error [InvalidSlice]: turn persistence skipped — message count {persisted} outside conversation range 0..{messages.Count}.");
      return;
    }

    for (int i = persisted; i < messages.Count; i++)
    {
      Result<string> appended = await store.AppendMessageAsync(rootId, messages[i], CancellationToken.None)
          .ConfigureAwait(false);
      if (!appended.IsSuccess)
      {
        reportError($"Error [{appended.Error.Code}]: {appended.Error.Message}");
        continue;
      }

      // The sink's bounded flush can leave this same message QUEUED while reporting a count
      // below it. Now that the row exists, tell the sink to drop it - otherwise the sink's
      // next flush writes it again and the turn is doubled. The seam carries the hand-off, so
      // any sink implementation gets the same protection.
      _ = transcriptSink?.NotePersistedByBackstop(messages[i]);
    }
  }

  /// <summary>Replaces the whole persisted transcript with the conversation's current
  ///     messages — the persistence path of a compacted turn, where a mid-turn shrink
  ///     would make the append-slice contract double-count. The sink performs the
  ///     replacement when it can (resetting its baseline with it); when the sink is inert
  ///     or its write failed, THIS path writes the replacement, so a compacted turn is never
  ///     silently lost. Failures surface via reportError; the session continues.</summary>
  public virtual async Task ReplaceTranscriptAsync(AgentId rootId, Conversation conversation, Action<string> reportError)
  {
    ArgumentNullException.ThrowIfNull(conversation);
    ArgumentNullException.ThrowIfNull(reportError);
    if (conversation.Messages.Count == 0)
    {
      reportError("Error [EmptyConversation]: transcript replacement skipped — the conversation is empty.");
      return;
    }

    // The sink is tried first through the seam; when it cannot write (an inert sink, or a
    // failed write) this path writes the replacement itself. Either way the sink is TOLD the
    // outcome, because its baseline must describe the conversation's current length - a
    // baseline left at the pre-prune length makes the next turn skip its whole slice.
    if (transcriptSink is not null)
    {
      if (await transcriptSink.TryReplaceAsync(conversation.Messages).ConfigureAwait(false))
      {
        return;
      }

      // The sink could not write it (inert, or the store refused). This path writes the
      // replacement and then tells the sink, so its baseline matches the conversation.
      transcriptSink.NoteReplacedByBackstop(conversation.Messages);
    }

    Result<string> replaced = await store.ReplaceTranscriptAsync(rootId, conversation.Messages).ConfigureAwait(false);
    if (!replaced.IsSuccess)
    {
      reportError($"Error [{replaced.Error.Code}]: {replaced.Error.Message}");
    }
  }

  /// <summary>Writes a root session's row as its WORK stands: the status a turn left it in, why,
  ///     and what that turn reported. Unlike <see cref="CompleteAsync"/>, which closes a
  ///     conversation at teardown, this follows the turn - a session at rest reads terminal, and
  ///     the next turn puts it back to Running.
  ///     <para>THE REPORT IS THE TURN'S OWN TEXT. A workflow node's caller reads it back as the
  ///     node's outcome, so a write that left it null would report a finished node as having
  ///     concluded nothing.</para>
  ///     <para>A RUNNING WRITE CLEARS THE COMPLETION TIME, because a session with a turn in flight
  ///     has not completed anything. Leaving the previous turn's timestamp there would date a run
  ///     that is still going.</para></summary>
  /// <param name="rootId">The root session to write.</param>
  /// <param name="status">Where its work stands.</param>
  /// <param name="reason">Why, for a failed status, or null.</param>
  /// <param name="report">What the turn produced, or null.</param>
  /// <param name="reportError">Where a persistence fault is stated.</param>
  public virtual async Task RecordStatusAsync(AgentId rootId, AgentStatus status,
      AgentFailureReason? reason, string? report, Action<string> reportError)
  {
    ArgumentNullException.ThrowIfNull(reportError);
    Result<AgentRecord> record = await store.GetAsync(rootId).ConfigureAwait(false);
    if (!record.IsSuccess)
    {
      reportError($"Error [{record.Error.Code}]: {record.Error.Message}");
      return;
    }

    Result<string> updated = await store.UpdateAsync(record.Value with
    {
      Status = status,
      FailureReason = reason,
      CompletedAt = status is AgentStatus.Running ? null : DateTimeOffset.UtcNow,
      FinalReport = report,
    }).ConfigureAwait(false);
    if (!updated.IsSuccess)
    {
      reportError($"Error [{updated.Error.Code}]: {updated.Error.Message}");
    }
  }

  public virtual async Task CompleteAsync(AgentId rootId, Action<string> reportError)
  {
    ArgumentNullException.ThrowIfNull(reportError);
    Result<AgentRecord> record = await store.GetAsync(rootId).ConfigureAwait(false);
    if (!record.IsSuccess)
    {
      reportError(record.IsSuccess
          ? $"Error [NotFound]: root session {rootId} was not found."
          : $"Error [{record.Error.Code}]: {record.Error.Message}");
      return;
    }

    Result<string> updated = await store.UpdateAsync(record.Value with
    {
      Status = AgentStatus.Completed,
      CompletedAt = DateTimeOffset.UtcNow,
    }).ConfigureAwait(false);
    if (!updated.IsSuccess)
    {
      reportError($"Error [{updated.Error.Code}]: {updated.Error.Message}");
    }
  }

  /// <summary>The sink's absolute persisted index, or 0 when no sink is wired (legacy
  ///     wiring: the caller's count is the whole truth).</summary>
  private async Task<int> PersistedIndexAsync() => transcriptSink is null
      ? 0
      : await transcriptSink.FlushedCount().ConfigureAwait(false);
}
