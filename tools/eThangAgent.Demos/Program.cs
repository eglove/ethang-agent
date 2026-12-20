using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Demos;

/// <summary>Materializes a demo workspace and renders the screenshots the docs site shows.
///     <para>A demo in the repository is plain files: the workspace UI, the workflow scripts
///     and the project they act on. Materializing copies one into a throwaway directory,
///     makes it a git repository with history and a working tree, and seeds the workflow
///     journal its <c>seed.json</c> declares - so the demo opens and screenshots with no
///     provider key.</para></summary>
internal static class Program
{
  public static async Task<int> Main(string[] args)
  {
    ArgumentNullException.ThrowIfNull(args);
    if (args.Length < 3)
    {
      await Console.Error.WriteLineAsync("usage: eThangAgent.Demos materialize <demo> <target>").ConfigureAwait(false);
      await Console.Error.WriteLineAsync("       eThangAgent.Demos shot <target> <png> [view]").ConfigureAwait(false);
      return 1;
    }

    if (string.Equals(args[0], "materialize", StringComparison.Ordinal))
    {
      await MaterializeAsync(args[1], args[2]).ConfigureAwait(false);
      return 0;
    }

    if (string.Equals(args[0], "shot", StringComparison.Ordinal))
    {
      Shots.Run(args[1], args[2], args.Length > 3 ? args[3] : "ui",
          args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 0,
          args.Length > 5 ? args[5] : null);
      return 0;
    }

    await Console.Error.WriteLineAsync($"unknown command '{args[0]}'.").ConfigureAwait(false);
    return 1;
  }

  /// <summary>Copies one demo into <paramref name="target"/>, makes it a git repository
  ///     with a working tree, and seeds the workflow journal its seed file declares.
  ///     </summary>
  private static async Task MaterializeAsync(string demo, string target)
  {
    string source = Path.GetFullPath(demo);
    if (!Directory.Exists(source))
    {
      throw new DirectoryNotFoundException($"no demo at '{source}'.");
    }

    string root = Path.GetFullPath(target);
    DeleteTree(root);

    CopyTree(source, root);
    await GitAsync(root, "init", "-b", "main").ConfigureAwait(false);
    await GitAsync(root, "config", "user.email", "demo@example.com").ConfigureAwait(false);
    await GitAsync(root, "config", "user.name", "Acme Release Bot").ConfigureAwait(false);
    await GitAsync(root, "add", "-A").ConfigureAwait(false);
    await GitAsync(root, "commit", "-m", "Import the demo workspace").ConfigureAwait(false);

    await DirtyAsync(root).ConfigureAwait(false);
    await SeedAsync(root, source, Path.GetFileName(source)).ConfigureAwait(false);
    await Console.Out.WriteLineAsync(root).ConfigureAwait(false);
  }

  /// <summary>Leaves a working tree the Git view and the panels can report on: one edited
  ///     file and one new one.</summary>
  private static async Task DirtyAsync(string root)
  {
    string? edited = Directory
        .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
        .Where(path => !path.Contains(Path.DirectorySeparatorChar + ".ethang" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        .OrderBy(path => path, StringComparer.Ordinal)
        .FirstOrDefault();
    if (edited is not null)
    {
      string text = await File.ReadAllTextAsync(edited).ConfigureAwait(false);
      await File.WriteAllTextAsync(edited,
          text.Replace("MidpointRounding.AwayFromZero", "MidpointRounding.ToEven",
              StringComparison.Ordinal) + "\n// Reviewed for the next release.\n").ConfigureAwait(false);
    }

    await File.WriteAllTextAsync(Path.Combine(root, "RELEASE-NOTES.md"),
        "# Next release\n\n- Reviewed and ready to cut.\n").ConfigureAwait(false);
  }

  /// <summary>Records the demo's workflow and one completed run in the app database, so the
  ///     panels and the Workflows view have a journal to read with no model called.</summary>
  private static async Task SeedAsync(string root, string source, string demo)
  {
    string seedPath = Path.Combine(source, "seed.json");
    string workflows = Path.Combine(root, "workflows");
    string? scriptPath = Directory.Exists(workflows)
        ? Directory.EnumerateFiles(workflows, "*.cs").OrderBy(name => name, StringComparer.Ordinal).FirstOrDefault()
        : null;
    if (!File.Exists(seedPath) || scriptPath is null)
    {
      return;
    }

    string workspaceId = WorkspaceIdentity.For(root);
    SqliteWorkflowStore store = new(new AppDatabase(), workspaceId);
    await ClearAsync(store).ConfigureAwait(false);
    Seed seed = JsonSerializer.Deserialize<Seed>(
        await File.ReadAllTextAsync(seedPath).ConfigureAwait(false), SeedJson)
        ?? throw new InvalidOperationException($"the seed file for '{demo}' is empty.");

    DateTimeOffset now = DateTimeOffset.UtcNow;
    WorkflowDefinition created = await CreateDefinitionAsync(store, scriptPath, seed, now)
        .ConfigureAwait(false);
    WorkflowRun run = await CreateRunAsync(store, created).ConfigureAwait(false);
    await RecordStepsAsync(store, run.Id, seed, now).ConfigureAwait(false);

    Result<WorkflowRun> finished = await store.UpdateRunAsync(
        run.Start(now).SetStatus(WorkflowRunStatus.Completed, now)).ConfigureAwait(false);
    if (!finished.IsSuccess)
    {
      throw new InvalidOperationException("run: " + finished.Error.Message);
    }

    await Console.Out.WriteLineAsync("seeded workflow #"
        + created.Id.ToString(CultureInfo.InvariantCulture) + " run #"
        + run.Id.ToString(CultureInfo.InvariantCulture) + " for " + workspaceId)
        .ConfigureAwait(false);
  }

  /// <summary>How a demo's seed file is read: its keys are lowercase, the record's are not.
  ///     </summary>
  private static readonly JsonSerializerOptions SeedJson =
      new() { PropertyNameCaseInsensitive = true };

  /// <summary>Removes every definition this workspace already holds, so materializing the
  ///     same demo twice leaves one workflow and one run rather than a growing pile.</summary>
  private static async Task ClearAsync(SqliteWorkflowStore store)
  {
    Result<WorkflowCatalog> catalog = await store.ListAsync(null).ConfigureAwait(false);
    if (!catalog.IsSuccess)
    {
      return;
    }

    foreach (WorkflowDefinition existing in catalog.Value.Workflows)
    {
      _ = await store.DeleteAsync(existing.Id).ConfigureAwait(false);
    }
  }

  /// <summary>Saves the demo's workflow definition from its script file.</summary>
  private static async Task<WorkflowDefinition> CreateDefinitionAsync(SqliteWorkflowStore store,
      string scriptPath, Seed seed, DateTimeOffset now)
  {
    string script = await File.ReadAllTextAsync(scriptPath).ConfigureAwait(false);
    WorkflowDefinition draft = WorkflowDefinition.New(
        Path.GetFileNameWithoutExtension(scriptPath), script, seed.Description, null, null, now)
        with
    { ScriptPath = scriptPath };
    Result<WorkflowDefinition> created = await store.CreateAsync(draft).ConfigureAwait(false);
    return created.IsSuccess
        ? created.Value
        : throw new InvalidOperationException("workflow: " + created.Error.Message);
  }

  /// <summary>Creates the one run the demo's journal belongs to.</summary>
  private static async Task<WorkflowRun> CreateRunAsync(SqliteWorkflowStore store,
      WorkflowDefinition definition)
  {
    Result<WorkflowRun> run = await store.CreateRunAsync(
        WorkflowRun.New(definition.Id, definition.Version, null)).ConfigureAwait(false);
    return run.IsSuccess
        ? run.Value
        : throw new InvalidOperationException("run: " + run.Error.Message);
  }

  /// <summary>Records every call the seed file declares as a settled step.</summary>
  private static async Task RecordStepsAsync(SqliteWorkflowStore store, int runId, Seed seed,
      DateTimeOffset now)
  {
    foreach (SeedStep step in seed.Steps)
    {
      WorkflowStepKind kind = Enum.Parse<WorkflowStepKind>(step.Kind, ignoreCase: true);
      string detail = step.Detail ?? step.Id;
      Result<WorkflowStepState> recorded = await store.RecordStepAsync(runId,
          WorkflowStepState.Checked(step.Id, kind, WorkflowNodeStatus.Succeeded,
              "\"" + detail + "\"", now, now, detail)).ConfigureAwait(false);
      if (!recorded.IsSuccess)
      {
        throw new InvalidOperationException("step: " + recorded.Error.Message);
      }
    }
  }

  /// <summary>Removes a previous materialization. Git marks its object files read-only, so
  ///     the attributes are cleared first: a plain recursive delete refuses them.</summary>
  private static void DeleteTree(string root)
  {
    if (!Directory.Exists(root))
    {
      return;
    }

    foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
    {
      File.SetAttributes(file, FileAttributes.Normal);
    }

    Directory.Delete(root, recursive: true);
  }

  private static void CopyTree(string source, string target)
  {
    _ = Directory.CreateDirectory(target);
    foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
      if (string.Equals(Path.GetFileName(file), "seed.json", StringComparison.OrdinalIgnoreCase))
      {
        continue;
      }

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

  /// <summary>What a demo's seed file declares: the run's description and the calls it
  ///     settled.</summary>
#pragma warning disable CA1812 // deserialized by reflection, never constructed in code
  private sealed record Seed(string? Description, IReadOnlyList<SeedStep> Steps);

  /// <summary>One recorded call in a demo's seeded run.</summary>
  private sealed record SeedStep(string Id, string Kind, string? Detail);
#pragma warning restore CA1812
}
