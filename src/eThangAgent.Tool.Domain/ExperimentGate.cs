using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>The experiment gate: reports the open predictions in the ledgers THIS session wrote
///     to, so a completion claim or a commit that leaves a prediction unjudged carries a visible
///     note. Advisory by contract, like the verification gate: the turn continues and the commit
///     proceeds; the note names what is open.
///     <para>THE GATE READS THE SESSION'S OWN LEDGERS ONLY. A ledger this session never wrote to
///     belongs to some other workflow's work, and nagging about it on every turn would train the
///     model to ignore the note. The session's touched set is the scope, and a resumed session
///     starts empty.</para>
///     <para>A LEDGER READ THAT FAILS CONTRIBUTES NOTHING: the gate is advisory, so a store fault
///     stands it down rather than breaking the turn or the commit.</para></summary>
public sealed class ExperimentGate(IExperimentLedgerStore store, ISessionExperimentSlugs slugs)
{
  private readonly IExperimentLedgerStore _store = store ?? throw new ArgumentNullException(nameof(store));
  private readonly ISessionExperimentSlugs _slugs = slugs ?? throw new ArgumentNullException(nameof(slugs));

  /// <summary>The turn gate's nudge: null when the session has no open prediction; otherwise an
  ///     ADVISORY note the handler appends as a System message (one per turn, never a loop). The
  ///     note is weighed when the model claims completion, never obeyed as a turn precondition.
  ///     </summary>
  /// <param name="ct">Cancellation.</param>
  public async Task<string?> NudgeLineAsync(CancellationToken ct = default)
  {
    IReadOnlyList<OpenLedger> open = await OpenLedgersAsync(ct).ConfigureAwait(false);
    return open.Count == 0
        ? null
        : "[experiment gate] This session left " + Describe(open) + ". Each names a check that " +
          "would refute it and none carries a verdict. Note for your completion claim: close them " +
          "with record-verdict, or record-skip if deliberately dropped. This is a note, not a stop " +
          "instruction; keep working.";
  }

  /// <summary>The commit gate's warning: null when the session has no open prediction; otherwise
  ///     a line the commit tool appends to its output. The commit still proceeds.</summary>
  /// <param name="ct">Cancellation.</param>
  public async Task<string?> WarningLineAsync(CancellationToken ct = default)
  {
    IReadOnlyList<OpenLedger> open = await OpenLedgersAsync(ct).ConfigureAwait(false);
    return open.Count == 0
        ? null
        : "[warning] experiment gate: " + Describe(open) + ". The commit proceeds; close them " +
          "with record-verdict or record-skip before claiming completion.";
  }

  /// <summary>The ledgers this session touched that still carry an open prediction, in
  ///     first-touched order.</summary>
  private async Task<IReadOnlyList<OpenLedger>> OpenLedgersAsync(CancellationToken ct)
  {
    List<OpenLedger> open = [];
    foreach (string slug in _slugs.Slugs())
    {
      string key = ExperimentLedger.KeyFor(slug);
      Result<string> read = await _store.ReadAsync(key, ct).ConfigureAwait(false);
      if (!read.IsSuccess)
      {
        continue;
      }

      IReadOnlyList<ExperimentRecord> openPredictions =
          ExperimentLedger.OpenPredictionRecords(ExperimentLedger.Parse(read.Value));
      if (openPredictions.Count > 0)
      {
        open.Add(new OpenLedger(key, openPredictions));
      }
    }

    return open;
  }

  private static string Describe(IReadOnlyList<OpenLedger> open) =>
      string.Join("; ", open.Select(ledger =>
          $"{ledger.Predictions.Count} open prediction(s) in {ledger.Key}: "
          + string.Join("; ", ledger.Predictions.Select(p => $"prediction {p.Id}: {p.Text}"))));

  /// <summary>One touched ledger still carrying open predictions.</summary>
  private sealed record OpenLedger(string Key, IReadOnlyList<ExperimentRecord> Predictions);
}
