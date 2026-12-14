// Named decision (CA1515): the desktop is a separate assembly that starts one of these per
// open workspace, so the entry point and the handle it returns are public on purpose. The
// project is an executable, which is why the rule fires at all.
#pragma warning disable CA1515 // public types are consumed by the desktop assembly
using System.Security.Cryptography;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUi.ACL;

namespace eThangAgent.Api;

/// <summary>What a workspace UI server is started over.</summary>
/// <param name="WorkspaceRoot">The absolute workspace root whose UI is served.</param>
/// <param name="DatabasePath">The app database to serve from, or null for the app-owned
///     default - the same rule the standalone API follows, so both read one database.</param>
public sealed record WorkspaceUiServerOptions(string WorkspaceRoot, string? DatabasePath = null);

/// <summary>A workspace UI server that is listening, and how to reach it.
///     <para>IT OWNS WHAT IT STARTED. Disposing the handle stops the listener, closes the
///     composition and releases the UI host, so a workspace that closes takes its origin with
///     it and no port outlives the window that used it.</para></summary>
public sealed class WorkspaceUiServerHandle : IAsyncDisposable
{
  private readonly ApiServer _server;
  private readonly ApiComposition _composition;
  private readonly WorkspaceUiHost _ui;
  private bool _disposed;

  internal WorkspaceUiServerHandle(ApiServer server, ApiComposition composition,
      WorkspaceUiHost ui, string bearerToken)
  {
    _server = server;
    _composition = composition;
    _ui = ui;
    BearerToken = bearerToken;
    BaseAddress = server.BaseAddress;
    PageAddress = new Uri(BaseAddress,
        "ui/?" + WorkspaceUiPage.TokenParameter + "=" + Uri.EscapeDataString(bearerToken));
  }

  /// <summary>The origin the server listens on.</summary>
  public Uri BaseAddress { get; }

  /// <summary>The token every call must present.</summary>
  public string BearerToken { get; }

  /// <summary>The address the workspace UI is opened at, token included.
  ///     <para>A BROWSER NAVIGATION CANNOT PRESENT A HEADER, so the address carries the token
  ///     in its query string. That is the only route that reads it from there.</para></summary>
  public Uri PageAddress { get; }

  /// <inheritdoc />
  public async ValueTask DisposeAsync()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    await _server.DisposeAsync().ConfigureAwait(false);
    _ui.Dispose();
    await _composition.DisposeAsync().ConfigureAwait(false);
  }
}

/// <summary>Starts the harness's HTTP surface for one workspace, serving that workspace's own
///     UI beside the agent surface.
///     <para>IT IS THE SAME SERVER THE DESKTOP AND THE STANDALONE API SERVE. The page it hosts
///     opens sessions, sends messages and reads its workspace through the same routes any other
///     client calls, so a workspace UI is a client of the harness rather than a plugin inside
///     it - and the same UI opens in a browser with no change.</para>
///     <para>THE PORT IS EPHEMERAL AND THE TOKEN IS MINTED PER RUN. Nothing is written down:
///     the caller is told both when the call returns, and a run that ends takes them with it.
///     </para></summary>
public static class WorkspaceUiServer
{
  /// <summary>Starts a server for one workspace.</summary>
  /// <param name="options">The workspace, and the database to serve from.</param>
  /// <param name="ct">Cancellation.</param>
  /// <returns>The running server, or why it could not start.</returns>
  public static async Task<Result<WorkspaceUiServerHandle>> StartAsync(
      WorkspaceUiServerOptions options, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(options);
    ArgumentException.ThrowIfNullOrWhiteSpace(options.WorkspaceRoot);

    string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    // Named decision (CA2000): every object created below is handed to the handle, which
    // disposes all three, or disposed on the failure path that abandons it. Ownership moves
    // here and never comes back, which is what the rule cannot see.
#pragma warning disable CA2000 // the handle owns what this method creates
    ApiComposition composition;
    try
    {
      composition = await ApiComposition.CreateAsync(options.DatabasePath, null, ct)
          .ConfigureAwait(false);
    }
    catch (InvalidOperationException ex)
    {
      return Result.Failure<WorkspaceUiServerHandle>(new DomainError("UiServerUnavailable",
          ex.Message));
    }

    WorkspaceUiHost ui = new(options.WorkspaceRoot, new DirectoryWorkspaceUiLocator(),
        new EsbuildWorkspaceUiBuilder(), new WorkspaceUiFiles(), token);

    // PORT 0: the operating system picks a free one, so two workspaces - or a workspace and a
    // standalone API - never contend for a number the user would have to know.
    ApiOptions apiOptions = new(0, token, options.DatabasePath);

    ApiServer server;
    try
    {
      server = await ApiServer.StartAsync(composition, apiOptions, ui, ct).ConfigureAwait(false);
    }
    catch (IOException ex)
    {
      ui.Dispose();
      await composition.DisposeAsync().ConfigureAwait(false);
      return Result.Failure<WorkspaceUiServerHandle>(new DomainError("UiServerUnavailable",
          ex.Message));
    }

    return Result.Success(new WorkspaceUiServerHandle(server, composition, ui, token));
#pragma warning restore CA2000
  }
}
