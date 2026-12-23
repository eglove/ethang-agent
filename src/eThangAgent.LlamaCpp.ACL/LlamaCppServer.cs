using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using eThangAgent.SharedKernel;

#pragma warning disable CA2213 // _http is injected (DI-owned); only the process is owned and disposed
namespace eThangAgent.LlamaCpp.ACL;

/// <summary>Runs one llama.cpp server process for one model, and stops it again.
///     <para>ONE PROCESS PER RUNNING MODEL. llama.cpp's server loads one model per process, so
///     switching models stops the process it was serving and starts another; the address the
///     server listens on is a free loopback port chosen at start, never a fixed one, so two
///     harness instances never collide.</para>
///     <para>READY MEANS THE SERVER ANSWERED ITS OWN HEALTH CHECK. The process starting is not
///     the server being usable: llama.cpp loads the model after it starts listening, and a call
///     sent before loading finishes fails. <c>/health</c> answers 200 only once the model is
///     loaded, so readiness is that answer and a process that exits first is a named failure
///     carrying the last lines it wrote to its output.</para></summary>
/// <param name="http">The HTTP client the health check uses.</param>
public sealed class LlamaCppServer(HttpClient http) : IDisposable
{
  /// <summary>The context window a model runs with when the user has not chosen one.</summary>
  public const int DefaultContextLength = 8192;

  /// <summary>The GPU layers offloaded when the user has not chosen a count: every layer, which
  ///     a CPU-only build accepts and ignores.</summary>
  public const int DefaultGpuLayers = 99;

  /// <summary>The failure code a server that could not be started reports.</summary>
  public const string StartFailedCode = "LlamaCppStartFailed";

  /// <summary>How long a server may take to answer its health check before the start is
  ///     refused. A cold model load from disk is minutes on a slow drive, and a start that
  ///     never settles must fail rather than wait forever.</summary>
  private static readonly TimeSpan StartCeiling = TimeSpan.FromSeconds(180);

  /// <summary>How often the health check is asked while the model loads.</summary>
  private static readonly TimeSpan HealthInterval = TimeSpan.FromMilliseconds(250);

  /// <summary>How many trailing output lines a failed start quotes.</summary>
  private const int ErrorTailLines = 8;

  private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
  private readonly Lock _gate = new();
  private Process? _process;

  /// <summary>The address the running server answers on, or null when none is running.
  ///     </summary>
  public Uri? Address { get; private set; }

  /// <summary>The model the running server was started with, or null when none is running.
  ///     </summary>
  public InstalledModel? RunningModel { get; private set; }

  /// <summary>True while a server process this host started is alive.</summary>
  public bool IsRunning
  {
    get
    {
      lock (_gate)
      {
        return _process is { HasExited: false };
      }
    }
  }

  /// <summary>Starts a server for one model, stopping any server already running, and returns
  ///     the address it answers on once it is ready to serve.
  ///     <para>THE RETURNED ADDRESS IS THE LOCAL VENDOR'S ADDRESS. It is what the settings
  ///     surface stores as the local server's base URL, so the model this server loaded is
  ///     what the picker offers.</para></summary>
  /// <param name="installation">The llama-server executable to run.</param>
  /// <param name="model">The model file to load.</param>
  /// <param name="contextLength">The context window to run the model with.</param>
  /// <param name="gpuLayers">How many layers to offload to the GPU.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<Uri>> StartAsync(LlamaCppInstallation installation, InstalledModel model,
      int contextLength = DefaultContextLength, int gpuLayers = DefaultGpuLayers,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(installation);
    ArgumentNullException.ThrowIfNull(model);
    await StopAsync(ct).ConfigureAwait(false);

    int port = FreePort();
    StringBuilder output = new();
    Process process;
    try
    {
      process = Process.Start(StartInfo(installation, model, port, contextLength, gpuLayers))
          ?? throw new InvalidOperationException("the process did not start.");
    }
    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
    {
      return Result.Failure<Uri>(new DomainError(StartFailedCode,
          $"llama.cpp's server could not be started: {ex.Message}"));
    }

    process.ErrorDataReceived += (_, line) => Append(output, line.Data);
    process.OutputDataReceived += (_, line) => Append(output, line.Data);
    process.BeginErrorReadLine();
    process.BeginOutputReadLine();

    Uri address = new($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/");
    Result<bool> ready = await WaitUntilReadyAsync(process, address, output, ct).ConfigureAwait(false);
    if (!ready.IsSuccess)
    {
      Kill(process);
      return Result.Failure<Uri>(ready.Error);
    }

    lock (_gate)
    {
      _process = process;
      Address = address;
      RunningModel = model;
    }

    return Result.Success(address);
  }

  /// <summary>Stops the running server, if one is running. Stopping nothing is not an error.
  ///     </summary>
  /// <param name="ct">Cancellation.</param>
  public async Task StopAsync(CancellationToken ct = default)
  {
    Process? process;
    lock (_gate)
    {
      process = _process;
      _process = null;
      Address = null;
      RunningModel = null;
    }

    if (process is null)
    {
      return;
    }

    try
    {
      if (!process.HasExited)
      {
        process.Kill(entireProcessTree: true);
      }

      await process.WaitForExitAsync(ct).ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
    {
      // The process exited between the check and the kill: it is already stopped.
    }
    finally
    {
      process.Dispose();
    }
  }

  /// <summary>Stops the running server, synchronously, for a host shutting down.
  ///     </summary>
  public void Dispose()
  {
    Process? process;
    lock (_gate)
    {
      process = _process;
      _process = null;
      Address = null;
      RunningModel = null;
    }

    if (process is not null)
    {
      Kill(process);
    }
  }

  /// <summary>The process start information for one run: the loopback host, the chosen port,
  ///     the model file, the alias the model is listed under, and the two knobs.</summary>
  /// <param name="installation">The executable to run.</param>
  /// <param name="model">The model file to load.</param>
  /// <param name="port">The loopback port the server listens on.</param>
  /// <param name="contextLength">The context window.</param>
  /// <param name="gpuLayers">How many layers to offload.</param>
  private static ProcessStartInfo StartInfo(LlamaCppInstallation installation, InstalledModel model,
      int port, int contextLength, int gpuLayers)
  {
    ProcessStartInfo info = new()
    {
      FileName = installation.ServerPath,
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    info.ArgumentList.Add("--host");
    info.ArgumentList.Add("127.0.0.1");
    info.ArgumentList.Add("--port");
    info.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
    info.ArgumentList.Add("-m");
    info.ArgumentList.Add(model.FullPath);
    info.ArgumentList.Add("--alias");
    info.ArgumentList.Add(model.DisplayName);
    info.ArgumentList.Add("-c");
    info.ArgumentList.Add(contextLength.ToString(CultureInfo.InvariantCulture));
    info.ArgumentList.Add("-ngl");
    info.ArgumentList.Add(gpuLayers.ToString(CultureInfo.InvariantCulture));
    return info;
  }

  /// <summary>Asks the server's health endpoint until it answers ready, the process exits, or
  ///     the ceiling passes.
  ///     <para>THE POLL IS BOUNDED AND NAMED: llama.cpp publishes no event for a finished
  ///     model load, so the health endpoint is the only evidence that the server is usable,
  ///     and asking it on a short interval is how that evidence is observed.</para></summary>
  /// <param name="process">The server process.</param>
  /// <param name="address">The address the server listens on.</param>
  /// <param name="output">What the process has written to its output so far.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<Result<bool>> WaitUntilReadyAsync(Process process, Uri address,
      StringBuilder output, CancellationToken ct)
  {
    Uri health = new(address, "health");
    long deadline = Environment.TickCount64 + (long)StartCeiling.TotalMilliseconds;
    while (true)
    {
      ct.ThrowIfCancellationRequested();
      if (process.HasExited)
      {
        return Result.Failure<bool>(new DomainError(StartFailedCode,
            $"llama.cpp's server exited before it was ready. {Tail(output)}"));
      }

      try
      {
        using HttpResponseMessage response = await _http.GetAsync(health, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
          return Result.Success(true);
        }
      }
      catch (HttpRequestException)
      {
        // Not listening yet: the process is still starting.
      }

      if (Environment.TickCount64 >= deadline)
      {
        string seconds = StartCeiling.TotalSeconds.ToString(CultureInfo.InvariantCulture);
        return Result.Failure<bool>(new DomainError(StartFailedCode,
            $"llama.cpp's server did not become ready within {seconds} seconds. {Tail(output)}"));
      }

      await Task.Delay(HealthInterval, ct).ConfigureAwait(false);
    }
  }

  /// <summary>Appends one output line to the process's log.</summary>
  /// <param name="log">The log to append to.</param>
  /// <param name="line">The line, or null at end of stream.</param>
  private static void Append(StringBuilder log, string? line)
  {
    if (line is null)
    {
      return;
    }

    lock (log)
    {
      _ = log.AppendLine(line);
    }
  }

  /// <summary>The last few lines the process wrote, for a failure message.</summary>
  /// <param name="log">The process's log.</param>
  private static string Tail(StringBuilder log)
  {
    string[] lines;
    lock (log)
    {
      lines = [.. log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries
          | StringSplitOptions.TrimEntries)];
    }

    return lines.Length == 0
        ? "It wrote nothing to its output."
        : string.Join(' ', lines.TakeLast(ErrorTailLines));
  }

  /// <summary>Kills a process and releases it.</summary>
  /// <param name="process">The process to kill.</param>
  private static void Kill(Process process)
  {
    try
    {
      if (!process.HasExited)
      {
        process.Kill(entireProcessTree: true);
      }
    }
    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
    {
      // The process already exited: nothing is left to stop.
    }
    finally
    {
      process.Dispose();
    }
  }

  /// <summary>One free loopback port, probed by binding and releasing it.</summary>
  private static int FreePort()
  {
    using TcpListener listener = new(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
  }
}
