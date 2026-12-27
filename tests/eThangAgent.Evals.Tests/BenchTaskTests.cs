namespace eThangAgent.Evals.Tests;

/// <summary>The task fixtures: every task loads, carries a prompt and a verifier, and seeds a
///     workspace with the files its verifier reads.</summary>
public class BenchTaskTests
{
  private static string TasksRoot()
  {
    DirectoryInfo? directory = new(AppContext.BaseDirectory);
    while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "tools", "eThangAgent.Evals", "tasks")))
    {
      directory = directory.Parent;
    }

    Assert.NotNull(directory);
    return Path.Combine(directory.FullName, "tools", "eThangAgent.Evals", "tasks");
  }

  [Fact]
  public void EveryTask_LoadsWithAPromptAndAVerifier()
  {
    List<BenchTask> tasks = BenchTask.LoadAll(TasksRoot());

    Assert.NotEmpty(tasks);
    foreach (BenchTask task in tasks)
    {
      Assert.False(string.IsNullOrWhiteSpace(task.Prompt));
      Assert.True(File.Exists(task.VerifierPath), $"missing verifier for {task.Id}: {task.VerifierPath}");
      Assert.True(task.BudgetSeconds > 0);
    }
  }

  [Fact]
  public void SeedingATask_CopiesItsWorkspace()
  {
    string root = Path.Combine(Path.GetTempPath(), "bench-seed-" + Guid.NewGuid().ToString("N"));
    try
    {
      BenchTask task = BenchTask.LoadAll(TasksRoot()).First(t => t.Id == "fix-slug");
      string workspace = Path.Combine(root, "workspace");
      task.Seed(workspace);

      Assert.True(File.Exists(Path.Combine(workspace, "slug.py")));
    }
    finally
    {
      if (Directory.Exists(root))
      {
        Directory.Delete(root, recursive: true);
      }
    }
  }
}
