using System.Globalization;
using System.Text;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Local.ACL;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Microsoft.Extensions.AI.Evaluation.Reporting;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;

namespace eThangAgent.Evals;

/// <summary>The headless eval runner: drives one real agent session per prompt against a local
///     model server, then scores each session with Microsoft.Extensions.AI.Evaluation and writes
///     the result to a reporting store.
///     <para>Usage: dotnet run --project tools/eThangAgent.Evals -- &lt;workspaceRoot&gt; &lt;baseUrl&gt; &lt;resultsRoot&gt;</para>
///     <para>The provider is the Local server provider and nothing else: the address is the
///     argument, the model under test is ETHANG_EVAL_MODEL, and no credential is read.</para></summary>
internal static class Program
{
  private const int UsageExitCode = 2;
  private const int FailedRunExitCode = 1;
  private const string ModelVariable = "ETHANG_EVAL_MODEL";
  private const string BudgetVariable = "ETHANG_EVAL_PROMPT_BUDGET_SECONDS";
  private const string PromptIdsVariable = "ETHANG_EVAL_PROMPT_IDS";
  private const string JudgeVariable = "ETHANG_EVAL_JUDGE";
  private const string PromptsFileName = "prompts.json";
  private const string EvalDatabaseFileName = "evals.db";
  private const int DefaultPromptBudgetSeconds = 600;
  private const int MinPromptBudgetSeconds = 30;
  private const int JudgeMaxTokens = 2048;

  /// <summary>Entry point: validates the three-argument interface, runs every selected prompt
  ///     in order, and reports the score. Exits non-zero when a prompt produced no score.</summary>
  /// <param name="args">workspaceRoot, baseUrl, resultsRoot.</param>
  public static async Task<int> Main(string[] args)
  {
    ArgumentNullException.ThrowIfNull(args);
    Console.OutputEncoding = Encoding.UTF8;
    if (args.Length != 3)
    {
      await PrintUsage().ConfigureAwait(false);
      return UsageExitCode;
    }

    string workspaceRoot = Path.GetFullPath(args[0]);
    string baseUrl = args[1];
    string resultsRoot = Path.GetFullPath(args[2]);
    if (ValidateInvocation(workspaceRoot, baseUrl) is { } refusal)
    {
      await Console.Error.WriteLineAsync(refusal).ConfigureAwait(false);
      return UsageExitCode;
    }

    if (!TryReadPrompts(out List<EvalPrompt> prompts, out string? promptError))
    {
      await Console.Error.WriteLineAsync(promptError).ConfigureAwait(false);
      return UsageExitCode;
    }

    string model = Environment.GetEnvironmentVariable(ModelVariable)!;
    string databasePath = Path.Combine(AppContext.BaseDirectory, EvalDatabaseFileName);
    DeleteStaleDatabase(databasePath);
    AppDatabase database = new(databasePath);
    AgentSettings settings = (await AgentSettingsLoader.LoadAsync(new SqliteAppPreferenceStore(database)).ConfigureAwait(false))
        .WithLocalServer(baseUrl);
    _ = Directory.CreateDirectory(resultsRoot);

    using HttpClient judgeHttp = new();
    using ChatClientAdapter? judge = UseJudge() ? BuildJudgeClient(baseUrl, model, judgeHttp) : null;
    List<IEvaluator> evaluators = [new SkillActivationEvaluator()];
    if (judge is not null)
    {
      // Named decision (AIEVAL001): the AI-based evaluator is marked experimental upstream and
      // rides behind ETHANG_EVAL_JUDGE so the deterministic metric never depends on it.
#pragma warning disable AIEVAL001 // Type is for evaluation purposes only and is subject to change or removal in future updates
      evaluators.Add(new TaskAdherenceEvaluator());
#pragma warning restore AIEVAL001
    }

    ReportingConfiguration reporting = DiskBasedReportingConfiguration.Create(
        resultsRoot,
        evaluators,
        chatConfiguration: judge is null ? null : new ChatConfiguration(judge),
        enableResponseCaching: true,
        executionName: ExecutionName(model));

    List<RowResult> rows = [];
    int budgetSeconds = ResolveBudgetSeconds();
    await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
        $"model: {model}  server: {baseUrl}  prompts: {prompts.Count}  per-prompt budget: {budgetSeconds}s")).ConfigureAwait(false);
    foreach (EvalPrompt prompt in prompts)
    {
      await Console.Error.WriteLineAsync($"prompt {prompt.Id} started").ConfigureAwait(false);
      RowResult row = await RunPromptAsync(prompt, workspaceRoot, settings, database, reporting, budgetSeconds).ConfigureAwait(false);
      rows.Add(row);
      await Console.Out.WriteLineAsync(row.SummaryLine).ConfigureAwait(false);
    }

    await PrintScoreAsync(rows).ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"results: {resultsRoot}").ConfigureAwait(false);
    return rows.Any(row => row.Correct is null) ? FailedRunExitCode : 0;
  }

  /// <summary>Runs one prompt in a fresh anchored session, evaluates it through the reporting
  ///     configuration, and returns the scored row. A failure on this prompt is reported per row
  ///     and never aborts the run.</summary>
  private static async Task<RowResult> RunPromptAsync(EvalPrompt prompt, string evalRoot,
      AgentSettings settings, AppDatabase database, ReportingConfiguration reporting, int budgetSeconds)
  {
    SessionOutcome outcome = await RunSessionAsync(prompt, evalRoot, settings, database, budgetSeconds).ConfigureAwait(false);
    await using ScenarioRun run = await reporting
        .CreateScenarioRunAsync(prompt.Id, iterationName: "1").ConfigureAwait(false);
    EvaluationResult result = await run.EvaluateAsync(
        [new ChatMessage(ChatRole.User, prompt.Prompt)],
        BuildResponse(outcome),
        [new SkillActivationContext(prompt.Expected, prompt.ExpectNone, outcome.Error)]).ConfigureAwait(false);
    return result.TryGet(SkillActivationEvaluator.MetricName, out BooleanMetric? metric)
        ? new RowResult(prompt.Id, metric.Value, metric.Reason ?? string.Empty)
        : new RowResult(prompt.Id, null, "the evaluator returned no skill-activation metric");
  }

  /// <summary>Drives one session: creates it anchored at a fresh directory, selects the model
  ///     under test, sends the prompt under the budget, persists the exchange, and reads back
  ///     the activated skills and the model that served the turn.</summary>
  private static async Task<SessionOutcome> RunSessionAsync(EvalPrompt prompt, string evalRoot,
      AgentSettings settings, AppDatabase database, int budgetSeconds)
  {
    string sessionWorkspace = Path.Combine(evalRoot, $"prompt-{prompt.Id}");
    _ = Directory.CreateDirectory(sessionWorkspace);
    AgentSessionFactory factory = new(settings, database);
    using CancellationTokenSource budget = new(TimeSpan.FromSeconds(budgetSeconds));
    AgentSession? session = null;
    try
    {
      Result<AgentSession> created = await factory.CreateAsync(sessionWorkspace, Providers.Local).ConfigureAwait(false);
      if (!created.IsSuccess)
      {
        return new SessionOutcome([], null, $"[{created.Error.Code}] {created.Error.Message}");
      }

      session = created.Value;
      string model = Environment.GetEnvironmentVariable(ModelVariable)!;
      session.Preferences?.Entries = [new ModelSelectionEntry(model, Providers.Local)];

      Result<string> result;
      try
      {
        result = await session.Handler.Handle(new SendMessageCommand(prompt.Prompt), ct: budget.Token).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
        return new SessionOutcome([], null,
            string.Create(CultureInfo.InvariantCulture, $"prompt budget exhausted after {budgetSeconds}s - the turn was cancelled before completing"));
      }

      if (!result.IsSuccess)
      {
        return new SessionOutcome([], null, $"[{result.Error.Code}] {result.Error.Message}");
      }

      await session.Lifecycle.AppendExchangeAsync(
          session.RootId, session.Conversation, alreadyPersisted: 0, assistantText: result.Value ?? string.Empty,
          reportError => Console.Error.WriteLine(reportError)).ConfigureAwait(false);
      await session.Lifecycle.CompleteAsync(
          session.RootId, reportError => Console.Error.WriteLine(reportError)).ConfigureAwait(false);
      string modelUsed = await ReadModelUsedAsync(database, session.RootId).ConfigureAwait(false);
      return new SessionOutcome(SkillActivation.Extract(session.Conversation.Messages), modelUsed, null);
    }
    // Named decision (CA1031): one prompt's fault is a per-row report, never a run abort.
#pragma warning disable CA1031 // Do not catch general exception types
    catch (Exception ex)
    {
      await Console.Error.WriteLineAsync(ex.ToString()).ConfigureAwait(false);
      return new SessionOutcome([], null, ex.Message);
    }
#pragma warning restore CA1031 // Do not catch general exception types
    finally
    {
      if (session is not null)
      {
        await session.Services.DisposeAsync().ConfigureAwait(false);
      }
    }
  }

  /// <summary>The response the evaluators score: the session's answer, with one skill_view
  ///     function call per activated skill so the deterministic evaluator reads the same tool
  ///     calls the session made.</summary>
  private static ChatResponse BuildResponse(SessionOutcome outcome)
  {
    ChatMessage message = new(ChatRole.Assistant, string.Empty);
    foreach (string skill in outcome.Activated)
    {
      message.Contents.Add(new FunctionCallContent(
          $"skill_view:{skill}", "skill_view", new Dictionary<string, object?> { ["name"] = skill }));
    }

    return new ChatResponse(message) { ModelId = outcome.ModelUsed };
  }

  /// <summary>Reads the root row's model_used stamp, which the root resolver updates at model
  ///     selection.</summary>
  private static async Task<string> ReadModelUsedAsync(AppDatabase database, AgentId sessionId)
  {
    SqliteAgentStore store = new(database);
    Result<AgentRecord> record = await store.GetAsync(sessionId).ConfigureAwait(false);
    return record.IsSuccess ? record.Value.ModelUsed : "unknown";
  }

  /// <summary>The judge client: the harness's own provider adapter over the same local server,
  ///     so an AI-based evaluator calls the model through the same wire path a session does.</summary>
  private static ChatClientAdapter BuildJudgeClient(string baseUrl, string model, HttpClient http)
  {
    Result<ModelConfig> created = ModelConfig.Create(model, JudgeMaxTokens, 0f, contextWindow: null);
    return created.IsSuccess
        ? new ChatClientAdapter(new LocalModelProvider(http, new LocalServerConfiguration(baseUrl)), created.Value)
        : throw new InvalidOperationException($"the judge model config was refused: {created.Error.Message}");
  }

  /// <summary>True when the run asks for the AI-based evaluators alongside the deterministic
  ///     one.</summary>
  private static bool UseJudge() =>
      string.Equals(Environment.GetEnvironmentVariable(JudgeVariable), "1", StringComparison.Ordinal);

  /// <summary>The execution name: the model under test and the run's UTC start, in characters a
  ///     directory name accepts.</summary>
  private static string ExecutionName(string model)
  {
    StringBuilder name = new(model.Length + 24);
    foreach (char c in model)
    {
      _ = name.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '-');
    }

    return name.Append(' ').Append(DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH-mm-ssZ", CultureInfo.InvariantCulture)).ToString();
  }

  /// <summary>Reads the prompt set and selects the prompts this run is scoped to.</summary>
  private static bool TryReadPrompts(out List<EvalPrompt> prompts, out string? error)
  {
    prompts = PromptSet.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, PromptsFileName)));
    string? raw = Environment.GetEnvironmentVariable(PromptIdsVariable);
    IReadOnlyList<string> ids = string.IsNullOrWhiteSpace(raw)
        ? []
        : [.. raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    return PromptSet.TrySelect(prompts, ids, out prompts, out error);
  }

  /// <summary>The per-prompt hard deadline: a turn that wedges anywhere (server, network,
  ///     console) becomes a per-row failure instead of a silent infinite hang.</summary>
  private static int ResolveBudgetSeconds()
  {
    string? raw = Environment.GetEnvironmentVariable(BudgetVariable);
    return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= MinPromptBudgetSeconds
        ? parsed
        : DefaultPromptBudgetSeconds;
  }

  /// <summary>Prints the accuracy summary: overall, split into task rows (a skill should
  ///     activate) and abstention rows (none should). The split is the point - a model that
  ///     never abstains and one that never activates can post the same overall number and mean
  ///     opposite things.</summary>
  private static async Task PrintScoreAsync(List<RowResult> rows)
  {
    if (rows.Count == 0)
    {
      await Console.Out.WriteLineAsync("score: no rows").ConfigureAwait(false);
      return;
    }

    int scored = rows.Count(row => row.Correct is not null);
    int correct = rows.Count(row => row.Correct == true);
    await Console.Out.WriteLineAsync().ConfigureAwait(false);
    await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
        $"score: {correct}/{rows.Count} correct ({100.0 * correct / rows.Count:F0}%)  scored {scored}/{rows.Count}")).ConfigureAwait(false);
    foreach (RowResult row in rows.Where(row => row.Correct != true))
    {
      await Console.Out.WriteLineAsync("    FAIL " + row.SummaryLine).ConfigureAwait(false);
    }
  }

  /// <summary>Deletes a previous run's eval database, retrying briefly. A file that stays
  ///     locked is reported and the run continues on the existing database.</summary>
  private static void DeleteStaleDatabase(string databasePath)
  {
    for (int attempt = 0; attempt < 5; attempt++)
    {
      try
      {
        if (!File.Exists(databasePath))
        {
          return;
        }

        File.Delete(databasePath);
        return;
      }
      catch (IOException) when (attempt < 4)
      {
        Thread.Sleep(400);
      }
      catch (IOException ex)
      {
        Console.Error.WriteLine($"warning: could not delete the previous eval database ({ex.Message}); results may include workspace-scoped state from an earlier run.");
        return;
      }
    }
  }

  /// <summary>The invocation checks: the workspace root exists and is empty, the server address
  ///     parses, and the model under test is named. Returns the refusal text, or null when the
  ///     invocation is valid.</summary>
  private static string? ValidateInvocation(string workspaceRoot, string baseUrl) =>
      WorkspaceRefusal(workspaceRoot) ?? AddressRefusal(baseUrl) ?? ModelRefusal();

  /// <summary>The refusal for a workspace root that is missing or not empty, or null.</summary>
  private static string? WorkspaceRefusal(string workspaceRoot) =>
      !Directory.Exists(workspaceRoot)
          ? $"workspace root not found: '{workspaceRoot}'"
          : EmptyRootRefusal(workspaceRoot);

  /// <summary>The refusal for a workspace root that already carries entries, or null.</summary>
  private static string? EmptyRootRefusal(string workspaceRoot) =>
      Directory.EnumerateFileSystemEntries(workspaceRoot).Any()
          ? $"workspace root must be an empty directory: '{workspaceRoot}'"
          : null;

  /// <summary>The refusal for a server address that does not parse, or null.</summary>
  private static string? AddressRefusal(string baseUrl) =>
      LocalServerConfiguration.TryParse(baseUrl, out _, out string? error)
          ? null
          : $"local server address refused: {error}";

  /// <summary>The refusal for an unnamed model under test, or null.</summary>
  private static string? ModelRefusal() =>
      string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ModelVariable))
          ? $"eval needs the {ModelVariable} environment variable naming the model under test"
          : null;

  private static async Task PrintUsage()
  {
    await Console.Out.WriteLineAsync("eThangAgent.Evals - headless eval runner against a local model server").ConfigureAwait(false);
    await Console.Out.WriteLineAsync().ConfigureAwait(false);
    await Console.Out.WriteLineAsync("usage: dotnet run --project tools/eThangAgent.Evals -- <workspaceRoot> <baseUrl> <resultsRoot>").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  workspaceRoot  existing EMPTY directory; one fresh subdirectory is created per prompt").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  baseUrl        the local model server's address, e.g. http://127.0.0.1:9931").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  resultsRoot    directory the reporting store writes results into").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  model          {ModelVariable} environment variable (REQUIRED: the harness never substitutes a model)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  prompt subset  {PromptIdsVariable} comma-separated prompt ids (default: every prompt)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  per-prompt cap {BudgetVariable} seconds (default {DefaultPromptBudgetSeconds}; minimum {MinPromptBudgetSeconds})").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  judge          {JudgeVariable}=1 adds the AI-based evaluators (Task Adherence) beside the deterministic one").ConfigureAwait(false);
  }
}

/// <summary>What one session produced: the skills it activated, the model that served it, and
///     the failure that stopped it, if any.</summary>
/// <param name="Activated">The skill names the session activated.</param>
/// <param name="ModelUsed">The model the session's root row records.</param>
/// <param name="Error">The session's failure, or null when it completed.</param>
internal sealed record SessionOutcome(IReadOnlyList<string> Activated, string? ModelUsed, string? Error);

/// <summary>One scored row: the prompt's id, whether it matched its expectation (null when it
///     could not be scored), and the evaluator's reason.</summary>
/// <param name="Id">The prompt's identifier.</param>
/// <param name="Correct">Whether the row matched its expectation, or null when unscored.</param>
/// <param name="Reason">The evaluator's reason.</param>
internal sealed record RowResult(string Id, bool? Correct, string Reason)
{
  /// <summary>The one-line console table row: id | PASS/fail | reason.</summary>
  public string SummaryLine => string.Create(CultureInfo.InvariantCulture,
      $"{Id} | {Verdict} | {Reason}");

  /// <summary>The row's verdict word.</summary>
  private string Verdict => Correct switch
  {
    true => "PASS",
    false => "fail",
    _ => "unscored",
  };
}
