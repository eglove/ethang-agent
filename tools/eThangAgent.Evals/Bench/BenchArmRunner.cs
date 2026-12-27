using System.Globalization;
using System.Text.Json;
using eThangAgent.Composition;
using eThangAgent.Storage.ACL;

namespace eThangAgent.Evals;

/// <summary>The child process one arm runs in: it runs the arm in the workspace it is given and
///     writes its cost side to the outcome file the parent reads.
///     <para>Usage: eThangAgent.Evals bench-arm &lt;arm&gt; &lt;workspace&gt; &lt;baseUrl&gt; &lt;model&gt;
///     &lt;temperature&gt; &lt;seed&gt; &lt;budgetSeconds&gt; &lt;outcomePath&gt;</para></summary>
internal static class BenchArmRunner
{
  private const int UsageExitCode = 2;
  private const string EvalDatabaseFileName = "evals.db";
  private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

  /// <summary>Runs the arm named by the first argument and writes the outcome file.</summary>
  /// <param name="args">arm, workspace, baseUrl, model, temperature, seed, budgetSeconds, outcomePath.</param>
  public static async Task<int> RunAsync(string[] args)
  {
    if (args.Length != 8)
    {
      await Console.Error.WriteLineAsync("usage: bench-arm <arm> <workspace> <baseUrl> <model> <temperature> <seed> <budgetSeconds> <outcomePath>").ConfigureAwait(false);
      return UsageExitCode;
    }

    string arm = args[0];
    string workspace = args[1];
    string baseUrl = args[2];
    string model = args[3];
    float temperature = float.Parse(args[4], CultureInfo.InvariantCulture);
    int seed = int.Parse(args[5], CultureInfo.InvariantCulture);
    int budgetSeconds = int.Parse(args[6], CultureInfo.InvariantCulture);
    string outcomePath = args[7];

    string databasePath = Path.Combine(AppContext.BaseDirectory, EvalDatabaseFileName);
    EvalNaming.DeleteStaleDatabase(databasePath);
    AppDatabase database = new(databasePath);
    AgentSettings settings = (await AgentSettingsLoader.LoadAsync(new SqliteAppPreferenceStore(database)).ConfigureAwait(false))
        .WithLocalServer(baseUrl);
    BenchRun run = new(baseUrl, model, temperature, seed, budgetSeconds);
    ArmOutcome outcome = await BenchArms.RunAsync(arm, PromptOf(workspace), workspace, settings, database, run).ConfigureAwait(false);
    await File.WriteAllTextAsync(outcomePath, JsonSerializer.Serialize(outcome, Json)).ConfigureAwait(false);
    return 0;
  }

  /// <summary>The task's prompt, read from the file the parent wrote beside the workspace.</summary>
  private static string PromptOf(string workspace) =>
      File.ReadAllText(Path.Combine(Path.GetDirectoryName(workspace)!, "prompt.txt"));
}
