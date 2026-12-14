using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace eThangAgent.Api;

/// <summary>The local HTTP surface: one Kestrel listener on loopback, started and stopped by
///     the caller so a test can drive it in-process and a launch can run it as a service.
///     <para>LOOPBACK ONLY, BY CONSTRUCTION. The listener binds 127.0.0.1 and never a wildcard
///     address, so the surface is reachable from this machine and nowhere else. That is the
///     same posture a local model server takes, and it is what makes 'no authentication' an
///     acceptable default: the security boundary is the machine, not the network.</para>
///     <para>CROSS-ORIGIN IS ALLOWED ON PURPOSE. A browser app served from its own dev server
///     calls this one from a different origin, and a browser refuses that unless the server
///     says otherwise. The bearer token - not the origin - is what decides who may call, so
///     the policy admits any origin and the token gates the request.</para></summary>
internal sealed class ApiServer : IAsyncDisposable
{
  /// <summary>The only interface the surface is reachable on. A wildcard address would publish
  ///     an exec-capable agent to the network, so the host is a constant rather than a setting.
  ///     </summary>
  private const string LoopbackHost = "127.0.0.1";

  private readonly WebApplication _app;
  private bool _disposed;

  private ApiServer(WebApplication app, ApiComposition composition, Uri baseAddress)
  {
    _app = app;
    Composition = composition;
    BaseAddress = baseAddress;
  }

  /// <summary>The address a client dials, resolved after the listener is bound so a launch
  ///     that asked for port 0 learns the port it actually got.</summary>
  internal Uri BaseAddress { get; }

  /// <summary>The composition this server serves, exposed so a test can assert against the
  ///     same objects the endpoints use.</summary>
  internal ApiComposition Composition { get; }

  /// <summary>Binds the listener and starts serving over an already-prepared composition.
  ///     The composition is passed in rather than built here because the port is resolved
  ///     FROM it: a server that could not read its database or settings must fail before it
  ///     accepts a request, and it must not migrate the database twice to find that out.
  ///     </summary>
  /// <param name="composition">The prepared composition.</param>
  /// <param name="options">The resolved port and token.</param>
  /// <param name="workspaceUi">The workspace's UI to serve beside the agent surface, or null
  ///     when this server serves none.</param>
  /// <param name="ct">Cancellation.</param>
  internal static async Task<ApiServer> StartAsync(ApiComposition composition, ApiOptions options,
      WorkspaceUiHost? workspaceUi = null, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(composition);
    ArgumentNullException.ThrowIfNull(options);

    WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
    // STDOUT CARRIES ONLY THE LISTENING LINE THE LAUNCHER READS. Every log record goes to
    // stderr, which the launcher drains for the server's whole life; a record written to
    // stdout fills the pipe the launcher stopped reading and blocks the request thread
    // that wrote it.
    _ = builder.Logging.ClearProviders()
        .AddConsole(console => console.LogToStandardErrorThreshold = LogLevel.Trace)
        .AddSimpleConsole(console => console.SingleLine = true);
    _ = builder.WebHost.UseUrls(LoopbackUrl(options.Port).ToString());

    _ = builder.Services
        .AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
        {
          ApiDocument.Describe(document);
          return Task.CompletedTask;
        }))
        .AddSingleton(composition)
        .AddSingleton(options)
        .AddCors(cors => cors.AddDefaultPolicy(policy => policy
            .SetIsOriginAllowed(_ => true)
            .AllowAnyHeader()
            .AllowAnyMethod()));

    if (workspaceUi is not null)
    {
      _ = builder.Services.AddSingleton(workspaceUi);
    }

    WebApplication app = builder.Build();
    _ = app.UseCors();
    ApiEndpoints.Map(app);

    // THE WORKSPACE'S OWN UI IS SERVED BY THE SAME SERVER. One origin means one token, one
    // client contract and no bridge: the page is an ordinary HTTP client of the agent.
    if (workspaceUi is not null)
    {
      WorkspaceUiEndpoints.Map(app);
    }

    await app.StartAsync(ct).ConfigureAwait(false);

    return new ApiServer(app, composition, ResolveBaseAddress(app, options.Port));
  }

  /// <summary>The loopback address for a port.</summary>
  private static Uri LoopbackUrl(int port) =>
      new UriBuilder(Uri.UriSchemeHttp, LoopbackHost, port).Uri;

  /// <summary>The address clients dial. A launch that named a port keeps it; port 0 means
  ///     'any free port', so the answer comes from the listener that actually bound.</summary>
  private static Uri ResolveBaseAddress(WebApplication app, int requestedPort)
  {
    if (requestedPort != 0)
    {
      return LoopbackUrl(requestedPort);
    }

    IServerAddressesFeature? addresses = app.Services.GetRequiredService<IServer>().Features
        .Get<IServerAddressesFeature>();
    string bound = addresses?.Addresses.FirstOrDefault()
        ?? throw new InvalidOperationException("the API listener bound no address.");

    return new Uri(bound);
  }

  /// <summary>Waits until the host is asked to stop - Ctrl+C, or a stop signal - and returns.
  ///     The host's own lifetime owns the signal handling, so the process needs no key-press
  ///     plumbing of its own.</summary>
  internal Task WaitForShutdownAsync() => _app.WaitForShutdownAsync();

  /// <summary>Stops serving. The composition is the caller's to dispose: it was the caller's
  ///     to create, and a server that disposed what it was handed would leave the caller holding
  ///     a dead object it still has to clean up.</summary>
  public async ValueTask DisposeAsync()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    await _app.StopAsync().ConfigureAwait(false);
    await _app.DisposeAsync().ConfigureAwait(false);
  }
}
