using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain.Verification;

namespace eThangAgent.ToolDomain;

/// <summary>The scientific loop's record surface: hypotheses, predictions, verdicts,
///     observations, conclusions, and skips appended to one plan's ledger
///     (<c>sci.&lt;slug&gt;/ledger</c>), plus a listing that reports the open-prediction
///     count the finish gate reads. Enforcement sits on the two transitions that
///     matter: a prediction must name a falsifying check, and a confirmed or refuted
///     verdict must name its evidence. Everything else is bookkeeping.
///     <para>A REFUTED VERDICT ALSO WRITES A WORKSPACE-VISIBLE REFUTATION (issue #315 D8).
///     The ledger is CHAIN scope, so a finding that cost a whole session to establish died
///     with the chain that found it, and the next chain re-derived it at full price. A
///     falsification is a fact about the world rather than about one chain's work, so it is
///     written to the workspace's <c>refutations/</c> namespace in the SAME call that records
///     the verdict - not offered, not asked about: a session judging its own finding 'broadly
///     useful' is guessing about an audience it cannot see, and reliable beats curated.
///     Conclusions stay where they were: a chain's ledger.</para>
///     <para>THE LEDGER WRITE COMES FIRST AND THE REFUTATION SECOND, deliberately. A refutation
///     written before the verdict would be a claim the ledger does not back - a reader who
///     searched for it would find a record whose evidence lives in a ledger that never judged
///     it. If the second write fails the verdict still stands (it is the record of the
///     experiment) and the failure is REPORTED in the annotation line, never swallowed: a
///     silent drop would leave a session believing a shared finding exists.</para>
///     <para>A CONFIRMED OR REFUTED VERDICT MUST NAME A CHECK THIS SESSION RAN. The prediction
///     already carries the command that would refute it (<c>falsifiedBy</c>), and the session
///     already keeps a ledger of every command it ran, so the verdict is tied to that record:
///     the falsifying check must match a run in this session, any exit code. A refutation is
///     often a command that failed, so the rule is "it ran", never "it exited 0". An
///     inconclusive verdict carries no such requirement, and a check that ran in another
///     session does not count - the run ledger is per session.</para></summary>
public sealed class ExperimentTool(IExperimentLedgerStore store, IRefutationStore refutations,
    IRefutationStampSource stamps, IVerificationLedger verification,
    ISessionExperimentSlugs touched) : ITool
{
  private readonly IExperimentLedgerStore _store = store ?? throw new ArgumentNullException(nameof(store));
  private readonly IRefutationStore _refutations = refutations ?? throw new ArgumentNullException(nameof(refutations));
  private readonly IRefutationStampSource _stamps = stamps ?? throw new ArgumentNullException(nameof(stamps));
  private readonly IVerificationLedger _verification = verification ?? throw new ArgumentNullException(nameof(verification));
  private readonly ISessionExperimentSlugs _touched = touched ?? throw new ArgumentNullException(nameof(touched));

  public ToolDefinition Definition { get; } = new(
      "experiment",
      "Record the scientific loop's hypotheses, predictions, verdicts, observations, conclusions, " +
      "and skips in the plan's append-only ledger sci.<slug>/ledger. timeoutSeconds, action, and " +
      "slug are mandatory; slug is the plan slug (no '/' and no whitespace). action is exactly " +
      "record-hypothesis, record-prediction, record-verdict, record-observation, " +
      "record-conclusion, record-skip, list, or summary (case-sensitive). record-hypothesis requires text; " +
      "id is optional and must be a free positive integer (otherwise the next free id is " +
      "assigned). record-prediction requires text, falsifiedBy (the exact command whose output " +
      "would refute the prediction), and id naming an existing hypothesis. record-verdict " +
      "requires id naming an existing prediction, verdict exactly confirmed, refuted, or " +
      "inconclusive, and evidence (required and non-empty for confirmed and refuted, optional " +
      "for inconclusive); a prediction takes exactly one verdict. For confirmed and refuted, the " +
      "prediction's falsifying check must have been run in this session: the session's command " +
      "ledger must hold a run whose command line matches falsifiedBy (any exit code), otherwise " +
      "the verdict is refused with FalsifyingCheckNotRun. record-observation, " +
      "record-conclusion, and record-skip require text. record-skip takes an optional id naming " +
      "an existing prediction (the skip closes it); without id the skip is a bare operator " +
      "escape that closes nothing. list requires only slug and prints " +
      "'[experiment] sci.<slug>/ledger: <N> record(s), <M> open prediction(s)' followed by at " +
      "most 50 ledger records verbatim - past 50 a marker names the dropped count; the header " +
      "counts are ALWAYS complete - or '[experiment] sci.<slug>/ledger: empty' when the ledger " +
      "is empty. summary requires only slug and prints the header line alone - the cheap " +
      "finish-gate check. <M> counts predictions carrying neither a verdict nor a skip. Every recording " +
      "action prints one annotation line: '[experiment] <kind> <id> recorded in " +
      "sci.<slug>/ledger'. Unknown ids fail with HypothesisNotFound or PredictionNotFound; a " +
      "second verdict on one prediction fails with PredictionAlreadyJudged; a confirmed or " +
      "refuted verdict whose falsifying check has not been run in this session fails with " +
      "FalsifyingCheckNotRun. Errors begin with `Error [Code]:`.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
          new ToolParameter("action", ToolParameterType.Text,
              "Exactly " + ExperimentInput.ActionVocabulary + " (case-sensitive)."),
          new ToolParameter("slug", ToolParameterType.Text,
              "Always: the plan slug; the ledger key is sci.<slug>/ledger (no '/' and no whitespace)."),
          new ToolParameter("id", ToolParameterType.WholeNumber,
              "record-hypothesis: optional free hypothesis id. record-prediction: the hypothesis " +
              "id it tests. record-verdict: the prediction id it judges. record-skip: optional " +
              "prediction id it closes."),
          new ToolParameter("text", ToolParameterType.Text,
              "record-hypothesis, record-prediction, record-observation, record-conclusion, " +
              "record-skip: the record's text (single line)."),
          new ToolParameter("falsifiedBy", ToolParameterType.Text,
              "record-prediction only: the exact command whose output would refute the prediction. " +
              "A confirmed or refuted verdict requires this command to have been run in this session."),
          new ToolParameter("evidence", ToolParameterType.Text,
              "record-verdict only: the concrete evidence (command + observed output); required " +
              "for confirmed and refuted, optional for inconclusive."),
          new ToolParameter("verdict", ToolParameterType.Text,
              "record-verdict only: exactly confirmed, refuted, or inconclusive (case-sensitive)."),
      ],
      [ToolTimeout.ParameterName, "action"],
      Keywords: ["ledger", "scientific method", "hypothesis", "prediction", "verdict", "observation", "conclusion", "evidence"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<ExperimentInput> parsed = ExperimentInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout, token =>
        RunAsync(parsed.Value, token), ct);
  }

  private async Task<ToolResult> RunAsync(ExperimentInput input, CancellationToken ct)
  {
    string key = ExperimentLedger.KeyFor(input.Slug);
    LoadedLedger loaded = await LoadAsync(key, ct).ConfigureAwait(false);
    if (loaded.Error is not null)
    {
      return loaded.Error;
    }

    IReadOnlyList<ExperimentRecord> records = loaded.Records;

    return input.Action is ExperimentAction.List or ExperimentAction.Summary
        ? ReadAsync(input, key, records)
        : await RecordAsync(input, key, records, ct).ConfigureAwait(false);

  }


  /// <summary>The read actions' router: list echoes the ledger (capped), summary
  ///     prints the header alone (issue #144).</summary>
  private static ToolResult ReadAsync(ExperimentInput input, string key,
      IReadOnlyList<ExperimentRecord> records)
  {
    return input.Action is ExperimentAction.Summary
        ? Summarize(key, records)
        : List(key, records);
  }


  private async Task<LoadedLedger> LoadAsync(string key, CancellationToken ct)
  {
    Result<string> read = await _store.ReadAsync(key, ct).ConfigureAwait(false);
    return read.IsSuccess
      ? new LoadedLedger(ExperimentLedger.Parse(read.Value), null)
      : FailedLoad(read.Error);
  }


  private readonly record struct LoadedLedger(IReadOnlyList<ExperimentRecord> Records, ToolResult? Error);

  private static LoadedLedger FailedLoad(DomainError error) =>
      error.Code == "KeyNotFound"
        ? new LoadedLedger([], null)
        : new LoadedLedger([], Err(error));



  private async Task<ToolResult> RecordAsync(ExperimentInput input, string key,
      IReadOnlyList<ExperimentRecord> records, CancellationToken ct)
  {
    Result<RecordedLine> line = BuildLine(input, records);
    if (!line.IsSuccess)
    {
      return Err(line.Error);
    }

    ToolResult appended = await AppendAsync(key, line.Value, ct).ConfigureAwait(false);
    if (!appended.IsError)
    {
      _touched.Touch(input.Slug);
    }

    return appended.IsError || !IsRefutation(input, line.Value)
      ? appended
      : await ShareRefutationAsync(input, records, appended, ct).ConfigureAwait(false);
  }

  /// <summary>True when this call recorded a REFUTED verdict, which is the one record that also
  ///     leaves the chain's ledger (issue #315 D1).</summary>
  private static bool IsRefutation(ExperimentInput input, RecordedLine line) =>
      line.Kind == ExperimentRecordKind.Verdict && input.Verdict == ExperimentVerdict.Refuted;

  /// <summary>Writes the workspace-visible refutation for a verdict the ledger just accepted
  ///     (issue #315).
  ///     <para>THE PREDICTION'S OWN TEXT CARRIES ITS FALSIFYING COMMAND, so the shared record
  ///     shows a reader both what was claimed and what would have disproved it - the two halves
  ///     D6's guard demands, without asking the session to retype either. The evidence is the
  ///     verdict's, verbatim.</para>
  ///     <para>A FAILED SHARE DOES NOT UNDO THE VERDICT, and it is not silent. The verdict is
  ///     the record of the experiment and stands whatever happens next; but a session that
  ///     believed a finding was shared when it was not would rely on a record that does not
  ///     exist, so the annotation line names the failure and the key it tried.</para></summary>
  private async Task<ToolResult> ShareRefutationAsync(ExperimentInput input,
      IReadOnlyList<ExperimentRecord> records, ToolResult appended, CancellationToken ct)
  {
    int predictionId = input.Id!.Value;
    ExperimentRecord? prediction = records.FirstOrDefault(
        r => r.Kind == ExperimentRecordKind.Prediction && r.Id == predictionId);
    if (prediction is null)
    {
      // Unreachable: VerdictLine refuses a verdict whose prediction is absent. Stated rather
      // than assumed, because a null dereference here would lose a verdict already written.
      return appended;
    }

    string key = RefutationRecord.KeyFor(input.Slug, predictionId);
    string value = RefutationRecord.Render(input.Slug, predictionId,
        HypothesisFor(records, prediction.Reference), prediction.Text,
        input.Evidence ?? string.Empty, await _stamps.DescribeAsync(ct).ConfigureAwait(false));
    Result<int> written = await _refutations.WriteAsync(key, value, ct).ConfigureAwait(false);
    return written.IsSuccess
      ? new ToolResult($"{appended.Content}\n[experiment] refutation shared at {key}", false)
      : new ToolResult(
          $"{appended.Content}\n[experiment] refutation NOT shared: {key} could not be written "
          + $"({written.Error.Code}: {written.Error.Message}). The verdict stands; the finding "
          + "is not visible to other chains.", true);
  }

  /// <summary>The hypothesis a refuted prediction tested, or null when the ledger no longer
  ///     holds it. Null is a real answer - a ledger is append-only but a refutation can outlive
  ///     a rewrite - and the renderer states the absence rather than omitting the clause.</summary>
  private static string? HypothesisFor(IReadOnlyList<ExperimentRecord> records, int? hypothesisId) =>
      hypothesisId is { } id
        ? records.FirstOrDefault(
            r => r.Kind == ExperimentRecordKind.Hypothesis && r.Id == id)?.Text
        : null;

  /// <summary>Appends the rendered line and reports the assigned id. CAS with a null
  ///     expectedVersion: the store re-reads the row and CASes on that fresh read, so a
  ///     lost update is impossible. A version memo would manufacture spurious
  ///     VersionConflict — the ledger is multi-writer (children append too).</summary>
  private async Task<ToolResult> AppendAsync(string key, RecordedLine line, CancellationToken ct)
  {
    Result<int> appended = await _store.AppendAsync(key, line.Line, null, ct).ConfigureAwait(false);
    return appended.IsSuccess
      ? new ToolResult(
          $"[experiment] {ExperimentLedger.KindWord(line.Kind)} {line.Id} recorded in {key}", false)
      : Err(appended.Error);
  }

  /// <summary>One rendered ledger line plus the kind and id the annotation line reports,
  ///     so the id is computed exactly once.</summary>
  private readonly record struct RecordedLine(ExperimentRecordKind Kind, int Id, string Line)
  {
    public static RecordedLine Of(ExperimentRecordKind kind, int id, string line) => new(kind, id, line);
  }

  /// <summary>Validates the call against the loaded records and renders the exact ledger
  ///     line. A failure here means nothing is appended.</summary>
  private Result<RecordedLine> BuildLine(ExperimentInput input, IReadOnlyList<ExperimentRecord> records)
  {
    return input.Action switch
    {
      ExperimentAction.RecordHypothesis => HypothesisLine(input, records),
      ExperimentAction.RecordPrediction => PredictionLine(input, records),
      ExperimentAction.RecordVerdict => VerdictLine(input, records),
      ExperimentAction.RecordObservation => SimpleLine(input, records, ExperimentRecordKind.Observation),
      ExperimentAction.RecordConclusion => SimpleLine(input, records, ExperimentRecordKind.Conclusion),
      ExperimentAction.RecordSkip => SkipLine(input, records),
      // List never reaches the append path (RunAsync branches on it first); the switch
      // stays exhaustive, so the impossible case throws rather than recording nothing.
      ExperimentAction.List
      or ExperimentAction.Summary
        => throw new InvalidOperationException(
            "'list' and 'summary' record nothing; RunAsync branches on them before building a line."),
      _ => throw new InvalidOperationException("Only recording actions build a ledger line."),
    };
  }

  private static Result<RecordedLine> HypothesisLine(ExperimentInput input, IReadOnlyList<ExperimentRecord> records)
  {
    if (input.Id is { } supplied)
    {
      return ExperimentLedger.Contains(records, ExperimentRecordKind.Hypothesis, supplied)
        ? Failure($"Hypothesis id {supplied} is already used in this ledger. Omit 'id' to take " +
            "the next free hypothesis id.")
        : Result.Success(RecordedLine.Of(ExperimentRecordKind.Hypothesis, supplied,
            $"hypothesis {supplied}: {input.Text}"));
    }

    int id = ExperimentLedger.NextId(records, ExperimentRecordKind.Hypothesis);
    return Result.Success(RecordedLine.Of(ExperimentRecordKind.Hypothesis, id,
        $"hypothesis {id}: {input.Text}"));
  }

  private static Result<RecordedLine> PredictionLine(ExperimentInput input, IReadOnlyList<ExperimentRecord> records)
  {
    int hypothesisId = input.Id!.Value;
    if (!ExperimentLedger.Contains(records, ExperimentRecordKind.Hypothesis, hypothesisId))
    {
      return Result.Failure<RecordedLine>(new DomainError("HypothesisNotFound",
          $"No hypothesis with id {hypothesisId} in this ledger. A prediction must name an " +
          "existing hypothesis id; use action list to see the current ids."));
    }

    int id = ExperimentLedger.NextId(records, ExperimentRecordKind.Prediction);
    return Result.Success(RecordedLine.Of(ExperimentRecordKind.Prediction, id,
        $"prediction {id} (hypothesis {hypothesisId}): {input.Text}" +
        $"{ExperimentLedger.FalsifiedByMarker}{input.FalsifiedBy}"));
  }

  private Result<RecordedLine> VerdictLine(ExperimentInput input, IReadOnlyList<ExperimentRecord> records)
  {
    int predictionId = input.Id!.Value;
    ExperimentRecord? prediction = records.FirstOrDefault(
        r => r.Kind == ExperimentRecordKind.Prediction && r.Id == predictionId);
    if (prediction is null)
    {
      return Result.Failure<RecordedLine>(new DomainError("PredictionNotFound",
          $"No prediction with id {predictionId} in this ledger. A verdict must name an " +
          "existing prediction id; use action list to see the current ids."));
    }

    bool judged = records.Any(r => r.Kind == ExperimentRecordKind.Verdict && r.Reference == predictionId);
    if (judged)
    {
      return Result.Failure<RecordedLine>(new DomainError("PredictionAlreadyJudged",
          $"Prediction {predictionId} already carries a verdict. One verdict per prediction: " +
          "record further observations, or a conclusion, instead."));
    }

    if (input.Verdict is ExperimentVerdict.Confirmed or ExperimentVerdict.Refuted
        && CheckFalsifyingRun(prediction, predictionId) is { } refusal)
    {
      return refusal;
    }

    int id = ExperimentLedger.NextId(records, ExperimentRecordKind.Verdict);
    string word = VerdictWord(input.Verdict!.Value);
    string text = input.Evidence is { } evidence
      ? $"verdict {id} (prediction {predictionId}): {word}{ExperimentLedger.EvidenceMarker}{evidence}"
      : $"verdict {id} (prediction {predictionId}): {word}";
    return Result.Success(RecordedLine.Of(ExperimentRecordKind.Verdict, id, text));
  }

  /// <summary>The falsifying-check refusal for a confirmed or refuted verdict, or null when the
  ///     prediction's check was run in this session. The rule is "the command ran", any exit
  ///     code: a refutation is often a command that failed.</summary>
  private Result<RecordedLine>? CheckFalsifyingRun(ExperimentRecord prediction, int predictionId)
  {
    string? check = ExperimentLedger.FalsifyingCheckOf(prediction);
    IReadOnlyList<ShellExecutionRecord> runs = _verification.Snapshot();
    return check is null
      ? NoFalsifyingCheck(predictionId)
      : RefusalOrNull(check, predictionId, runs);
  }

  private static Result<RecordedLine>? RefusalOrNull(string check, int predictionId,
      IReadOnlyList<ShellExecutionRecord> runs) =>
      FalsifyingCheck.WasRun(check, runs) ? null : FalsifyingCheckNotRun(check, predictionId, runs);

  private static Result<RecordedLine> NoFalsifyingCheck(int predictionId) =>
      Result.Failure<RecordedLine>(new DomainError("FalsifyingCheckNotRun",
          $"Prediction {predictionId} carries no falsifying check in this ledger, so a verdict " +
          "cannot be tied to a run. Record a new prediction naming the command that would " +
          "refute it, or record an inconclusive verdict."));

  private static Result<RecordedLine> FalsifyingCheckNotRun(string check, int predictionId,
      IReadOnlyList<ShellExecutionRecord> runs) =>
      Result.Failure<RecordedLine>(new DomainError("FalsifyingCheckNotRun",
          $"Prediction {predictionId}'s falsifying check \"{check}\" has not been run in " +
          $"this session. {FalsifyingCheck.Describe(runs)} Run the check, then record the " +
          "verdict."));

  private static Result<RecordedLine> SimpleLine(ExperimentInput input, IReadOnlyList<ExperimentRecord> records,
      ExperimentRecordKind kind)
  {
    int id = ExperimentLedger.NextId(records, kind);
    return Result.Success(RecordedLine.Of(kind, id,
        $"{ExperimentLedger.KindWord(kind)} {id}: {input.Text}"));
  }

  private static Result<RecordedLine> SkipLine(ExperimentInput input, IReadOnlyList<ExperimentRecord> records)
  {
    int id = ExperimentLedger.NextId(records, ExperimentRecordKind.Skip);
    if (input.Id is not { } predictionId)
    {
      // A bare skip is the operator escape valve: it records the bypass and closes nothing.
      return Result.Success(RecordedLine.Of(ExperimentRecordKind.Skip, id, $"skip {id}: {input.Text}"));
    }

    return ExperimentLedger.Contains(records, ExperimentRecordKind.Prediction, predictionId)
      ? Result.Success(RecordedLine.Of(ExperimentRecordKind.Skip, id,
          $"skip {id} (prediction {predictionId}): {input.Text}"))
      : Result.Failure<RecordedLine>(new DomainError("PredictionNotFound",
          $"No prediction with id {predictionId} in this ledger. A skip closes an existing " +
          "prediction id; omit 'id' to record a bare operator skip."));
  }

  /// <summary>The list cap (issue #144): a ledger is arbitrary-length - one real ledger
  ///     in this workspace is 51 KB - so the echo stops at <see cref="ListCap"/> records
  ///     and a marker names the dropped count and the cheaper surface (summary). The
  ///     HEADER is never truncated: its counts come from the whole record set, and the
  ///     finish gate reads exactly them.</summary>
  internal const int ListCap = 50;

  private static ToolResult List(string key, IReadOnlyList<ExperimentRecord> records)
  {
    if (records.Count == 0)
    {
      return new ToolResult($"[experiment] {key}: empty", false);
    }

    int open = ExperimentLedger.OpenPredictions(records);
    List<string> lines =
    [
        with(Math.Min(records.Count, ListCap) + 2),
        $"[experiment] {key}: {records.Count} record(s), {open} open prediction(s)",
        .. records.Take(ListCap).Select(r => r.Raw),
    ];
    int dropped = records.Count - ListCap;
    if (dropped > 0)
    {
      lines.Add($"[experiment] ... {dropped} more record(s) not shown; "
          + "the header counts are complete - use action 'summary' for the counts alone, "
          + "or read the ledger directly for the full history.");
    }

    return new ToolResult(string.Join("\n", lines), false);
  }

  /// <summary>The summary surface (issue #144 B2): the header the finish gate reads,
  ///     with no record bodies - the cheap answer to "is the gate satisfied?".</summary>
  private static ToolResult Summarize(string key, IReadOnlyList<ExperimentRecord> records)
  {
    if (records.Count == 0)
    {
      return new ToolResult($"[experiment] {key}: empty", false);
    }

    int open = ExperimentLedger.OpenPredictions(records);
    return new ToolResult($"[experiment] {key}: {records.Count} record(s), {open} open prediction(s)", false);
  }

  /// <summary>The InvalidParameterValue failure for a call this action cannot record.</summary>
  private static Result<RecordedLine> Failure(string message) =>
      Result.Failure<RecordedLine>(new DomainError(ToolErrorCodes.InvalidParameterValue, message));

  private static string VerdictWord(ExperimentVerdict verdict) => verdict switch
  {
    ExperimentVerdict.Confirmed => "confirmed",
    ExperimentVerdict.Refuted => "refuted",
    ExperimentVerdict.Inconclusive => "inconclusive",
    // Unnamed enum values cannot occur.
    _ => throw new InvalidOperationException("Unknown experiment verdict."),
  };

  private static ToolResult Err(DomainError error) => new($"Error [{error.Code}]: {error.Message}", true);
}
