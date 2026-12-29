using System.Globalization;
using System.Text;
using eThangAgent.Composition;
using eThangAgent.Local.ACL;
using eThangAgent.Storage.ACL;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Reporting;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;

namespace eThangAgent.Evals;

/// <summary>The tool-search suite: drives one real agent session per prompt against a local model
///     server and scores whether the session searched for the right capability action and
///     invoked it. The prompts name tasks by what the user wants done, never by action name, so
///     a passing row is evidence that Tools.Search finds the tool a small model needs and the
///     model then dispatches it.</summary>
internal static class ToolSearchSuite
{
  private const int UsageExitCode = 2;
  private const int FailedRunExitCode = 1;
  private const string ModelVariable = "ETHANG_EVAL_MODEL";
  private const string BudgetVariable = "ETHANG_EVAL_PROMPT_BUDGET_SECONDS";
  private const string PromptIdsVariable = "ETHANG_EVAL_TOOL_SEARCH_IDS";
  private const string PromptsFileName = "tool-search-prompts.json";
  private const int DefaultPromptBudgetSeconds = 600;
  private const int MinPromptBudgetSeconds = 30;

  private const string SeedReadme = "README.md";
  private const string SeedPhoto = "photo.png";

  /// <summary>A 1x1 transparent PNG: a valid image for the image prompts to inspect.</summary>
  private const string TransparentPng =
      "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

  /// <summary>Runs the suite: validates the three-argument interface, runs every selected prompt
  ///     in order, and reports the score. Exits non-zero when a prompt produced no score.
  ///     </summary>
  /// <param name="args">workspaceRoot, baseUrl, resultsRoot.</param>
  public static async Task<int> RunAsync(string[] args)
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

    if (!TryReadPrompts(out List<ToolSearchPrompt> prompts, out string? promptError))
    {
      await Console.Error.WriteLineAsync(promptError).ConfigureAwait(false);
      return UsageExitCode;
    }

    string model = Environment.GetEnvironmentVariable(ModelVariable)!;
    string databasePath = Path.Combine(AppContext.BaseDirectory, "tool-search-evals.db");
    EvalNaming.DeleteStaleDatabase(databasePath);
    AppDatabase database = new(databasePath);
    AgentSettings settings = (await AgentSettingsLoader.LoadAsync(new SqliteAppPreferenceStore(database)).ConfigureAwait(false))
        .WithLocalServer(baseUrl) with
    { ComputerUse = true };
    _ = Directory.CreateDirectory(resultsRoot);

    ReportingConfiguration reporting = DiskBasedReportingConfiguration.Create(
        resultsRoot,
        [new ToolSearchEvaluator()],
        chatConfiguration: null,
        enableResponseCaching: true,
        executionName: EvalNaming.ExecutionName(model));

    List<RowResult> rows = [];
    int budgetSeconds = ResolveBudgetSeconds();
    await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
        $"model: {model}  server: {baseUrl}  prompts: {prompts.Count}  per-prompt budget: {budgetSeconds}s")).ConfigureAwait(false);
    foreach (ToolSearchPrompt prompt in prompts)
    {
      await Console.Error.WriteLineAsync($"prompt {prompt.Id} started").ConfigureAwait(false);
      RowResult row = await RunPromptAsync(prompt, workspaceRoot, settings, database, reporting, budgetSeconds).ConfigureAwait(false);
      rows.Add(row);
      await Console.Out.WriteLineAsync(row.SummaryLine).ConfigureAwait(false);
    }

    await PrintScoreAsync(rows).ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"results: {resultsRoot}").ConfigureAwait(false);
    return rows.Any(row => row.Correct is null || row.Errored) ? FailedRunExitCode : 0;
  }

  /// <summary>Runs one prompt in a fresh anchored session, evaluates it through the reporting
  ///     configuration, and returns the scored row. A failure on this prompt is reported per row
  ///     and never aborts the run.</summary>
  private static async Task<RowResult> RunPromptAsync(ToolSearchPrompt prompt, string evalRoot,
      AgentSettings settings, AppDatabase database, ReportingConfiguration reporting, int budgetSeconds)
  {
    string sessionWorkspace = Path.Combine(evalRoot, $"prompt-{prompt.Id}");
    _ = Directory.CreateDirectory(sessionWorkspace);
    Seed(sessionWorkspace);
    SessionOutcome outcome = await SessionRunner.RunAsync(sessionWorkspace, prompt.Prompt, settings, database,
        new SessionRequest(Environment.GetEnvironmentVariable(ModelVariable)!, budgetSeconds)).ConfigureAwait(false);
    IReadOnlyList<string> invoked = [.. outcome.Programs.SelectMany(ToolSearch.InvokedActions).Distinct(StringComparer.Ordinal)];
    bool searched = outcome.Programs.Any(ToolSearch.UsesSearch);
    await using ScenarioRun run = await reporting
        .CreateScenarioRunAsync(prompt.Id, iterationName: "1").ConfigureAwait(false);
    EvaluationResult result = await run.EvaluateAsync(
        [new ChatMessage(ChatRole.User, prompt.Prompt)],
        BuildResponse(outcome),
        [new ToolSearchContext(prompt.ExpectedActions, prompt.RequireSearch, invoked, searched, outcome.Error)]).ConfigureAwait(false);
    return result.TryGet(ToolSearchEvaluator.MetricName, out BooleanMetric? metric)
        ? new RowResult(prompt.Id, metric.Value, metric.Reason ?? string.Empty, outcome.Error is not null)
        : new RowResult(prompt.Id, null, "the evaluator returned no tool-search metric", outcome.Error is not null);
  }

  /// <summary>The response the evaluator scores: one exec function call per program the session
  ///     ran, so the deterministic evaluator reads the same programs the session wrote.</summary>
  private static ChatResponse BuildResponse(SessionOutcome outcome)
  {
    ChatMessage message = new(ChatRole.Assistant, string.Empty);
    for (int i = 0; i < outcome.Programs.Count; i++)
    {
      message.Contents.Add(new FunctionCallContent(
          string.Create(CultureInfo.InvariantCulture, $"exec:{i}"), "exec",
          new Dictionary<string, object?> { ["program"] = outcome.Programs[i] }));
    }

    return new ChatResponse(message) { ModelId = outcome.ModelUsed };
  }

  /// <summary>Seeds the files the prompts name so the task is about the tool choice, not a
  ///     missing file.</summary>
  private static void Seed(string workspace)
  {
    _ = Directory.CreateDirectory(Path.Combine(workspace, "src"));
    File.WriteAllText(Path.Combine(workspace, "src", "thing.test.ts"), "export const thing = 1;\n");
    SeedGit(workspace);
    string[] readme = [.. Enumerable.Range(1, 60)
        .Select(i => string.Create(CultureInfo.InvariantCulture, $"Line {i}: sample README content."))];
    File.WriteAllLines(Path.Combine(workspace, SeedReadme), readme);
    File.WriteAllLines(Path.Combine(workspace, "src", "app.txt"),
    [
      "first line",
      "TODO: wire the parser",
      "second line",
      "TODO: fix the timeout",
      "third line",
      "last line",
    ]);
    File.WriteAllBytes(Path.Combine(workspace, SeedPhoto), Convert.FromBase64String(TransparentPng));
  }

  /// <summary>The git executable, resolved from PATH once so the seed never depends on the
  ///     current directory for executable lookup.</summary>
  private static readonly string GitExecutable = ResolveGitExecutable();

  private static string ResolveGitExecutable()
  {
    string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
    foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
    {
      string candidate = Path.Combine(directory, "git.exe");
      if (File.Exists(candidate))
      {
        return candidate;
      }
    }

    throw new InvalidOperationException("git.exe was not found on PATH");
  }

  /// <summary>Initializes a git repository with one commit and one staged change, so the
  ///     commit prompt has something real to commit.</summary>
  private static void SeedGit(string workspace)
  {
    File.WriteAllText(Path.Combine(workspace, "staged.txt"), "one\n");
    RunGit(workspace, "init");
    RunGit(workspace, "add", "staged.txt");
    RunGit(workspace, "-c", "user.name=Eval", "-c", "user.email=eval@example.test",
        "commit", "-m", "chore: seed workspace");
    File.WriteAllText(Path.Combine(workspace, "staged.txt"), "two\n");
    RunGit(workspace, "add", "staged.txt");
  }

  /// <summary>Runs one git command inside the prompt workspace, throwing on a non-zero exit.
  ///     </summary>
  private static void RunGit(string workspace, params string[] arguments)
  {
    System.Diagnostics.ProcessStartInfo start = new(GitExecutable)
    {
      WorkingDirectory = workspace,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (string argument in arguments)
    {
      start.ArgumentList.Add(argument);
    }

    using System.Diagnostics.Process process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("git did not start");
    string error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
      throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}");
    }
  }

  /// <summary>Reads the prompt set and selects the prompts this run is scoped to.</summary>
  private static bool TryReadPrompts(out List<ToolSearchPrompt> prompts, out string? error)
  {
    prompts = ToolSearchPromptSet.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, PromptsFileName)));
    string? raw = Environment.GetEnvironmentVariable(PromptIdsVariable);
    IReadOnlyList<string> ids = string.IsNullOrWhiteSpace(raw)
        ? []
        : [.. raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    return ToolSearchPromptSet.TrySelect(prompts, ids, out prompts, out error);
  }

  /// <summary>The per-prompt hard deadline.</summary>
  private static int ResolveBudgetSeconds()
  {
    string? raw = Environment.GetEnvironmentVariable(BudgetVariable);
    return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= MinPromptBudgetSeconds
        ? parsed
        : DefaultPromptBudgetSeconds;
  }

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

  private static string? ValidateInvocation(string workspaceRoot, string baseUrl) =>
      WorkspaceRefusal(workspaceRoot) ?? AddressRefusal(baseUrl) ?? ModelRefusal();

  private static string? WorkspaceRefusal(string workspaceRoot) =>
      !Directory.Exists(workspaceRoot)
          ? $"workspace root not found: '{workspaceRoot}'"
          : EmptyRootRefusal(workspaceRoot);

  private static string? EmptyRootRefusal(string workspaceRoot) =>
      Directory.EnumerateFileSystemEntries(workspaceRoot).Any()
          ? $"workspace root must be an empty directory: '{workspaceRoot}'"
          : null;

  private static string? AddressRefusal(string baseUrl) =>
      LocalServerConfiguration.TryParse(baseUrl, out _, out string? error)
          ? null
          : $"local server address refused: {error}";

  private static string? ModelRefusal() =>
      string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ModelVariable))
          ? $"eval needs the {ModelVariable} environment variable naming the model under test"
          : null;

  private static async Task PrintUsage()
  {
    await Console.Out.WriteLineAsync("eThangAgent.Evals - tool-search suite against a local model server").ConfigureAwait(false);
    await Console.Out.WriteLineAsync().ConfigureAwait(false);
    await Console.Out.WriteLineAsync("usage: dotnet run --project tools/eThangAgent.Evals -- tool-search <workspaceRoot> <baseUrl> <resultsRoot>").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  workspaceRoot  existing EMPTY directory; one fresh subdirectory is created per prompt").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  baseUrl        the local model server's address, e.g. http://127.0.0.1:9931").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  resultsRoot    directory the reporting store writes results into").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  model          {ModelVariable} environment variable (REQUIRED)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  prompt subset  {PromptIdsVariable} comma-separated prompt ids (default: every prompt)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  per-prompt cap {BudgetVariable} seconds (default {DefaultPromptBudgetSeconds}; minimum {MinPromptBudgetSeconds})").ConfigureAwait(false);
  }
}
