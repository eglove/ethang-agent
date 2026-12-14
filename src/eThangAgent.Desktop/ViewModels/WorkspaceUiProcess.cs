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
///     and gives the port back.</para></summary>
internal static class WorkspaceUiProcess
{
  /// <summary>The executable that serves the harness's HTTP surface.</summary>
  private const string ExecutableName = "eThangAgent.Api.exe";

  /// <summary>The one line the launcher reads out of the server's output.</summary>
  private const string ListeningPrefix = "listening ";

  /// <summary>Starts a server for one workspace.</summary>
  /// <param name="workspaceRoot">The absolute workspace root whose UI is served.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The running server, or why it could not start.</returns>
  internal static async Task<Result<WorkspaceUiEndpoint>> StartAsync(string workspaceRoot,
      CancellationToken ct)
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

    foreach (string argument in new[]
        { "--port", "0", "--token", token, "--workspace", workspaceRoot })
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

    // STDERR IS DRAINED AS IT ARRIVES: a server that fills the pipe while nobody reads it
    // blocks, and the launcher is waiting on stdout.
    Task<string> complaints = process.StandardError.ReadToEndAsync(ct);

    while (true)
    {
      string? line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
      if (line is null)
      {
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
        // Named decision (CA2000): the lifetime is handed to the endpoint, which owns the
        // process and stops it when the workspace closes.
#pragma warning disable CA2000 // the endpoint owns the lifetime it is handed
        return Result.Success(new WorkspaceUiEndpoint(
            new Uri(address, "ui/?token=" + Uri.EscapeDataString(token)), token,
            new ServerLifetime(process)));
#pragma warning restore CA2000
      }
    }
  }

  /// <summary>The server process, stopped when the workspace closes.</summary>
  /// <param name="process">The process that was started.</param>
  private sealed class ServerLifetime(Process process) : IAsyncDisposable
  {
    /// <inheritdoc />
    public ValueTask DisposeAsync()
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

      process.Dispose();
      return ValueTask.CompletedTask;
    }
  }
}
