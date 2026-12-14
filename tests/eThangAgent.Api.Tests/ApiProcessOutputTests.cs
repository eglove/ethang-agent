using System.Diagnostics;
using System.Net.Http.Headers;
using eThangAgent.TestSupport;

namespace eThangAgent.Api.Tests;

/// <summary>The API process's output contract: stdout carries the listening line and nothing
///     else, however many requests the server serves.
///     <para>THE LAUNCHER READS THAT ONE LINE AND STOPS READING, so this test reads stdout the
///     same way and leaves it alone while the server answers. A log record written to stdout
///     fills the pipe buffer within a few hundred requests, and the request thread that writes
///     it blocks - which wedges every route, /v1/health included, not only the one the page
///     was calling.</para></summary>
[Trait("Category", "Process")]
public sealed class ApiProcessOutputTests
{
  /// <summary>How many requests the server answers while stdout goes unread: well past the
  ///     number that fills a pipe with one log pair per request.</summary>
  private const int Requests = 600;

  private const string Token = "output-contract-token";

  [Fact]
  public async Task Stdout_CarriesOnlyTheListeningLine_WhileTheServerAnswersEveryRequest()
  {
    string root = TestTempRoot.CreateDirectory("ethang-api-output").FullName;
    string workspace = Directory.CreateDirectory(Path.Combine(root, "workspace")).FullName;
    string executable = Path.Combine(AppContext.BaseDirectory, "eThangAgent.Api.exe");
    Assert.True(File.Exists(executable),
        "the API executable is not beside the tests: " + executable);

    ProcessStartInfo start = new(executable)
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    foreach (string argument in new[]
        {
          "--port", "0", "--token", Token,
          "--database", Path.Combine(root, "app.db"),
          "--workspace", workspace,
        })
    {
      start.ArgumentList.Add(argument);
    }

    CancellationToken ct = TestContext.Current.CancellationToken;
    using Process process = new() { StartInfo = start };
    Assert.True(process.Start(), "the API process could not be started");

    // STDERR IS DRAINED, STDOUT IS NOT: the launcher's own behaviour.
    Task<string> complaints = process.StandardError.ReadToEndAsync(CancellationToken.None);
    try
    {
      Uri address = await ReadListeningAddressAsync(process, ct);

      using HttpClient client = new() { BaseAddress = address };
      client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);

      for (int request = 0; request < Requests; request++)
      {
        using HttpResponseMessage response = await client
            .GetAsync(new Uri("/v1/health", UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
      }

      process.Kill(entireProcessTree: true);
      string remainder = await process.StandardOutput.ReadToEndAsync(ct);
      Assert.True(remainder.Length == 0,
          "the server wrote to stdout after the listening line: " + remainder);
    }
    finally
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

      _ = await complaints.ConfigureAwait(true);
    }
  }

  /// <summary>Reads stdout until the server prints the address it bound.</summary>
  /// <param name="process">The running server.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The address the server listens on.</returns>
  private static async Task<Uri> ReadListeningAddressAsync(Process process, CancellationToken ct)
  {
    const string Prefix = "listening ";
    while (true)
    {
      string? line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
      Assert.NotNull(line);
      if (line.StartsWith(Prefix, StringComparison.Ordinal))
      {
        return new Uri(line[Prefix.Length..].Trim());
      }
    }
  }
}
