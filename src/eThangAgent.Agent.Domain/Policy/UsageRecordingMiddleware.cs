using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using Microsoft.Extensions.AI;

namespace eThangAgent.AgentDomain;

/// <summary>The usage phase of an iteration: records the token accounting and cost of every
///     completed model call BEFORE the next iteration runs, so a turn interrupted on its third
///     call has already recorded the first two.
///     <para>ITS OWN CALL COUNT IS THE ITERATION NUMBER. The runtime invokes this pipeline exactly
///     once per model call inside a tool loop, so the nth call this phase observes is the nth
///     iteration of the turn, counted from zero - the same number the loop used to stamp.</para>
///     <para>IT OBSERVES, IT NEVER GATES: the response is returned to the caller unchanged whether
///     or not a row was written, and a persistence fault is swallowed - telemetry is best-effort
///     and must never fail the turn it measures. An exception from the inner client is not caught
///     at all, so a failed call records nothing and its failure reaches the caller unchanged.</para>
///     <para>A RESPONSE CARRYING NO USAGE REPORT RECORDS NOTHING: an absent report is a different
///     fact from a zero one, and a fabricated zero would enter every rollup it touched. A context
///     with no event log, or a session id that names no agent, likewise records nothing.</para>
///     <para>PRICE IS RESOLVED AT WRITE TIME because the catalog keeps no price history: a call not
///     priced when it happens is unpriced forever. A null price source stamps nulls, so the row
///     contributes tokens and its cost reads as null rather than being fabricated.</para></summary>
public sealed class UsageRecordingMiddleware(IChatClient innerClient, PolicyContext context)
    : DelegatingChatClient(innerClient)
{
  private readonly PolicyContext _context = context ?? throw new ArgumentNullException(nameof(context));
  private int _iteration = -1;

  /// <summary>Records the call's usage, then returns the response untouched.</summary>
  public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
      ChatOptions? options = null, CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    ChatResponse response = await base
        .GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
    await RecordAsync(response, NextIteration(), cancellationToken).ConfigureAwait(false);
    return response;
  }

  /// <summary>Forwards every update as it arrives, then records the usage the stream reported. The
  ///     stream is not buffered, so a consumer sees a delta when the provider produced it.</summary>
  public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
      IEnumerable<ChatMessage> messages, ChatOptions? options = null,
      CancellationToken cancellationToken = default)
  {
    ArgumentNullException.ThrowIfNull(messages);
    return Forward(messages, options, cancellationToken);
  }

  /// <summary>The inner stream, forwarded as it arrives, with the usage it reported recorded once it
  ///     has finished.</summary>
  private async IAsyncEnumerable<ChatResponseUpdate> Forward(IEnumerable<ChatMessage> messages,
      ChatOptions? options, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
  {
    List<UsageDetails> reported = [];
    await foreach (ChatResponseUpdate update in base
        .GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
    {
      reported.AddRange(update.Contents.OfType<UsageContent>().Select(content => content.Details));
      yield return update;
    }

    int iteration = NextIteration();
    await RecordAsync(StreamedUsage(reported), iteration, cancellationToken).ConfigureAwait(false);
  }

  /// <summary>The 0-based index of the call being observed, incremented once per completed call.</summary>
  private int NextIteration() => Interlocked.Increment(ref _iteration);

  /// <summary>The response shape the recording path reads, carrying the counts the stream reported.
  ///     A provider may report a partial count per chunk, so every usage content in the stream is
  ///     summed. Null usage when the stream reported none.</summary>
  private static ChatResponse StreamedUsage(List<UsageDetails> reported)
  {
    if (reported.Count == 0)
    {
      return new ChatResponse();
    }

    UsageDetails total = new();
    foreach (UsageDetails details in reported)
    {
      total.Add(details);
    }

    return new ChatResponse { Usage = total };
  }

  /// <summary>Persists one row for the call and reports it, or does nothing when the call cannot
  ///     be recorded. Nothing here throws.</summary>
  private async Task RecordAsync(ChatResponse response, int iteration, CancellationToken cancellationToken)
  {
    ArgumentNullException.ThrowIfNull(response);
    if (_context.Log is not { } log
        || response.Usage is not { } usage
        || !Guid.TryParse(_context.SessionId, out Guid agentId))
    {
      return;
    }

    try
    {
      Result<AgentUsageRecorded> record = await BuildAsync(response, usage, new AgentId(agentId),
          iteration, cancellationToken).ConfigureAwait(false);
      if (!record.IsSuccess)
      {
        return;
      }

      _ = await log.AppendEventAsync(record.Value, CancellationToken.None).ConfigureAwait(false);
      _context.Callbacks?.OnUsageRecorded?.Invoke(record.Value.ToUsageRow());
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
      // Swallowed deliberately: telemetry is best-effort, and a row that cannot be written must
      // never fail the turn it measures.
    }
  }

  /// <summary>The row to persist for one call: the provider-scored counts, the prices resolved now,
  ///     and the attribution the usage ledger groups by. The pricing basis is the model the response
  ///     named as having served it, and the requested model only as the stated fallback.</summary>
  private async Task<Result<AgentUsageRecorded>> BuildAsync(ChatResponse response, UsageDetails usage,
      AgentId agentId, int iteration, CancellationToken cancellationToken)
  {
    TokenUsage counts = new(
        (int)(usage.InputTokenCount ?? 0),
        (int)(usage.OutputTokenCount ?? 0),
        usage.CachedInputTokenCount is { } cached ? (int)cached : null,
        ReasoningTokens: usage.ReasoningTokenCount is { } reasoning ? (int)reasoning : null);
    UsageAttribution attribution = new(UsageCallClass.MainLoop, _context.WorkspaceId,
        _context.PricingProvider,
        await PricesAsync(response, counts, cancellationToken).ConfigureAwait(false),
        _context.ModelId, response.ModelId);
    return AgentUsageRecorded.Create(agentId, _context.Clock(), _context.TurnId, iteration,
        counts, attribution);
  }

  /// <summary>The three prices to stamp: the catalog's current prices for the serving model, or
  ///     <see cref="UsagePrices.Unknown"/> when no price source is wired or the catalog cannot
  ///     answer. Never a guess, never a zero.</summary>
  private async Task<UsagePrices> PricesAsync(ChatResponse response, TokenUsage usage,
      CancellationToken cancellationToken) =>
      _context.Prices is not { } prices || (response.ModelId ?? _context.ModelId) is not { } modelId
          ? UsagePrices.Unknown
          : await prices.PricesForAsync(modelId, usage.InputTokens, _context.PricingProvider,
              cancellationToken).ConfigureAwait(false);
}
