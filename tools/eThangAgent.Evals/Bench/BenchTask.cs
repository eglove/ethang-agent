using System.Text.Json;

namespace eThangAgent.Evals;

/// <summary>One benchmark task: the prompt, the verifier that decides whether it was completed,
///     and the workspace it starts from.</summary>
/// <param name="Id">The task's stable identifier.</param>
/// <param name="Prompt">The user message the arm is sent.</param>
/// <param name="Category">What the task exercises.</param>
/// <param name="Verifier">The verifier script's file name inside the task directory.</param>
/// <param name="BudgetSeconds">The per-run deadline.</param>
/// <param name="TaskDirectory">The task's directory.</param>
internal sealed record BenchTask(string Id, string Prompt, string Category, string Verifier, int BudgetSeconds, string TaskDirectory)
{
  private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

  /// <summary>The verifier script's path.</summary>
  public string VerifierPath => Path.Combine(TaskDirectory, Verifier);

  /// <summary>Every task under <paramref name="tasksRoot"/>, in directory order. A directory
  ///     without a task.json is not a task.</summary>
  /// <param name="tasksRoot">The directory holding one subdirectory per task.</param>
  public static List<BenchTask> LoadAll(string tasksRoot)
  {
    List<BenchTask> tasks = [];
    foreach (string directory in Directory.GetDirectories(tasksRoot).OrderBy(d => d, StringComparer.Ordinal))
    {
      string definition = Path.Combine(directory, "task.json");
      if (!File.Exists(definition))
      {
        continue;
      }

      TaskFile? file = JsonSerializer.Deserialize<TaskFile>(File.ReadAllText(definition), Options);
      if (file is null || string.IsNullOrWhiteSpace(file.Id) || string.IsNullOrWhiteSpace(file.Prompt))
      {
        throw new InvalidOperationException($"task definition is incomplete: {definition}");
      }

      tasks.Add(new BenchTask(file.Id, file.Prompt, file.Category ?? "uncategorised", file.Verifier ?? "verify.ps1",
          file.BudgetSeconds > 0 ? file.BudgetSeconds : 600, directory));
    }

    return tasks;
  }

  /// <summary>The deadline for a task's own seed script.</summary>
  private const int SeedTimeoutSeconds = 300;

  /// <summary>Seeds the task's workspace: copies the starting files, then runs the task's own
  ///     <c>seed.ps1</c> when it has one, so a task whose workspace is mostly generated noise
  ///     keeps the repository small. A seed script that fails aborts the run, because a task
  ///     that starts from a half-built workspace would score the wrong thing.</summary>
  /// <param name="workspacePath">The fresh workspace directory to seed.</param>
  public async Task SeedAsync(string workspacePath)
  {
    Seed(workspacePath);
    string seedScript = Path.Combine(TaskDirectory, "seed.ps1");
    if (!File.Exists(seedScript))
    {
      return;
    }

    (bool ok, string output) = await PowerShellScript.RunAsync(seedScript, workspacePath, SeedTimeoutSeconds).ConfigureAwait(false);
    if (!ok)
    {
      throw new InvalidOperationException($"the seed script failed: {output}");
    }
  }

  /// <summary>Copies the task's starting workspace into <paramref name="workspacePath"/>, which
  ///     must not exist yet.</summary>
  /// <param name="workspacePath">The fresh workspace directory to seed.</param>
  public void Seed(string workspacePath)
  {
    string source = Path.Combine(TaskDirectory, "workspace");
    _ = Directory.CreateDirectory(workspacePath);
    foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
      string target = Path.Combine(workspacePath, Path.GetRelativePath(source, file));
      _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Copy(file, target, overwrite: true);
    }
  }

  /// <summary>The task.json shape.</summary>
  private sealed record TaskFile(string? Id, string? Prompt, string? Category, string? Verifier, int BudgetSeconds);
}
