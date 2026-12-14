using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.Api;

/// <summary>One workspace's UI, as the server serves it: found once when the server starts,
///     compiled on first request, and rebuilt when the page asks.
///     <para>THE COMPILE IS CACHED AND THE CACHE IS THE WHOLE STATE. A page reload is a
///     request for the module, and recompiling on every reload would spend a second of the
///     author's time on every refresh; a rebuild is an explicit request, which is what the
///     panel sends when the source changes under it.</para>
///     <para>ONE COMPILE AT A TIME. Two reloads racing a rebuild would otherwise run two
///     compilers over one directory and let the loser's output win.</para></summary>
internal sealed class WorkspaceUiHost : IDisposable
{
  private readonly IWorkspaceUiBuilder _builder;
  private readonly IWorkspaceUiFiles _files;
  private readonly SemaphoreSlim _gate = new(1, 1);
  private WorkspaceUiBundle? _bundle;
  private bool _disposed;

  /// <summary>Finds the workspace's UI and holds what serving it needs.</summary>
  /// <param name="workspaceRoot">The absolute workspace root.</param>
  /// <param name="locator">The locator that decides whether a UI exists.</param>
  /// <param name="builder">The compiler.</param>
  /// <param name="files">The read-only file surface the page reads through.</param>
  /// <param name="bearerToken">The token the page presents, or null when none is demanded.
  ///     </param>
  internal WorkspaceUiHost(string workspaceRoot, IWorkspaceUiLocator locator,
      IWorkspaceUiBuilder builder, IWorkspaceUiFiles files, string? bearerToken)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
    ArgumentNullException.ThrowIfNull(locator);
    ArgumentNullException.ThrowIfNull(builder);
    ArgumentNullException.ThrowIfNull(files);

    WorkspaceRoot = workspaceRoot;
    BearerToken = bearerToken;
    _builder = builder;
    _files = files;

    Result<WorkspaceUiSource?> located = locator.Locate(workspaceRoot);
    Source = located.IsSuccess ? located.Value : null;
    LocateError = located.IsSuccess ? null : located.Error;
  }

  /// <summary>The workspace this host serves.</summary>
  internal string WorkspaceRoot { get; }

  /// <summary>The UI's source, or null when the workspace has none.</summary>
  internal WorkspaceUiSource? Source { get; }

  /// <summary>Why the UI could not be located, or null when the search itself succeeded.
  ///     </summary>
  internal DomainError? LocateError { get; }

  /// <summary>Whether this workspace has a UI to serve.</summary>
  internal bool HasUi => Source is not null;

  /// <summary>The token the page presents to the API, or null when none is demanded.
  ///     </summary>
  internal string? BearerToken { get; }

  /// <summary>The compiled module, compiling it first when there is nothing cached.
  ///     </summary>
  /// <param name="rebuild">True to discard the cache and compile again.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The bundle, or the compiler's complaint.</returns>
  internal async Task<Result<WorkspaceUiBundle>> BundleAsync(bool rebuild, CancellationToken ct)
  {
    if (Source is not { } source)
    {
      return Result.Failure<WorkspaceUiBundle>(LocateError ?? new DomainError("UiNotPresent",
          "this workspace has no UI: it needs a .ethang/ui/main.ts."));
    }

    await _gate.WaitAsync(ct).ConfigureAwait(false);
    try
    {
      if (_bundle is not null && !rebuild)
      {
        return Result.Success(_bundle);
      }

      Result<WorkspaceUiBundle> built = await _builder.BuildAsync(source, ct)
          .ConfigureAwait(false);
      if (built.IsSuccess)
      {
        _bundle = built.Value;
      }

      return built;
    }
    finally
    {
      _ = _gate.Release();
    }
  }

  /// <summary>Lists one directory of the workspace.</summary>
  /// <param name="relativePath">The directory, relative to the root.</param>
  /// <returns>The entries, or the refusal.</returns>
  internal Result<IReadOnlyList<WorkspaceUiFileEntry>> List(string? relativePath) =>
      _files.List(WorkspaceRoot, relativePath ?? string.Empty);

  /// <summary>Reads one file of the workspace.</summary>
  /// <param name="relativePath">The file, relative to the root.</param>
  /// <returns>The text, or the refusal.</returns>
  internal Result<string> Read(string? relativePath) =>
      _files.ReadText(WorkspaceRoot, relativePath ?? string.Empty);

  /// <inheritdoc />
  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _gate.Dispose();
  }
}
