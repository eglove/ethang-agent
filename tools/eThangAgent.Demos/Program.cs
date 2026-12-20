using System.Diagnostics;
using System.Globalization;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Demos;

/// <summary>Materializes a demo workspace and renders the screenshots the docs site shows.
///     <para>A demo in the repository is plain files: the workspace UI, the workflow scripts
///     and the project they act on. Materializing copies one into a throwaway directory,
///     makes it a git repository with history and a working tree, and seeds the workflow
///     journal the panel reads - so the demo opens and screenshots with no provider key.
///     </para></summary>
internal static class Program
{
  public static async Task<int> Main(string[] args)
  {
    ArgumentNullException.ThrowIfNull(args);
    if (args.Length < 3)
    {
      await Console.Error.WriteLineAsync("usage: eThangAgent.Demos materialize <demo> <target>").ConfigureAwait(false);
      await Console.Error.WriteLineAsync("       eThangAgent.Demos shot <target> <outputDirectory>").ConfigureAwait(false);
      return 1;
    }

    if (string.Equals(args[0], "materialize", StringComparison.Ordinal))
    {
      await MaterializeAsync(args[1], args[2]).ConfigureAwait(false);
      return 0;
    }

    if (string.Equals(args[0], "shot", StringComparison.Ordinal))
    {
      Shots.Run(args[1], args[2]);
      return 0;
    }

    await Console.Error.WriteLineAsync($"unknown command '{args[0]}'.").ConfigureAwait(false);
    return 1;
  }

  /// <summary>Copies one demo into <paramref name="target"/>, makes it a git repository
  ///     with a working tree, and seeds the workflow journal its panel reads.</summary>
  private static async Task MaterializeAsync(string demo, string target)
  {
    string source = Path.GetFullPath(demo);
    if (!Directory.Exists(source))
    {
      throw new DirectoryNotFoundException($"no demo at '{source}'.");
    }

    string root = Path.GetFullPath(target);
    if (Directory.Exists(root))
    {
      Directory.Delete(root, recursive: true);
    }

    CopyTree(source, root);
    await GitAsync(root, "init", "-b", "main").ConfigureAwait(false);
    await GitAsync(root, "config", "user.email", "demo@example.com").ConfigureAwait(false);
    await GitAsync(root, "config", "user.name", "Acme Release Bot").ConfigureAwait(false);
    await GitAsync(root, "add", "-A").ConfigureAwait(false);
    await GitAsync(root, "commit", "-m", "Import the demo workspace").ConfigureAwait(false);

    // A working tree the panel can report on: one edited file and two new ones.
    string invoice = Path.Combine(root, "src", "Acme.Billing", "Invoice.cs");
    if (File.Exists(invoice))
    {
      string text = await File.ReadAllTextAsync(invoice).ConfigureAwait(false);
      await File.WriteAllTextAsync(invoice,
          text.Replace("MidpointRounding.AwayFromZero", "MidpointRounding.ToEven",
              StringComparison.Ordinal)).ConfigureAwait(false);
    }

    await File.WriteAllTextAsync(Path.Combine(root, "src", "Acme.Billing", "Billing.Retry.cs"),
        "namespace Acme.Billing;\n\n/// <summary>Retries a charge the gateway refused.</summary>\n"
        + "public static class Retry\n{\n  public static int Attempts => 3;\n}\n").ConfigureAwait(false);
    await File.WriteAllTextAsync(Path.Combine(root, "RELEASE-NOTES.md"),
        "# 1.4.0\n\n- Retry a refused charge.\n").ConfigureAwait(false);

    await SeedAsync(root, Path.GetFileName(source)).ConfigureAwait(false);
    await Console.Out.WriteLineAsync(root).ConfigureAwait(false);
  }

  /// <summary>Records the demo's workflow and one completed run in the app database, so the
  ///     panel and the Workflows view have a journal to read with no model called.</summary>
  private static async Task SeedAsync(string root, string demo)
  {
    string workspaceId = WorkspaceIdentity.For(root);
    AppDatabase database = new();
    SqliteWorkflowStore store = new(database, workspaceId);

    string scriptPath = Path.Combine(root, "workflows", demo + ".cs");
    if (!File.Exists(scriptPath))
    {
      return;
    }

    string script = await File.ReadAllTextAsync(scriptPath).ConfigureAwait(false);
    DateTimeOffset now = DateTimeOffset.UtcNow;
    WorkflowDefinition draft = WorkflowDefinition.New(
        Path.GetFileNameWithoutExtension(scriptPath), script,
        "Cut a release from main: changelog, land and tag.", null, null, now)
        with
    { ScriptPath = scriptPath };

    Result<WorkflowDefinition> created = await store.CreateAsync(draft).ConfigureAwait(false);
    if (!created.IsSuccess)
    {
      throw new InvalidOperationException("workflow: " + created.Error.Message);
    }

    Result<WorkflowRun> run = await store.CreateRunAsync(
        WorkflowRun.New(created.Value.Id, created.Value.Version, null)).ConfigureAwait(false);
    if (!run.IsSuccess)
    {
      throw new InvalidOperationException("run: " + run.Error.Message);
    }

    (string Id, WorkflowStepKind Kind, string Detail)[] steps =
    [
      ("branch", WorkflowStepKind.Step, "main"),
      ("log", WorkflowStepKind.Step, "12 commits"),
      ("version", WorkflowStepKind.Step, "1.4.0"),
      ("changelog", WorkflowStepKind.Agent, "CHANGELOG.md written"),
      ("land", WorkflowStepKind.Step, "CHANGELOG.md"),
      ("tag", WorkflowStepKind.Step, "v1.4.0"),
    ];

    foreach ((string id, WorkflowStepKind kind, string detail) in steps)
    {
      Result<WorkflowStepState> recorded = await store.RecordStepAsync(run.Value.Id,
          WorkflowStepState.Checked(id, kind, WorkflowNodeStatus.Succeeded,
              "\"" + detail + "\"", now, now, detail)).ConfigureAwait(false);
      if (!recorded.IsSuccess)
      {
        throw new InvalidOperationException("step: " + recorded.Error.Message);
      }
    }

    Result<WorkflowRun> finished = await store.UpdateRunAsync(
        run.Value.Start(now).SetStatus(WorkflowRunStatus.Completed, now)).ConfigureAwait(false);
    if (!finished.IsSuccess)
    {
      throw new InvalidOperationException("run: " + finished.Error.Message);
    }

    await Console.Out.WriteLineAsync("seeded workflow #"
        + created.Value.Id.ToString(CultureInfo.InvariantCulture) + " run #"
        + run.Value.Id.ToString(CultureInfo.InvariantCulture) + " for " + workspaceId)
        .ConfigureAwait(false);
  }

  private static void CopyTree(string source, string target)
  {
    _ = Directory.CreateDirectory(target);
    foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
      string relative = Path.GetRelativePath(source, file);
      string destination = Path.Combine(target, relative);
      _ = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
      File.Copy(file, destination, overwrite: true);
    }
  }

  /// <summary>The git executable, resolved to an absolute path so the command is never
  ///     resolved through the current directory.</summary>
  private static string GitPath()
  {
    string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
    foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
    {
      string candidate = Path.Combine(directory.Trim(), "git.exe");
      if (File.Exists(candidate))
      {
        return candidate;
      }
    }

    throw new InvalidOperationException("git.exe was not found on PATH.");
  }

  private static async Task GitAsync(string root, params string[] arguments)
  {
    ProcessStartInfo start = new(GitPath())
    {
      WorkingDirectory = root,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (string argument in arguments)
    {
      start.ArgumentList.Add(argument);
    }

    using Process process = Process.Start(start)
        ?? throw new InvalidOperationException("git did not start.");
    string error = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
    _ = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
    await process.WaitForExitAsync().ConfigureAwait(false);
    if (process.ExitCode != 0)
    {
      throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error}");
    }
  }
}
