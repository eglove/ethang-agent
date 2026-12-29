using System.Text;

namespace eThangAgent.Evals;

/// <summary>The headless eval runner: two suites over one local model server, scored with
///     Microsoft.Extensions.AI.Evaluation and written to a reporting store.
///     <para><c>skill-activation</c> scores whether a prompt activates the skill it expects.
///     <c>bench</c> runs tasks under three levels of harness and scores whether each was
///     completed. The provider is the Local server provider and nothing else: the address is
///     an argument, the model under test is ETHANG_EVAL_MODEL, and no credential is read.</para></summary>
internal static class Program
{
  private const int UsageExitCode = 2;

  /// <summary>Entry point: dispatches to the suite named by the first argument.</summary>
  /// <param name="args">The suite name followed by that suite's arguments.</param>
  public static async Task<int> Main(string[] args)
  {
    ArgumentNullException.ThrowIfNull(args);
    Console.OutputEncoding = Encoding.UTF8;
    if (args.Length == 0)
    {
      await PrintUsage().ConfigureAwait(false);
      return UsageExitCode;
    }

    string[] rest = args[1..];
    return args[0] switch
    {
      "skill-activation" => await SkillActivationSuite.RunAsync(rest).ConfigureAwait(false),
      "tool-search" => await ToolSearchSuite.RunAsync(rest).ConfigureAwait(false),
      "bench" => await BenchSuite.RunAsync(rest).ConfigureAwait(false),
      "bench-arm" => await BenchArmRunner.RunAsync(rest).ConfigureAwait(false),
      _ => await Refuse(args[0]).ConfigureAwait(false),
    };
  }

  private static async Task<int> Refuse(string suite)
  {
    await Console.Error.WriteLineAsync($"unknown suite '{suite}'").ConfigureAwait(false);
    await PrintUsage().ConfigureAwait(false);
    return UsageExitCode;
  }

  private static async Task PrintUsage()
  {
    await Console.Out.WriteLineAsync("eThangAgent.Evals - headless eval runner against a local model server").ConfigureAwait(false);
    await Console.Out.WriteLineAsync().ConfigureAwait(false);
    await Console.Out.WriteLineAsync("usage: dotnet run --project tools/eThangAgent.Evals -- <suite> <arguments>").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  skill-activation <workspaceRoot> <baseUrl> <resultsRoot>").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  tool-search      <workspaceRoot> <baseUrl> <resultsRoot>").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  bench            <tasksRoot> <baseUrl> <resultsRoot>").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  bench-arm        run one arm inside the isolation (started by bench, never by hand)").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  baseUrl        the local model server's address, e.g. http://127.0.0.1:9931").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  resultsRoot    directory the reporting store writes results into").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("  model          ETHANG_EVAL_MODEL environment variable (REQUIRED: the harness never substitutes a model)").ConfigureAwait(false);
  }
}
