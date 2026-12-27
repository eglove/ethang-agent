using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using eThangAgent.Local.ACL;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Reporting;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;

namespace eThangAgent.Evals;

/// <summary>The benchmark suite: runs every task under every arm and seed, scores each run with
///     the task's verifier, and reports completion rate and cost per arm.
///     <para>Usage: dotnet run --project tools/eThangAgent.Evals -- bench &lt;tasksRoot&gt; &lt;baseUrl&gt; &lt;resultsRoot&gt;</para></summary>
internal static class BenchSuite
{
  private const int UsageExitCode = 2;
  private const int FailedRunExitCode = 1;
  private const string ModelVariable = "ETHANG_EVAL_MODEL";
  private const string ArmsVariable = "ETHANG_BENCH_ARMS";
  private const string SeedsVariable = "ETHANG_BENCH_SEEDS";
  private const string TasksVariable = "ETHANG_BENCH_TASKS";
  private const string TemperatureVariable = "ETHANG_BENCH_TEMPERATURE";
  private const string BudgetVariable = "ETHANG_BENCH_BUDGET_SECONDS";
  private const float DefaultTemperature = 0.2f;
  private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
  private const int DefaultBudgetSeconds = 600;

  /// <summary>Runs the suite: validates the arguments, then runs every task under every arm and
  ///     seed. Exits non-zero when a run produced no score.</summary>
  /// <param name="args">tasksRoot, baseUrl, resultsRoot.</param>
  public static async Task<int> RunAsync(string[] args)
  {
    if (args.Length != 3)
    {
      await PrintUsage().ConfigureAwait(false);
      return UsageExitCode;
    }

    string tasksRoot = Path.GetFullPath(args[0]);
    string baseUrl = args[1];
    string resultsRoot = Path.GetFullPath(args[2]);
    if (ValidateInvocation(tasksRoot, baseUrl) is { } refusal)
    {
      await Console.Error.WriteLineAsync(refusal).ConfigureAwait(false);
      return UsageExitCode;
    }

    string model = Environment.GetEnvironmentVariable(ModelVariable)!;
    List<BenchTask> tasks = SelectTasks(BenchTask.LoadAll(tasksRoot));
    IReadOnlyList<string> arms = ResolveArms();
    IReadOnlyList<int> seeds = ResolveSeeds();
    float temperature = ResolveTemperature();
    int budgetSeconds = ResolveBudgetSeconds();

    string workspacesRoot = resultsRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + "-workspaces";
    _ = Directory.CreateDirectory(resultsRoot);
    _ = Directory.CreateDirectory(workspacesRoot);
    BenchJail jail = BenchJail.Prepare(AppContext.BaseDirectory,
        [tasksRoot, Environment.CurrentDirectory, resultsRoot, workspacesRoot]);
    ReportingConfiguration reporting = DiskBasedReportingConfiguration.Create(
        resultsRoot,
        [new TaskCompletionEvaluator()],
        chatConfiguration: null,
        enableResponseCaching: false,
        executionName: EvalNaming.ExecutionName(model));

    await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
        $"model: {model}  server: {baseUrl}  tasks: {tasks.Count}  arms: {string.Join(",", arms)}  seeds: {string.Join(",", seeds)}  temperature: {temperature}")).ConfigureAwait(false);
    List<BenchRow> rows = [];
    foreach (BenchTask task in tasks)
    {
      foreach (string arm in arms)
      {
        foreach (int seed in seeds)
        {
          string runDir = jail.CreateRunDirectory($"{task.Id}-{arm}-seed{seed}");
          string workspace = Path.Combine(runDir, "workspace");
          _ = Directory.CreateDirectory(Path.Combine(runDir, "tmp"));
          await File.WriteAllTextAsync(Path.Combine(runDir, "prompt.txt"), task.Prompt).ConfigureAwait(false);
          await task.SeedAsync(workspace).ConfigureAwait(false);
          await Console.Error.WriteLineAsync($"{task.Id} | {arm} | seed {seed} started").ConfigureAwait(false);
          BenchRun run = new(baseUrl, model, temperature, seed, Math.Min(budgetSeconds, task.BudgetSeconds));
          ArmOutcome outcome = await RunIsolatedAsync(jail, arm, workspace, runDir, run).ConfigureAwait(false);
          BenchRow row = await EvaluateAsync(task, arm, seed, workspace, outcome, reporting).ConfigureAwait(false);
          ArchiveRun(runDir, Path.Combine(workspacesRoot, $"{task.Id}-{arm}-seed{seed}"));
          rows.Add(row);
          await Console.Out.WriteLineAsync(row.SummaryLine).ConfigureAwait(false);
        }
      }
    }

    await PrintSummaryAsync(rows, arms).ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"results: {resultsRoot}").ConfigureAwait(false);
    return rows.Any(row => row.Completed is null) ? FailedRunExitCode : 0;
  }

  /// <summary>Moves a scored run's directory out of the bench account's reach: the archive lives
  ///     in a tree the account is denied, so a later run cannot read an earlier run's solved
  ///     workspace.</summary>
  /// <param name="runDir">The run directory to archive.</param>
  /// <param name="archiveDir">Where the archive goes.</param>
  private static void ArchiveRun(string runDir, string archiveDir)
  {
    if (Directory.Exists(archiveDir))
    {
      Directory.Delete(archiveDir, recursive: true);
    }

    _ = Directory.CreateDirectory(archiveDir);
    foreach (string file in Directory.EnumerateFiles(runDir, "*", SearchOption.AllDirectories))
    {
      string target = Path.Combine(archiveDir, Path.GetRelativePath(runDir, file));
      _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Copy(file, target, overwrite: true);
    }

    Directory.Delete(runDir, recursive: true);
  }

  /// <summary>Runs one arm in a child process under the bench account and reads back its cost
  ///     side. A child that outlives its budget is killed and reported as a failed run.</summary>
  private static async Task<ArmOutcome> RunIsolatedAsync(BenchJail jail, string arm, string workspace,
      string runDir, BenchRun run)
  {
    string outcomePath = Path.Combine(runDir, "outcome.json");
    string executable = Path.Combine(jail.BinDirectory, "eThangAgent.Evals.exe");
    ProcessStartInfo start = jail.Child(executable,
        ["bench-arm", arm, workspace, run.BaseUrl, run.Model,
         run.Temperature.ToString(CultureInfo.InvariantCulture), run.Seed.ToString(CultureInfo.InvariantCulture),
         run.BudgetSeconds.ToString(CultureInfo.InvariantCulture), outcomePath],
        workspace, Path.Combine(runDir, "tmp"));
    Stopwatch clock = Stopwatch.StartNew();
    using Process? process = Process.Start(start);
    if (process is null)
    {
      return new ArmOutcome(0, 0, "the arm process did not start");
    }

    Task<string> output = process.StandardOutput.ReadToEndAsync();
    Task<string> error = process.StandardError.ReadToEndAsync();
    using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(run.BudgetSeconds + 120));
    try
    {
      await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      process.Kill(entireProcessTree: true);
      return new ArmOutcome(clock.Elapsed.TotalSeconds, 0, "the arm process outlived its budget");
    }

    if (!File.Exists(outcomePath))
    {
      string text = (await error.ConfigureAwait(false)) + (await output.ConfigureAwait(false));
      return new ArmOutcome(clock.Elapsed.TotalSeconds, 0,
          string.Create(CultureInfo.InvariantCulture, $"the arm wrote no outcome (exit {process.ExitCode}): {FirstLine(text)}"));
    }

    ArmOutcome? outcome = JsonSerializer.Deserialize<ArmOutcome>(await File.ReadAllTextAsync(outcomePath).ConfigureAwait(false), Json);
    return outcome ?? new ArmOutcome(clock.Elapsed.TotalSeconds, 0, "the arm wrote an unreadable outcome");
  }

  /// <summary>The first non-empty line of a child's output.</summary>
  private static string FirstLine(string text) =>
      text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;

  /// <summary>Evaluates one run through the reporting configuration and returns its row.</summary>
  private static async Task<BenchRow> EvaluateAsync(BenchTask task, string arm, int seed, string workspace,
      ArmOutcome outcome, ReportingConfiguration reporting)
  {
    await using ScenarioRun run = await reporting
        .CreateScenarioRunAsync(task.Id, iterationName: $"{arm}-seed{seed}").ConfigureAwait(false);
    EvaluationResult result = await run.EvaluateAsync(
        [new ChatMessage(ChatRole.User, task.Prompt)],
        new ChatResponse(new ChatMessage(ChatRole.Assistant, string.Empty)),
        [new TaskCompletionContext(workspace, task.VerifierPath, outcome.Error, outcome.WallSeconds, outcome.ToolCalls)]).ConfigureAwait(false);
    return result.TryGet(TaskCompletionEvaluator.CompletedMetricName, out BooleanMetric? metric)
        ? new BenchRow(task.Id, arm, seed, metric.Value, metric.Reason ?? string.Empty, outcome.WallSeconds, outcome.ToolCalls)
        : new BenchRow(task.Id, arm, seed, null, "the evaluator returned no completion metric", outcome.WallSeconds, outcome.ToolCalls);
  }

  /// <summary>Prints the per-arm summary and the per-task matrix.</summary>
  private static async Task PrintSummaryAsync(List<BenchRow> rows, IReadOnlyList<string> arms)
  {
    await Console.Out.WriteLineAsync().ConfigureAwait(false);
    await Console.Out.WriteLineAsync("arm | passed | rate | mean wall s | mean tool calls").ConfigureAwait(false);
    foreach (string arm in arms)
    {
      List<BenchRow> mine = [.. rows.Where(row => string.Equals(row.Arm, arm, StringComparison.Ordinal))];
      if (mine.Count == 0)
      {
        continue;
      }

      int passed = mine.Count(row => row.Completed == true);
      await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
          $"{arm} | {passed}/{mine.Count} | {100.0 * passed / mine.Count:F0}% | {mine.Average(row => row.WallSeconds):F1} | {mine.Average(row => row.ToolCalls):F1}")).ConfigureAwait(false);
    }

    await Console.Out.WriteLineAsync().ConfigureAwait(false);
    await Console.Out.WriteLineAsync("task | " + string.Join(" | ", arms)).ConfigureAwait(false);
    foreach (string task in rows.Select(row => row.Task).Distinct(StringComparer.Ordinal))
    {
      IEnumerable<string> cells = arms.Select(arm =>
      {
        List<BenchRow> mine = [.. rows.Where(row => string.Equals(row.Task, task, StringComparison.Ordinal)
            && string.Equals(row.Arm, arm, StringComparison.Ordinal))];
        return mine.Count == 0 ? "-" : $"{mine.Count(row => row.Completed == true)}/{mine.Count}";
      });
      await Console.Out.WriteLineAsync($"{task} | {string.Join(" | ", cells)}").ConfigureAwait(false);
    }
  }

  /// <summary>The tasks this run is scoped to: every task, or the ids in
  ///     ETHANG_BENCH_TASKS. An id the set does not carry is refused.</summary>
  private static List<BenchTask> SelectTasks(List<BenchTask> tasks)
  {
    string? raw = Environment.GetEnvironmentVariable(TasksVariable);
    if (string.IsNullOrWhiteSpace(raw))
    {
      return tasks;
    }

    string[] ids = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    string[] unknown = [.. ids.Where(id => !tasks.Any(task => string.Equals(task.Id, id, StringComparison.Ordinal)))];
    return unknown.Length > 0
        ? throw new InvalidOperationException("unknown task id(s): " + string.Join(", ", unknown))
        : [.. tasks.Where(task => ids.Contains(task.Id, StringComparer.Ordinal))];
  }

  /// <summary>The arms to run: every arm, or the names in ETHANG_BENCH_ARMS.</summary>
  private static IReadOnlyList<string> ResolveArms()
  {
    string? raw = Environment.GetEnvironmentVariable(ArmsVariable);
    if (string.IsNullOrWhiteSpace(raw))
    {
      return BenchArms.All;
    }

    string[] arms = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    string[] unknown = [.. arms.Where(arm => !BenchArms.All.Contains(arm, StringComparer.Ordinal))];
    return unknown.Length > 0
        ? throw new InvalidOperationException($"unknown arm(s): {string.Join(", ", unknown)}. Known arms: {string.Join(", ", BenchArms.All)}.")
        : arms;
  }

  /// <summary>The seeds to run: 1, or the comma-separated integers in ETHANG_BENCH_SEEDS.</summary>
  private static List<int> ResolveSeeds()
  {
    string? raw = Environment.GetEnvironmentVariable(SeedsVariable);
    if (string.IsNullOrWhiteSpace(raw))
    {
      return [1];
    }

    List<int> seeds = [];
    foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
      if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seed))
      {
        throw new InvalidOperationException($"seed '{part}' is not an integer");
      }

      seeds.Add(seed);
    }

    return seeds.Count == 0 ? [1] : seeds;
  }

  /// <summary>The sampling temperature every arm shares.</summary>
  private static float ResolveTemperature() =>
      float.TryParse(Environment.GetEnvironmentVariable(TemperatureVariable), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
          ? parsed
          : DefaultTemperature;

  /// <summary>The per-run deadline in seconds.</summary>
  private static int ResolveBudgetSeconds() =>
      int.TryParse(Environment.GetEnvironmentVariable(BudgetVariable), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0
          ? parsed
          : DefaultBudgetSeconds;

  /// <summary>The invocation checks: the tasks root exists, the server address parses, and the
  ///     model under test is named. Returns the refusal text, or null when valid.</summary>
  private static string? ValidateInvocation(string tasksRoot, string baseUrl) =>
      !Directory.Exists(tasksRoot)
          ? $"tasks root not found: '{tasksRoot}'"
          : AddressRefusal(baseUrl) ?? ModelRefusal();

  private static string? AddressRefusal(string baseUrl) =>
      LocalServerConfiguration.TryParse(baseUrl, out _, out string? error)
          ? null
          : $"local server address refused: {error}";

  private static string? ModelRefusal() =>
      string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ModelVariable))
          ? $"the bench needs the {ModelVariable} environment variable naming the model under test"
          : null;

  private static async Task PrintUsage()
  {
    await Console.Out.WriteLineAsync("usage: dotnet run --project tools/eThangAgent.Evals -- bench <tasksRoot> <baseUrl> <resultsRoot>").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  tasksRoot      directory holding one subdirectory per task").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  baseUrl        the local model server's address, e.g. http://127.0.0.1:9931").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  resultsRoot    directory the reporting store writes results into").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  model          {ModelVariable} environment variable (REQUIRED)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  arms           {ArmsVariable} comma-separated: {string.Join(",", BenchArms.All)} (default: all)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  seeds          {SeedsVariable} comma-separated integers (default: 1)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  tasks          {TasksVariable} comma-separated task ids (default: every task)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  temperature    {TemperatureVariable} sampling temperature every arm shares (default {DefaultTemperature})").ConfigureAwait(false);
    await Console.Out.WriteLineAsync($"  budget         {BudgetVariable} seconds per run (default {DefaultBudgetSeconds})").ConfigureAwait(false);
  }
}

/// <summary>One benchmark run's row: the task, the arm, the seed, whether the verifier passed,
///     its reason, and the run's cost side.</summary>
/// <param name="Task">The task's identifier.</param>
/// <param name="Arm">The arm's name.</param>
/// <param name="Seed">The sampling seed.</param>
/// <param name="Completed">Whether the verifier passed, or null when unscored.</param>
/// <param name="Reason">The verifier's reason.</param>
/// <param name="WallSeconds">How long the run took.</param>
/// <param name="ToolCalls">How many tool calls the run made.</param>
internal sealed record BenchRow(string Task, string Arm, int Seed, bool? Completed, string Reason, double WallSeconds, int ToolCalls)
{
  /// <summary>The one-line console table row.</summary>
  public string SummaryLine => string.Create(CultureInfo.InvariantCulture,
      $"{Task} | {Arm} | seed {Seed} | {Verdict} | {WallSeconds:F1}s | {ToolCalls} calls | {Reason}");

  private string Verdict => Completed switch
  {
    true => "PASS",
    false => "fail",
    _ => "unscored",
  };
}
