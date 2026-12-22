using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>The workspace's GitHub Actions runs, read straight from the gh CLI.
///     <para>THIS IS THE WORKSPACE'S OWN CODE, NOT A HARNESS SEAM. The desktop hands a
///     workspace UI the workspace's own rights, so this panel shells out to gh itself the
///     way the workspace's workflow scripts do. A workspace without gh, or with no GitHub
///     remote, shows the reason gh gave instead of an empty card.</para></summary>
internal static class Ci
{
  /// <summary>The repository the workspace's origin resolves to.</summary>
  internal sealed record Repository(string NameWithOwner, string Selector);

  /// <summary>One CI run.</summary>
  internal sealed record Run(long Id, string WorkflowName, string HeadSha, string Status,
      string? Conclusion, string Url)
  {
    public bool IsCompleted => string.Equals(Status, "completed", StringComparison.OrdinalIgnoreCase);

    public bool IsSuccess => IsCompleted
        && string.Equals(Conclusion, "success", StringComparison.OrdinalIgnoreCase);

    public string Outcome => IsCompleted ? Conclusion ?? "completed" : Status;
  }

  /// <summary>One job of a run.</summary>
  internal sealed record Job(string Name, string Status, string? Conclusion)
  {
    public bool IsFailed => string.Equals(Conclusion, "failure", StringComparison.OrdinalIgnoreCase);

    public string Outcome => Conclusion ?? Status;
  }

  /// <summary>A read's answer: a value, or the reason there is none.</summary>
  internal sealed record Answer<T>(T? Value, string? Error)
  {
    public bool IsSuccess => Error is null;
  }

  private const string RunFields =
      "databaseId,workflowName,headSha,status,conclusion,url,createdAt";

  /// <summary>Names the repository the workspace's origin points at, or says why it cannot.
  ///     </summary>
  internal static async Task<Answer<Repository>> ProbeAsync(string workspace, CancellationToken ct)
  {
    CliRun auth = await RunAsync("gh", ["auth", "status", "--json", "hosts"], workspace, ct);
    if (auth.Missing)
    {
      return new Answer<Repository>(null, "gh is not installed, so this panel has no CI source.");
    }

    IReadOnlyList<string> hosts = auth.ExitCode == 0 ? AuthenticatedHosts(auth.StdOut) : [];
    if (hosts.Count == 0)
    {
      string said = auth.StdErr.Trim();
      return new Answer<Repository>(null, said.Length > 0
          ? said
          : "No GitHub host is authenticated. Run 'gh auth login'.");
    }

    CliRun remote = await RunAsync("git", ["-C", workspace, "remote", "get-url", "origin"], workspace, ct);
    if (remote.ExitCode != 0 || !TryParseRemote(remote.StdOut.Trim(), out string host, out string ownerRepo))
    {
      return new Answer<Repository>(null, "This workspace's origin is not a GitHub remote.");
    }

    if (!hosts.Contains(host, StringComparer.OrdinalIgnoreCase))
    {
      return new Answer<Repository>(null,
          "The workspace's origin is on '" + host + "', which gh is not authenticated for.");
    }

    string selector = host == "github.com" ? ownerRepo : host + "/" + ownerRepo;
    CliRun view = await RunAsync("gh", ["repo", "view", selector, "--json", "nameWithOwner"], workspace, ct);
    if (view.ExitCode != 0)
    {
      return new Answer<Repository>(null, view.StdErr.Trim().Length > 0
          ? view.StdErr.Trim()
          : "gh could not resolve the repository.");
    }

    return new Answer<Repository>(new Repository(ReadString(view.StdOut, "nameWithOwner") ?? ownerRepo, selector), null);
  }

  /// <summary>The most recent runs, newest first, optionally narrowed to one commit.</summary>
  internal static async Task<Answer<IReadOnlyList<Run>>> ListRunsAsync(string workspace,
      string selector, string? headSha, int limit, CancellationToken ct)
  {
    List<string> args =
    [
      "run", "list", "--repo", selector, "--limit", limit.ToString(CultureInfo.InvariantCulture),
      "--json", RunFields,
    ];
    if (!string.IsNullOrWhiteSpace(headSha))
    {
      args.Add("--commit");
      args.Add(headSha);
    }

    CliRun run = await RunAsync("gh", [.. args], workspace, ct);
    if (run.Missing)
    {
      return new Answer<IReadOnlyList<Run>>(null, "gh is not installed.");
    }

    if (run.ExitCode != 0)
    {
      return new Answer<IReadOnlyList<Run>>(null, run.StdErr.Trim().Length > 0
          ? run.StdErr.Trim()
          : "gh exited " + run.ExitCode.ToString(CultureInfo.InvariantCulture) + ".");
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(run.StdOut);
      List<Run> runs = [];
      foreach (JsonElement element in document.RootElement.EnumerateArray())
      {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("databaseId", out JsonElement id)
            || !id.TryGetInt64(out long runId))
        {
          continue;
        }

        runs.Add(new Run(
            runId,
            ReadString(element, "workflowName") ?? "(unnamed workflow)",
            ReadString(element, "headSha") ?? string.Empty,
            ReadString(element, "status") ?? string.Empty,
            ReadString(element, "conclusion"),
            ReadString(element, "url") ?? string.Empty));
      }

      return new Answer<IReadOnlyList<Run>>(runs, null);
    }
    catch (JsonException ex)
    {
      return new Answer<IReadOnlyList<Run>>(null, "gh returned unreadable JSON: " + ex.Message);
    }
  }

  /// <summary>One run's jobs.</summary>
  internal static async Task<Answer<IReadOnlyList<Job>>> ListJobsAsync(string workspace,
      string selector, long runId, CancellationToken ct)
  {
    CliRun run = await RunAsync("gh",
        ["run", "view", runId.ToString(CultureInfo.InvariantCulture), "--repo", selector, "--json", "jobs"],
        workspace, ct);
    if (run.Missing)
    {
      return new Answer<IReadOnlyList<Job>>(null, "gh is not installed.");
    }

    if (run.ExitCode != 0)
    {
      return new Answer<IReadOnlyList<Job>>(null, run.StdErr.Trim().Length > 0
          ? run.StdErr.Trim()
          : "gh exited " + run.ExitCode.ToString(CultureInfo.InvariantCulture) + ".");
    }

    try
    {
      using JsonDocument document = JsonDocument.Parse(run.StdOut);
      if (!document.RootElement.TryGetProperty("jobs", out JsonElement jobs)
          || jobs.ValueKind != JsonValueKind.Array)
      {
        return new Answer<IReadOnlyList<Job>>(null, "gh run view returned no jobs array.");
      }

      List<Job> parsed = [];
      foreach (JsonElement element in jobs.EnumerateArray())
      {
        if (element.ValueKind != JsonValueKind.Object)
        {
          continue;
        }

        parsed.Add(new Job(
            ReadString(element, "name") ?? "(unnamed job)",
            ReadString(element, "status") ?? string.Empty,
            ReadString(element, "conclusion")));
      }

      return new Answer<IReadOnlyList<Job>>(parsed, null);
    }
    catch (JsonException ex)
    {
      return new Answer<IReadOnlyList<Job>>(null, "gh returned unreadable JSON: " + ex.Message);
    }
  }

  private sealed record CliRun(int ExitCode, string StdOut, string StdErr, bool Missing);

  /// <summary>Runs one program with no shell intermediary, stdin closed, and a bounded wait.
  ///     </summary>
  private static async Task<CliRun> RunAsync(string exe, string[] args, string workspace,
      CancellationToken ct)
  {
    ProcessStartInfo start = new(exe)
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      RedirectStandardInput = true,
      UseShellExecute = false,
      CreateNoWindow = true,
      StandardOutputEncoding = Encoding.UTF8,
      StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (string arg in args)
    {
      start.ArgumentList.Add(arg);
    }

    using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
    bound.CancelAfter(TimeSpan.FromSeconds(30));
    try
    {
      using Process process = Process.Start(start)!;
      process.StandardInput.Close();
      Task<string> errorTask = process.StandardError.ReadToEndAsync(bound.Token);
      string stdout = await process.StandardOutput.ReadToEndAsync(bound.Token);
      string stderr = await errorTask;
      await process.WaitForExitAsync(bound.Token);
      return new CliRun(process.ExitCode, stdout, stderr, false);
    }
    catch (System.ComponentModel.Win32Exception)
    {
      return new CliRun(-1, string.Empty, exe + " could not be started.", true);
    }
    catch (OperationCanceledException)
    {
      return new CliRun(-1, string.Empty, exe + " did not answer within 30 seconds.", false);
    }
  }

  /// <summary>The hosts gh reports an authenticated profile for.</summary>
  private static IReadOnlyList<string> AuthenticatedHosts(string json)
  {
    try
    {
      using JsonDocument document = JsonDocument.Parse(json);
      if (!document.RootElement.TryGetProperty("hosts", out JsonElement hosts)
          || hosts.ValueKind != JsonValueKind.Object)
      {
        return [];
      }

      List<string> authenticated = [];
      foreach (JsonProperty host in hosts.EnumerateObject())
      {
        if (host.Value.ValueKind != JsonValueKind.Array)
        {
          continue;
        }

        bool usable = host.Value.EnumerateArray().Any(profile =>
            profile.ValueKind == JsonValueKind.Object
            && string.Equals(ReadString(profile, "state"), "success", StringComparison.OrdinalIgnoreCase));
        if (usable)
        {
          authenticated.Add(host.Name);
        }
      }

      return authenticated;
    }
    catch (JsonException)
    {
      return [];
    }
  }

  /// <summary>Parses a git remote URL into its host and owner/name pair.</summary>
  private static bool TryParseRemote(string remote, out string host, out string ownerRepo)
  {
    host = string.Empty;
    ownerRepo = string.Empty;
    if (string.IsNullOrWhiteSpace(remote))
    {
      return false;
    }

    string text = remote.Trim();
    string path;
    int scheme = text.IndexOf("://", StringComparison.Ordinal);
    if (scheme > 0)
    {
      if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) || uri.Host.Length == 0)
      {
        return false;
      }

      host = uri.Host;
      path = uri.AbsolutePath;
    }
    else
    {
      int at = text.IndexOf('@', StringComparison.Ordinal);
      int colon = text.IndexOf(':', at + 1, StringComparison.Ordinal);
      if (colon <= at + 1)
      {
        return false;
      }

      host = text[(at + 1)..colon];
      path = text[(colon + 1)..];
    }

    string trimmed = path.Trim('/');
    if (trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
    {
      trimmed = trimmed[..^4];
    }

    string[] segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
    if (host.Length == 0 || segments.Length != 2)
    {
      return false;
    }

    ownerRepo = segments[0] + "/" + segments[1];
    return true;
  }

  private static string? ReadString(string json, string name)
  {
    using JsonDocument document = JsonDocument.Parse(json);
    return ReadString(document.RootElement, name);
  }

  private static string? ReadString(JsonElement element, string name) =>
      element.ValueKind == JsonValueKind.Object
      && element.TryGetProperty(name, out JsonElement value)
      && value.ValueKind == JsonValueKind.String
          ? value.GetString()
          : null;
}
