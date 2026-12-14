using System.Diagnostics;
using System.Security.Cryptography;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>A workspace UI server that is listening, and how to reach it.</summary>
/// <param name="PageAddress">The address the page is opened at, token included.</param>
/// <param name="BearerToken">The token every call must present.</param>
/// <param name="Server">What has to be stopped when the workspace closes, or null when the
///     server is not this process's to stop.</param>
internal sealed record WorkspaceUiEndpoint(Uri PageAddress, string BearerToken,
    IAsyncDisposable? Server = null);

/// <summary>Starts the harness's HTTP surface for one workspace, as its own process.
///     <para>THE SERVER IS A SEPARATE PROCESS BECAUSE IT IS AN ASP.NET CORE APP AND THE
///     DESKTOP IS NOT. The desktop's runtime carries no ASP.NET Core, so a listener cannot be
///     hosted inside it - and the API executable already sits beside the desktop with the
///     framework it needs. Spawning it is the same shape the conversation hosts use.</para>
///     <para>THE PORT IS EPHEMERAL AND THE TOKEN IS MINTED PER RUN. The server prints the
///     address it bound; nothing is written down, and closing the workspace kills the process
///     and gives the port back.</para>
///     <para>BOTH PIPES ARE DRAINED FOR THE PROCESS'S WHOLE LIFE. The launcher reads stdout
///     only until the listening line; a server that keeps writing there fills the pipe buffer,
///     and the thread that writes blocks - which parks every request behind it, since the
///     server writes its own diagnostics through the same pipe.</para></summary>
internal static class WorkspaceUiProcess
{
  /// <summary>The executable that serves the harness's HTTP surface.</summary>
  private const string ExecutableName = "eThangAgent.Api.exe";

  /// <summary>The one line the launcher reads out of the server's output.</summary>
  private const string ListeningPrefix = "listening ";

  /// <summary>How many trailing lines of the server's diagnostics the launcher keeps for a
  ///     failure report. Bounded, so a server that keeps writing costs the launcher a fixed
  ///     amount of memory rather than the volume it wrote.</summary>
  private const int DiagnosticsTail = 20;

  /// <summary>Starts a server for one workspace.</summary>
  /// <param name="workspaceRoot">The absolute workspace root whose UI is served.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The running server, or why it could not start.</returns>
  internal static Task<Result<WorkspaceUiEndpoint>> StartAsync(string workspaceRoot,
      CancellationToken ct) => StartAsync(workspaceRoot, databasePath: null, ct);

  /// <summary>Starts a server for one workspace against a named app database.</summary>
  /// <param name="workspaceRoot">The absolute workspace root whose UI is served.</param>
  /// <param name="databasePath">The app database the server opens, or null for the location
  ///     the server resolves for itself.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The running server, or why it could not start.</returns>
  internal static async Task<Result<WorkspaceUiEndpoint>> StartAsync(string workspaceRoot,
      string? databasePath, CancellationToken ct)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

    string executable = Path.Combine(AppContext.BaseDirectory, ExecutableName);
    if (!File.Exists(executable))
    {
      return Result.Failure<WorkspaceUiEndpoint>(new DomainError("UiServerMissing",
          $"the workspace UI server is not installed at '{executable}'."));
    }

    string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    ProcessStartInfo start = new(executable)
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true,
    };

    List<string> arguments = ["--port", "0", "--token", token, "--workspace", workspaceRoot];
    if (databasePath is not null)
    {
      arguments.AddRange(["--database", databasePath]);
    }

    foreach (string argument in arguments)
    {
      start.ArgumentList.Add(argument);
    }

    Process process = new() { StartInfo = start };
    if (!process.Start())
    {
      process.Dispose();
      return Result.Failure<WorkspaceUiEndpoint>(new DomainError("UiServerFailed",
          "the workspace UI server could not be started."));
    }

    // THE DIAGNOSTICS PIPE IS READ FROM THE FIRST BYTE, before the launcher knows whether the
    // server will listen: a server that fails reports why on stderr, and one that fills the
    // pipe while nobody reads it blocks.
    Task<string> complaints = DrainTailAsync(process.StandardError, DiagnosticsTail);

    while (true)
    {
      string? line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
      if (line is null)
      {
        KillQuietly(process);
        string detail = (await complaints.ConfigureAwait(false)).Trim();
        process.Dispose();
        return Result.Failure<WorkspaceUiEndpoint>(new DomainError("UiServerFailed",
            string.IsNullOrEmpty(detail)
                ? "the workspace UI server stopped before it listened."
                : detail));
      }

      if (line.StartsWith(ListeningPrefix, StringComparison.Ordinal)
          && Uri.TryCreate(line[ListeningPrefix.Length..].Trim(), UriKind.Absolute,
              out Uri? address))
      {
        // THE REST OF STDOUT IS READ TO ITS END AND DISCARDED, for as long as the server runs.
        Task<string> output = DrainTailAsync(process.StandardOutput, capacity: 0);

        // Named decision (CA2000): the lifetime is handed to the endpoint, which owns the
        // process and stops it when the workspace closes.
#pragma warning disable CA2000 // the endpoint owns the lifetime it is handed
        return Result.Success(new WorkspaceUiEndpoint(
            new Uri(address, "ui/?token=" + Uri.EscapeDataString(token)), token,
            new ServerLifetime(process, output, complaints)));
#pragma warning restore CA2000
      }
    }
  }

  /// <summary>Reads a pipe to its end, keeping only the last <paramref name="capacity"/>
  ///     lines.</summary>
  /// <param name="reader">The pipe to read.</param>
  /// <param name="capacity">How many trailing lines to keep.</param>
  /// <returns>The kept lines, joined, once the pipe closes.</returns>
  private static async Task<string> DrainTailAsync(StreamReader reader, int capacity)
  {
    Queue<string> tail = new(capacity + 1);
    while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
    {
      tail.Enqueue(line);
      if (tail.Count > capacity)
      {
        _ = tail.Dequeue();
      }
    }

    return string.Join(Environment.NewLine, tail);
  }

  /// <summary>Stops a process that is still running, and says nothing when it is already
  ///     gone.</summary>
  /// <param name="process">The process to stop.</param>
  private static void KillQuietly(Process process)
  {
    try
    {
      if (!process.HasExited)
      {
        process.Kill(entireProcessTree: true);
      }
    }
    catch (InvalidOperationException)
    {
      // The process was already gone: nothing to stop.
    }
  }

  /// <summary>The server process, stopped when the workspace closes.</summary>
  /// <param name="process">The process that was started.</param>
  /// <param name="output">The reader draining the server's standard output.</param>
  /// <param name="complaints">The reader draining the server's standard error.</param>
  private sealed class ServerLifetime(Process process, Task<string> output,
      Task<string> complaints)
      : IAsyncDisposable
  {
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
      KillQuietly(process);

      // THE DRAINS END AT THE PIPES' CLOSE, which the kill causes: awaiting them here reads
      // what they held instead of leaving a faulted task nobody observes.
      await Quietly(output).ConfigureAwait(false);
      await Quietly(complaints).ConfigureAwait(false);
      process.Dispose();
    }

    /// <summary>Waits for a drain to finish, treating a pipe that broke as the shutdown it
    ///     is.</summary>
    /// <param name="drain">The drain to wait for.</param>
    private static async Task Quietly(Task drain)
    {
      try
      {
        await drain.ConfigureAwait(false);
      }
      catch (Exception exception) when (exception is IOException or ObjectDisposedException)
      {
        // A pipe that broke as the process went down is the shutdown, not a failure.
      }
    }
  }
}
