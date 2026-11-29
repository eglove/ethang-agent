using eThangAgent.ConversationDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain;

/// <summary>What one prune did: how many messages the eviction removed, how many the
///     rewrite kept, and whether oversized tool results in the kept tail were replaced
///     by their relocation markers.</summary>
public sealed record PruneOutcome(int MessagesEvicted, int MessagesKept, bool CompressedTail)
{
  /// <summary>True when the rewrite changed the conversation at all.</summary>
  public bool Changed => MessagesEvicted > 0 || CompressedTail;
}

/// <summary>The deterministic conversation rewrite the loop falls back to at the context
///     ceiling: evicts the oldest exchange groups per <see cref="ContextEvictionPolicy"/>,
///     and when nothing is evictable replaces oversized tool results in the kept tail with
///     their <see cref="ToolResultMarker"/> render. Pure and model-free by construction -
///     it takes a message list, a window, and a percentage, and holds no instance state.
///     <para><see cref="Plan"/> decides the rewrite without touching a conversation;
///     <see cref="Apply"/> performs it through <see cref="Conversation.Compact"/>.</para></summary>
public static class ContextPruner
{
  /// <summary>Failure code when neither eviction nor tail compression changes anything.</summary>
  public const string PruneImpossibleCode = "PruneImpossible";

  /// <summary>Fraction of the character budget above which a kept tool result is a
  ///     tail-compression candidate.</summary>
  public const double TailCompressionThresholdFraction = 0.05;

  /// <summary>The rewrite <see cref="Apply"/> would perform, decided without touching any
  ///     conversation. Fails with <see cref="PruneImpossibleCode"/> when nothing changes.</summary>
  public static Result<PruneOutcome> Plan(IReadOnlyList<Message> messages, int contextWindow,
      double targetPercent)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return Build(messages, contextWindow, targetPercent).Match(
        rewrite => Result.Success(rewrite.Outcome),
        Result.Failure<PruneOutcome>);
  }

  /// <summary>Performs the rewrite on <paramref name="conversation"/> through
  ///     <see cref="Conversation.Compact"/>, which validates tool-call/result pairing and
  ///     leaves the conversation untouched on a violation. The replacement is built from the
  ///     original list, so pairing holds by construction.</summary>
  public static Result<PruneOutcome> Apply(Conversation conversation, int contextWindow,
      double targetPercent)
  {
    ArgumentNullException.ThrowIfNull(conversation);
    IReadOnlyList<Message> messages = conversation.Messages; // snapshot, not live view
    Result<Rewrite> built = Build(messages, contextWindow, targetPercent);
    if (!built.IsSuccess)
    {
      return Result.Failure<PruneOutcome>(built.Error);
    }

    Result<bool> compacted = conversation.Compact(built.Value.Replacement);
    return compacted.IsSuccess
        ? Result.Success(built.Value.Outcome)
        : Result.Failure<PruneOutcome>(compacted.Error);
  }

  /// <summary>The decided rewrite: the message list that replaces the conversation, and what
  ///     the rewrite did.</summary>
  private readonly record struct Rewrite(List<Message> Replacement, PruneOutcome Outcome);

  /// <summary>Decides the whole rewrite in one pass, so the outcome and the replacement it
  ///     reports can never describe two different decisions.</summary>
  private static Result<Rewrite> Build(IReadOnlyList<Message> messages, int contextWindow,
      double targetPercent)
  {
    ContextEvictionPlan plan = ContextEvictionPolicy.Plan(messages, contextWindow, targetPercent);
    if (plan.EvictCount > 0)
    {
      TailCompression evicted = CompressTail(messages, plan, contextWindow, targetPercent);
      return Result.Success(new Rewrite(evicted.Kept,
          new PruneOutcome(plan.EvictCount, evicted.Kept.Count, evicted.Compressed)));
    }

    return BuildTailCompression(messages, contextWindow, targetPercent);
  }

  /// <summary>The eviction-failed path: the kept tail's 3-group floor alone exceeds the
  ///     target (tail-dominated bloat - huge recent tool results), so compression IS the
  ///     lever. Fails with <see cref="PruneImpossibleCode"/> when no candidate compresses.</summary>
  private static Result<Rewrite> BuildTailCompression(IReadOnlyList<Message> messages,
      int contextWindow, double targetPercent)
  {
    TailCompression compression = CompressTail(messages,
        new ContextEvictionPlan(ProtectedCount: 0, EvictCount: 0, KeptCount: messages.Count),
        contextWindow, targetPercent);
    if (compression.Compressed)
    {
      return Result.Success(new Rewrite(compression.Kept,
          new PruneOutcome(0, compression.Kept.Count, CompressedTail: true)));
    }

    string message = compression.RecencySkipped > 0
        ? "The kept tail is over budget, but every result large enough to compress arrived in the most"
            + " recent exchange - the one just handed to the model, which has not read it yet."
        : "Nothing outside the kept tail to evict.";
    return Result.Failure<Rewrite>(new DomainError(PruneImpossibleCode, message));
  }

  /// <summary>The compressed kept list, whether it changed, and how many oversized results
  ///     the recency guard left alone.</summary>
  private readonly record struct TailCompression(List<Message> Kept, bool Compressed, int RecencySkipped);

  /// <summary>Compresses the kept tail's oversized tool results to deterministic relocation
  ///     markers, oldest-first, until the tail's estimated size fits the target budget. Only
  ///     the content is replaced - role, tool-call id, timestamp, and parts stay intact, so
  ///     <see cref="Conversation.Compact"/>'s pairing invariants hold by construction. The
  ///     kept list carries absolute indexes so the marker can find the paired tool call in the
  ///     ORIGINAL list.
  ///     <para>A result in the most recent exchange group is never compressed: the model has
  ///     not read it yet, so replacing it with a relocation marker would take away the answer
  ///     to the call it just made.</para></summary>
  private static TailCompression CompressTail(IReadOnlyList<Message> messages,
      ContextEvictionPlan plan, int contextWindow, double targetPercent)
  {
    long budgetChars = (long)contextWindow * ContextEvictionPolicy.CharsPerTokenEstimate;
    long targetChars = (long)(budgetChars * targetPercent / 100);
    long thresholdChars = (long)(budgetChars * TailCompressionThresholdFraction);

    List<(int Index, Message Message)> kept = [.. messages.Select((m, i) => (i, m))
        .Where(x => x.i < plan.ProtectedCount || x.i >= plan.ProtectedCount + plan.EvictCount)];
    long keptSize = ContextEvictionPolicy.SizeOf(kept.Select(x => x.Message));
    int lastGroupStart = ContextEvictionPolicy.LastGroupStart(messages);
    int recencySkipped = 0;
    bool compressed = false;
    for (int k = 0; k < kept.Count && keptSize > targetChars; k++)
    {
      if (kept[k].Message.Role is not Role.Tool || kept[k].Message.Content.Length <= thresholdChars)
      {
        continue;
      }

      if (kept[k].Index >= lastGroupStart)
      {
        recencySkipped++;
        continue;
      }

      string marker = ToolResultMarker.For(messages, kept[k].Index);
      keptSize -= kept[k].Message.Content.Length - marker.Length;
      kept[k] = (kept[k].Index, kept[k].Message with { Content = marker });
      compressed = true;
    }

    return new TailCompression([.. kept.Select(x => x.Message)], compressed, recencySkipped);
  }
}
