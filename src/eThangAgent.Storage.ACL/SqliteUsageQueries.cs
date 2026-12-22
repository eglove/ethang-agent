using System.Globalization;
using System.Text.Json;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace eThangAgent.Storage.ACL;

/// <summary>The usage ledger's read model (issue #24) over the append-only
///     <c>agent_events</c> rows the loop already writes — no new table, no migration.
///     <para>SESSION ATTRIBUTION IS THE SESSION'S OWN ROWS (issue #334). It used to be a
///     recursive walk down <c>agents.parent_id</c>, which existed so a child's spend counted
///     toward the session that caused it. There are no children: an agent is a session, and a
///     session stamps its OWN id on every usage row it writes, so its spend is exactly the rows
///     carrying its id. Cross-session attribution now belongs to the CHAIN, which owns a step's
///     session (<c>chain_steps.session_id</c>) and is priced by <c>SqliteChainSessionCostSource</c>.
///     </para>
///     <para>THE ONE ROLLUP IS THE BACKGROUND AGENT'S: a session the model started on its own
///     initiative runs with no cell, and its spend counts toward the statusline of the agent
///     that started it. That link is <c>background_agents</c>, walked transitively, and it is
///     the only cross-session attribution a session summary performs.</para>
///     <para>THE CONSEQUENCE FOR HISTORY IS STATED RATHER THAN HIDDEN: rows written by a
///     pre-#334 child agent are attributed to that child's own id, so a historical root
///     session's summary no longer includes its old children's spend. The rows are still there
///     and still priced by the era baseline (<c>SqliteChainBaselineSource</c>), which reads the
///     columns V32 keeps for exactly that measurement.</para>
///     <para>Reads run on the READ-ONLY connection: a rollup can never mutate the ledger it
///     measures. A busy timeout is raised first, because the app writes while this reads
///     and an instant "database is locked" would surface as a status-bar error.</para>
///     <para>Payload parsing is TOLERANT BY DESIGN: a row written before the price, class,
///     model, or attribution members existed reads with them absent, and the legacy rule
///     (a null class is <c>main_loop</c>) is applied here — the one place a stored payload
///     becomes a <see cref="UsageRow"/>.</para></summary>
public sealed class SqliteUsageQueries(AppDatabase database) : IUsageQueries
{
  /// <summary>The persisted wire name of an ordinary loop call: what a row written before
  ///     the call class existed means. Kept as a literal here because the closed set is
  ///     owned by the Agent Domain, which this ACL's read path must not depend on.</summary>
  private const string MainLoopClass = "main_loop";

  private const string BusyTimeoutCommand = "PRAGMA busy_timeout = 2000;";
  private const string QueryFailedCode = "UsageQueryFailed";

  /// <summary>The most rows one performance read will scan (issue #295). A cap exists
  ///     because the ledger grows without bound and a projection that took a second to open a
  ///     picker would be worse than one resting on the newest rows; when it bites, the report
  ///     SAYS SO (<see cref="ProviderPerformanceReport.Truncated"/>) instead of presenting a
  ///     partial read as complete history.</summary>
  private const int PerformanceRowCap = 20000;

  /// <summary>One row per model in the WHOLE ledger: the tokens that model was billed for and
  ///     the cache hits and output tokens it produced. The grouping is the model alone, not the
  ///     model/provider pair, because the workspace shape describes a workload rather than a
  ///     provider.
  ///     <para>NO ROW CAP, DELIBERATELY: a newest-rows window is a different population, and its
  ///     median differs from the ledger's by whole percentage points. <c>json_type</c> guards the
  ///     extraction so a payload whose token members are not numbers is grouped as unmeasured
  ///     rather than failing the whole aggregate.</para>
  ///     <para>A row that names no model is excluded: it cannot be a model's measured shape.
  ///     </para></summary>
  private const string WorkspaceShapeSql =
      @"SELECT json_extract(payload_json, '$.ModelId') AS ""ModelId"",
               SUM(CAST(json_extract(payload_json, '$.InputTokens') AS INTEGER)) AS ""InputTokens"",
               SUM(COALESCE(CAST(json_extract(payload_json, '$.CachedInputTokens') AS INTEGER), 0)) AS ""CachedTokens"",
               SUM(COALESCE(CAST(json_extract(payload_json, '$.OutputTokens') AS INTEGER), 0)) AS ""OutputTokens""
         FROM agent_events
         WHERE type = 'usage'
           AND json_valid(payload_json)
           AND json_type(payload_json, '$.ModelId') = 'text'
           AND json_type(payload_json, '$.InputTokens') IN ('integer', 'real')
           AND json_extract(payload_json, '$.ModelId') <> ''
         GROUP BY ""ModelId""
         HAVING SUM(CAST(json_extract(payload_json, '$.InputTokens') AS INTEGER)) >= @floor;";

  /// <summary>The 90th percentile, as the reliability signal's percentile (issue #295).</summary>
  private const double SlowTailPercentile = 0.9;

  /// <summary>One workspace's usage rows: the stamped workspace when the row carries one, else
  ///     the workspace of the agent that wrote it. A legacy row with no stamped workspace still
  ///     belongs to the session that produced it, so it is attributed through the agent row
  ///     rather than dropped. <c>json_valid</c> guards the extraction: a corrupt payload is
  ///     skipped by the reader anyway, and it must not fail the whole query on its way there.
  ///     </summary>
  private const string WorkspaceUsageSql =
      @"SELECT e.payload_json AS ""PayloadJson""
        FROM agent_events e
        LEFT JOIN agents a ON a.id = e.agent_id
        WHERE e.type = 'usage'
          AND json_valid(e.payload_json)
          AND (json_extract(e.payload_json, '$.WorkspaceId') = @scope
               OR (json_extract(e.payload_json, '$.WorkspaceId') IS NULL AND a.workspace_id = @scope))
        ORDER BY e.id DESC
        LIMIT @cap;";

  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

  /// <summary>Guards the workspace-shape cache: one aggregate over the whole ledger is the
  ///     expensive read on this interface, and several sessions in one workspace may ask for it
  ///     at once.</summary>
  private readonly Lock _workspaceShapeGate = new();

  /// <summary>The cached workspace shape. Null is a cached ANSWER (the ledger holds no
  ///     qualifying model), so <see cref="_workspaceShapeCached"/> says whether it was read at
  ///     all rather than the value saying it.</summary>
  private CostShape? _workspaceShape;

  private bool _workspaceShapeCached;

  public async Task<Result<UsageSummary>> SessionSummaryAsync(string sessionId, CancellationToken ct = default)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateReadOnlyContext();
#pragma warning restore CA2007
      _ = await RaiseBusyTimeoutAsync(context, ct).ConfigureAwait(false);
      List<UsageRow> rows = await ReadRowsAsync(context, sessionId, ct).ConfigureAwait(false);
      return Result.Success(Rollup(rows));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<UsageSummary>(new DomainError(QueryFailedCode, ex.Message));
    }
  }

  /// <summary>Observed per-provider performance (issue #295): the median call duration, the
  ///     median first-token latency, the median output rate, and the token counts the cache-hit
  ///     rate derives from — per model/provider pair, with the sample count behind each figure.
  ///     <para>THE FALLBACK CHAIN IS SESSION, THEN WORKSPACE, THEN GLOBAL (D5), and the report
  ///     names the rung that ANSWERED. A session with no rows of its own consults its
  ///     workspace's history next, because a fresh session still benefits from what this
  ///     workspace already learned about a provider; answering from a wider scope silently
  ///     would present another session's history as this one's.</para>
  ///     <para>THE AGGREGATION IS C# OVER THE SAME ROWS THE SUMMARY READS, never a second SQL
  ///     implementation: the medians, the zero-output exclusion, and the hit rate are the Model
  ///     Domain's pure functions (<see cref="UsageStatistics"/>), so the number the picker shows
  ///     and the number the status bar shows cannot disagree — the same reason
  ///     <see cref="UsageCost"/> is one function.</para>
  ///     <para>Reads run on the READ-ONLY connection, like every other member here.</para></summary>
  public async Task<Result<ProviderPerformanceReport>> ProviderPerformanceAsync(
      ProviderPerformanceRequest request, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(request);
    if (request.SessionId is null && request.WorkspaceId is null)
    {
      return Result.Failure<ProviderPerformanceReport>(new DomainError(QueryFailedCode,
          "A performance query needs a session id, a workspace id, or both."));
    }

    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateReadOnlyContext();
#pragma warning restore CA2007
      _ = await RaiseBusyTimeoutAsync(context, ct).ConfigureAwait(false);
      foreach ((UsageScope scope, string? id) in ScopeChain(request))
      {
        List<UsageRow> rows = await ReadScopedRowsAsync(context, scope, id, ct).ConfigureAwait(false);
        if (rows.Count > 0)
        {
          return Result.Success(Aggregate(scope, rows, rows.Count >= PerformanceRowCap));
        }
      }

      // Nothing measured anywhere in the chain. That is an ANSWER, not a failure: a first-ever
      // session has no history, and a surface renders 'not measured' rather than an error.
      return Result.Success(ProviderPerformanceReport.Empty(UsageScope.Global));
    }
    catch (SqliteException ex)
    {
      return Result.Failure<ProviderPerformanceReport>(new DomainError(QueryFailedCode, ex.Message));
    }
  }

  /// <summary>The workspace rung of the usage-evidence chain: the MEDIAN shape across every
  ///     model in the whole ledger that was billed at least
  ///     <see cref="CheapestShapeSource.EvidenceFloorTokens"/> input tokens.
  ///     <para>ONE SQL AGGREGATE OVER THE WHOLE LEDGER, NOT A WALK DOWN THE ROW-CAPPED READ: the
  ///     cap exists so a picker opens quickly, and a median over the newest rows is a different
  ///     population from a median over the ledger — it reports a figure wrong by whole
  ///     percentage points while looking exactly as authoritative.</para>
  ///     <para>THE MEDIAN IS TAKEN ACROSS MODELS, each model contributing one hit rate and one
  ///     output/input ratio, so a model holding most of the tokens counts once. A token-weighted
  ///     average would describe that model rather than the workload.</para>
  ///     <para>THE RESULT IS CACHED: the aggregate costs hundreds of milliseconds on a large
  ///     ledger, and the shape it answers with changes only as new calls are recorded, so it is
  ///     read once and reused.</para>
  ///     <para>Null is an ANSWER — a ledger with no qualifying model has no workspace shape, and
  ///     the chain falls through to its documented defaults.</para></summary>
  public async Task<Result<CostShape?>> WorkspaceShapeAsync(CancellationToken ct = default)
  {
    lock (_workspaceShapeGate)
    {
      if (_workspaceShapeCached)
      {
        return Result.Success(_workspaceShape);
      }
    }

    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateReadOnlyContext();
#pragma warning restore CA2007
      _ = await RaiseBusyTimeoutAsync(context, ct).ConfigureAwait(false);
      CostShape? shape = await ReadWorkspaceShapeAsync(context, ct).ConfigureAwait(false);
      lock (_workspaceShapeGate)
      {
        _workspaceShape = shape;
        _workspaceShapeCached = true;
      }

      return Result.Success(shape);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<CostShape?>(new DomainError(QueryFailedCode, ex.Message));
    }
  }

  /// <summary>Runs the workspace aggregate and reduces it to the median model's shape.</summary>
  private static async Task<CostShape?> ReadWorkspaceShapeAsync(AppDbContext context,
      CancellationToken ct)
  {
    // THE AGGREGATE IS SQL AND STAYS SQL: it groups by a JSON member and sums extracted
    // members, which is not a shape EF can compose from the model. It runs through EF's
    // read-only connection so the parameters and the connection have one owner.
    List<WorkspaceShapeRow> rows = await context.Database
        .SqlQueryRaw<WorkspaceShapeRow>(WorkspaceShapeSql,
            new SqliteParameter("@floor", CheapestShapeSource.EvidenceFloorTokens))
        .ToListAsync(ct).ConfigureAwait(false);
    List<decimal> hitRates = [];
    List<decimal> ratios = [];
    foreach (WorkspaceShapeRow row in rows)
    {
      if (UsageStatistics.HitRate(row.CachedTokens, row.InputTokens) is { } hitRate)
      {
        hitRates.Add(hitRate);
        ratios.Add((decimal)row.OutputTokens / row.InputTokens);
      }
    }

    return UsageStatistics.MedianCost(hitRates) is { } medianHitRate
        && UsageStatistics.MedianCost(ratios) is { } medianRatio
            ? new CostShape(medianHitRate, medianRatio)
            : null;
  }

  /// <summary>The scopes to try, in precedence order, skipping any whose id is absent (D5).
  ///     The chain is fixed here rather than caller-supplied: two callers choosing different
  ///     chains could show the same figure attributed to different histories.</summary>
  private static IEnumerable<(UsageScope Scope, string? Id)> ScopeChain(ProviderPerformanceRequest request)
  {
    if (request.SessionId is { } sessionId)
    {
      yield return (UsageScope.Session, sessionId);
    }

    if (request.WorkspaceId is { } workspaceId)
    {
      yield return (UsageScope.Workspace, workspaceId);
    }

    yield return (UsageScope.Global, null);
  }

  /// <summary>Reads the rows for one rung of the chain, newest first and capped.</summary>
  private static async Task<List<UsageRow>> ReadScopedRowsAsync(AppDbContext context,
      UsageScope scope, string? id, CancellationToken ct)
  {
    List<string> payloads = scope switch
    {
      UsageScope.Session => await context.AgentEvents
          .AsNoTracking()
          .Where(row => row.Type == "usage" && row.AgentId == id)
          .OrderByDescending(row => row.Id)
          .Take(PerformanceRowCap)
          .Select(row => row.PayloadJson)
          .ToListAsync(ct).ConfigureAwait(false),
      // THE WORKSPACE RUNG IS SQL AND STAYS SQL: it attributes a row by a JSON member and falls
      // back to the writing agent's workspace, which is not a shape EF can compose from the model.
      UsageScope.Workspace => await context.Database
          .SqlQueryRaw<string>(WorkspaceUsageSql,
              new SqliteParameter("@scope", id),
              new SqliteParameter("@cap", PerformanceRowCap))
          .ToListAsync(ct).ConfigureAwait(false),
      UsageScope.Global => await context.AgentEvents
          .AsNoTracking()
          .Where(row => row.Type == "usage")
          .OrderByDescending(row => row.Id)
          .Take(PerformanceRowCap)
          .Select(row => row.PayloadJson)
          .ToListAsync(ct).ConfigureAwait(false),
      _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown usage scope."),
    };
    List<UsageRow> rows = [];
    foreach (string payload in payloads)
    {
      if (ParseRow(payload) is { } row)
      {
        rows.Add(row);
      }
    }

    return rows;
  }

  /// <summary>Turns one scope's rows into the report: the scope-wide hit rate, then one
  ///     measurement per model/provider pair, ordered by model then provider so the same rows
  ///     always produce the same order.</summary>
  private static ProviderPerformanceReport Aggregate(UsageScope scope, List<UsageRow> rows, bool truncated)
  {
    long inputTokens = rows.Sum(row => (long)row.InputTokens);
    long cachedTokens = rows.Sum(row => (long)(row.CachedInputTokens ?? 0));
    int unmeasured = rows.Count(row => row.DurationMs is null);
    List<ProviderPerformance> providers =
    [
        .. rows
            .GroupBy(row => (row.ModelId, row.ObservedProvider))
            .OrderBy(group => group.Key.ModelId ?? "\uFFFF", StringComparer.Ordinal)
            .ThenBy(group => group.Key.ObservedProvider ?? "\uFFFF", StringComparer.Ordinal)
            .Select(group => Measure(group.Key.ModelId, group.Key.ObservedProvider, [.. group])),
    ];
    return new ProviderPerformanceReport(scope, UsageStatistics.HitRate(cachedTokens, inputTokens),
        inputTokens, cachedTokens, rows.Count, unmeasured, providers, truncated);
  }

  /// <summary>One pair's measurements. Every figure is a MEDIAN over the calls that could
  ///     express it, and each carries its own sample count, because a median over three calls
  ///     and one over three thousand are different facts (D1).</summary>
  private static ProviderPerformance Measure(string? modelId, string? providerName, List<UsageRow> rows)
  {
    List<double> durations = [.. rows.Where(row => row.DurationMs is not null)
        .Select(row => (double)row.DurationMs!.Value)];
    List<double> firstTokens = [.. rows.Where(row => row.FirstTokenMs is not null)
        .Select(row => (double)row.FirstTokenMs!.Value)];
    // D3: a call that produced no output has no rate, and one nothing timed has none either.
    List<double> rates = [.. rows
        .Select(row => UsageStatistics.OutputTokensPerSecond(row.OutputTokens, row.DurationMs))
        .Where(rate => rate is not null)
        .Select(rate => rate!.Value)];
    return new ProviderPerformance(modelId, providerName,
        UsageStatistics.Median(durations),
        UsageStatistics.Percentile(durations, SlowTailPercentile),
        UsageStatistics.Median(firstTokens),
        UsageStatistics.Median(rates),
        durations.Count, firstTokens.Count, rates.Count,
        rows.Count(row => row.DurationMs is null),
        rows.Count,
        rows.Sum(row => (long)row.InputTokens),
        rows.Sum(row => (long)(row.CachedInputTokens ?? 0)))
    {
      OutputTokens = rows.Sum(row => (long)row.OutputTokens),
    };
  }
  /// <summary>Builds the summary from the rows in scope: the overall totals, one total per
  ///     call class, and one per model. The cost arithmetic is the Model Domain's single
  ///     formula (<see cref="UsageCost"/>), never a second implementation in SQL.</summary>
  private static UsageSummary Rollup(List<UsageRow> rows)
  {
    if (rows.Count == 0)
    {
      return UsageSummary.Empty;
    }

    UsageTally overall = new();
    Dictionary<string, UsageTally> byClass = [with(StringComparer.Ordinal)];
    Dictionary<string, UsageTally> byModel = [with(StringComparer.Ordinal)];
    foreach (UsageRow row in rows)
    {
      overall.Add(row);
      TallyFor(byClass, row.CallClass).Add(row);
      // A row whose model could not be named still belongs to the session's spend, so it
      // is grouped under a stable empty key and reported with a null model id - never
      // dropped, and never attributed to a model that did not run.
      TallyFor(byModel, row.ModelId ?? string.Empty).Add(row);
    }

    return new UsageSummary(overall.Totals,
        [.. byClass.Select(entry => new UsageClassTotal(entry.Key, entry.Value.Totals))],
        [.. byModel.Select(entry => new UsageModelTotal(
            entry.Key.Length == 0 ? null : entry.Key, entry.Value.Totals))]);
  }

  private static UsageTally TallyFor(Dictionary<string, UsageTally> tallies, string key)
  {
    if (!tallies.TryGetValue(key, out UsageTally? tally))
    {
      tally = new UsageTally();
      tallies[key] = tally;
    }

    return tally;
  }

  /// <summary>One session's usage rows: its own, plus the rows of every session linked to it
  ///     as a background agent, walked transitively so a background agent's own background
  ///     agents reach the statusline that started the work.
  ///     <para>THE WALK IS A RECURSIVE CTE OVER background_agents, and UNION rather than UNION
  ///     ALL makes a cycle terminate instead of looping.</para></summary>
  private const string SessionUsageSql =
      @"WITH RECURSIVE tree(id) AS (
          SELECT @root
          UNION
          SELECT b.agent_session_id FROM background_agents b JOIN tree t ON b.parent_session_id = t.id
        )
        SELECT e.payload_json AS ""PayloadJson""
        FROM agent_events e
        JOIN tree t ON e.agent_id = t.id
        WHERE e.type = 'usage'
        ORDER BY e.id;";

  private static async Task<List<UsageRow>> ReadRowsAsync(AppDbContext context, string rootId,
      CancellationToken ct)
  {
    List<string> payloads = await context.Database
        .SqlQueryRaw<string>(SessionUsageSql, new SqliteParameter("@root", rootId))
        .ToListAsync(ct).ConfigureAwait(false);
    List<UsageRow> rows = [];
    foreach (string payload in payloads)
    {
      if (ParseRow(payload) is { } row)
      {
        rows.Add(row);
      }
    }

    return rows;
  }

  /// <summary>Maps one stored payload onto the read model. Null when the payload is not a
  ///     usage object at all (a corrupt row is skipped, never rendered as zero spend).</summary>
  private static UsageRow? ParseRow(string payloadJson)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(payloadJson);
      JsonElement root = document.RootElement;
      if (root.ValueKind != JsonValueKind.Object)
      {
        return null;
      }

      // A null class reads as main_loop: every row written before the class existed came
      // from the loop, so null has exactly one correct meaning.
      string callClass = String(root, "CallClass") ?? MainLoopClass;
      return new UsageRow(callClass,
          String(root, "ModelId"),
          String(root, "Provider"),
          String(root, "WorkspaceId"),
          Integer(root, "InputTokens") ?? 0,
          Integer(root, "OutputTokens") ?? 0,
          Integer(root, "CachedInputTokens"),
          Integer(root, "ReasoningTokens"),
          Decimal(root, "PromptPricePerToken"),
          Decimal(root, "PromptCacheReadPricePerToken"),
          Decimal(root, "CompletionPricePerToken"),
          String(root, "RequestedModelId"),
          String(root, "ServedModelId"),
          // Issue #292: timing is read the same tolerant way every other member is - a row
          // written before it existed reads as unmeasured, never as zero.
          Long(root, "DurationMs"),
          Long(root, "FirstTokenMs"),
          String(root, "ServedProvider"),
          Decimal(root, "ReportedCost"),
          root.TryGetProperty("ExpectsReportedCost", out JsonElement expects)
              && expects.ValueKind is JsonValueKind.True or JsonValueKind.False ? expects.GetBoolean() : null);
    }
    catch (JsonException)
    {
      return null;
    }
  }

  private static string? String(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
          ? value.GetString()
          : null;

  private static int? Integer(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
          && value.TryGetInt32(out int parsed)
          ? parsed
          : null;

  /// <summary>A 64-bit count as stored, or null when absent or not an integer. Separate from
  ///     <see cref="Integer"/> because a duration in milliseconds can exceed int's range on a
  ///     long call, and truncating one would report a duration that never happened.</summary>
  private static long? Long(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
          && value.TryGetInt64(out long parsed)
          ? parsed
          : null;

  /// <summary>A price as stored. A string value is accepted too: a payload written by a
  ///     serializer configured for invariant-culture decimals stores the number as text,
  ///     and refusing it would silently unpriced every such row.</summary>
  private static decimal? Decimal(JsonElement element, string name)
      => element.TryGetProperty(name, out JsonElement value) ? ParseDecimal(value) : null;

  /// <summary>One JSON value as a price, or null when it is not a number or a numeric
  ///     string. Everything else (absent, null, boolean, object, array) is "unknown".</summary>
  private static decimal? ParseDecimal(JsonElement value)
      => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number)
          ? number
          : ParseDecimalText(value);

  /// <summary>The text form of a stored price, or null when the value is not a string that
  ///     parses as one.</summary>
  private static decimal? ParseDecimalText(JsonElement value)
      => value.ValueKind == JsonValueKind.String
          && decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture,
              out decimal parsed)
          ? parsed
          : null;
  /// <summary>Raises the read connection's busy timeout so a rollup that lands mid-write
  ///     waits for the file lock instead of failing instantly.</summary>
  // Named decision (CA2100): the text is a call-site constant.
#pragma warning disable CA2100 // Review SQL query for security vulnerabilities
  private static Task<int> RaiseBusyTimeoutAsync(AppDbContext context, CancellationToken ct) =>
      context.Database.ExecuteSqlRawAsync(BusyTimeoutCommand, ct);
#pragma warning restore CA2100 // Review SQL query for security vulnerabilities

  /// <summary>One row of the workspace aggregate, named to match the query's column aliases.
  ///     <para>Named decision (CA1812): EF constructs this type by reflection when it
  ///     materializes the raw query, so no call site ever writes <c>new</c>.</para></summary>
#pragma warning disable CA1812 // Avoid uninstantiated internal classes
  private sealed record WorkspaceShapeRow(string ModelId, long InputTokens, long CachedTokens,
      long OutputTokens);
#pragma warning restore CA1812 // Avoid uninstantiated internal classes
}
