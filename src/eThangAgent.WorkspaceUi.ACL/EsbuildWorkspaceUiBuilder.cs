using System.Diagnostics;
using System.Globalization;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>Compiles a workspace UI with the bundler the app ships.
///     <para>THE COMPILER IS A SINGLE NATIVE EXECUTABLE, so a workspace needs no Node, no
///     package manager and no install: the app carries esbuild and the framework tree it
///     resolves bare imports against, and a workspace UI is source files and nothing else.
///     </para>
///     <para>THE OUTPUT IS READ FROM A SCRATCH DIRECTORY AND THE DIRECTORY IS REMOVED. The
///     bundler writes a JavaScript module and, when the source imported one, a stylesheet;
///     it can write those only to a directory, so the compile borrows one, reads it, and
///     gives it back. Nothing is left in the workspace and nothing is left behind on disk.
///     </para>
///     <para>A COMPILE FAILURE IS A RESULT, NOT AN EXCEPTION. The compiler's own message is
///     returned verbatim so the panel can show the author what is wrong with the source.
///     </para></summary>
public sealed class EsbuildWorkspaceUiBuilder : IWorkspaceUiBuilder
{
  /// <summary>The bundler, relative to the app directory.</summary>
  private const string CompilerRelativePath = "web/esbuild/esbuild.exe";

  /// <summary>The framework tree bare imports resolve against, relative to the app
  ///     directory.</summary>
  private const string VendorRelativePath = "web/vendor";

  /// <summary>The name every compile writes its outputs under, so the caller never has to
  ///     derive a file name from the entry module's.</summary>
  private const string OutputName = "main";

  private readonly string _compilerPath;
  private readonly string _vendorPath;

  /// <summary>Builds a compiler over the assets that sit beside this assembly.</summary>
  public EsbuildWorkspaceUiBuilder()
      : this(AppContext.BaseDirectory)
  {
  }

  /// <summary>Builds a compiler over the assets in a named app directory.</summary>
  /// <param name="appDirectory">The directory esbuild and the framework tree sit under.
  ///     </param>
  public EsbuildWorkspaceUiBuilder(string appDirectory)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);
    _compilerPath = Path.Combine(appDirectory, CompilerRelativePath.Replace('/',
        Path.DirectorySeparatorChar));
    _vendorPath = Path.Combine(appDirectory, VendorRelativePath.Replace('/',
        Path.DirectorySeparatorChar));
  }

  /// <inheritdoc />
  public async Task<Result<WorkspaceUiBundle>> BuildAsync(WorkspaceUiSource source,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(source);

    if (!File.Exists(_compilerPath))
    {
      return Result.Failure<WorkspaceUiBundle>(new DomainError("UiCompilerMissing",
          $"the UI compiler is not installed at '{_compilerPath}'."));
    }

    string scratch = Path.Combine(Path.GetTempPath(),
        "ethang-agent-ui-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
    _ = Directory.CreateDirectory(scratch);
    try
    {
      Result<string> compiled = await CompileAsync(source, scratch, ct).ConfigureAwait(false);
      if (!compiled.IsSuccess)
      {
        return Result.Failure<WorkspaceUiBundle>(compiled.Error);
      }

      string script = Path.Combine(scratch, OutputName + ".js");
      if (!File.Exists(script))
      {
        return Result.Failure<WorkspaceUiBundle>(new DomainError("UiBuildProducedNothing",
            "the compiler reported success but wrote no module."));
      }

      string stylesheet = Path.Combine(scratch, OutputName + ".css");
      return Result.Success(new WorkspaceUiBundle(
          await File.ReadAllTextAsync(script, ct).ConfigureAwait(false),
          File.Exists(stylesheet)
              ? await File.ReadAllTextAsync(stylesheet, ct).ConfigureAwait(false)
              : null));
    }
    finally
    {
      Remove(scratch);
    }
  }

  /// <summary>Runs the compiler over one source directory.</summary>
  /// <param name="source">The UI to compile.</param>
  /// <param name="scratch">The directory the outputs are written to.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>Success when the compiler exited zero, or its own complaint.</returns>
  private async Task<Result<string>> CompileAsync(WorkspaceUiSource source, string scratch,
      CancellationToken ct)
  {
    ProcessStartInfo start = new(_compilerPath)
    {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
      CreateNoWindow = true,
      WorkingDirectory = source.Directory,
    };

    // A browser module, built from source the author wrote: the platform is the browser and
    // the format is a native ES module, so the panel loads it without a loader.
    string[] arguments =
    [
        source.Entry,
        "--bundle",
        "--platform=browser",
        "--format=esm",
        "--target=es2022",
        "--log-level=warning",
        "--entry-names=" + OutputName,
        "--outdir=" + scratch,
    ];

    foreach (string argument in arguments)
    {
      start.ArgumentList.Add(argument);
    }

    // THE FRAMEWORK IS RESOLVED FROM THE APP, NOT FROM THE WORKSPACE. A workspace UI imports
    // 'effect' by name and carries no install of its own; the app's tree is what that name
    // resolves to, which is what keeps one workspace from pinning a different version.
    start.Environment["NODE_PATH"] = _vendorPath;

    using Process compiler = new() { StartInfo = start };
    if (!compiler.Start())
    {
      return Result.Failure<string>(new DomainError("UiCompilerFailed",
          "the UI compiler could not be started."));
    }

    Task<string> output = compiler.StandardOutput.ReadToEndAsync(ct);
    Task<string> errors = compiler.StandardError.ReadToEndAsync(ct);
    await compiler.WaitForExitAsync(ct).ConfigureAwait(false);
    _ = await output.ConfigureAwait(false);
    string complaint = await errors.ConfigureAwait(false);

    if (compiler.ExitCode == 0)
    {
      return Result.Success(source.Entry);
    }

    string detail = string.IsNullOrWhiteSpace(complaint)
        ? "the UI compiler exited "
            + compiler.ExitCode.ToString(CultureInfo.InvariantCulture) + " without saying why."
        : complaint.Trim();
    return Result.Failure<string>(new DomainError("UiBuildFailed", detail));
  }

  /// <summary>Deletes a scratch directory, ignoring a filesystem that will not let go.
  ///     </summary>
  /// <param name="directory">The directory to remove.</param>
  private static void Remove(string directory)
  {
    try
    {
      Directory.Delete(directory, true);
    }
    catch (IOException)
    {
      // A scratch directory the OS still holds is the OS's to collect; the compile already
      // has its answer, and failing it now would report a success as an error.
    }
    catch (UnauthorizedAccessException)
    {
      // As above: a read-only or locked scratch directory is not the caller's problem.
    }
  }
}
