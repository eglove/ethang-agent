using System.Globalization;
using eThangAgent.Api;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUi.ACL;

// eThangAgent.Api: the harness as a local HTTP service.
//
//   eThangAgent.Api [--port <n>] [--database <path>] [--token <value>] [--workspace <path>]
//
// The server binds 127.0.0.1 only and serves the same agent the desktop serves: the same
// system prompt, the same tools, the same workspace, the same database. It is a peer
// frontend, not a reduced one.
//
// THE PORT IS A ROW, NOT A FILE. A launch that names no port reads the stored preference and
// falls back to the documented default, so nothing appears on the user's disk to discover,
// edit, or keep in sync.
Result<ApiLaunchOptions> parsed = ApiLaunchOptions.Parse(args);
if (!parsed.IsSuccess)
{
  await Console.Error.WriteLineAsync($"[{parsed.Error.Code}] {parsed.Error.Message}")
      .ConfigureAwait(false);
  return 2;
}

// The database and preferences must exist before the port can be resolved, so the
// composition is prepared first and the server then binds over it.
ApiComposition composition = await ApiComposition
    .CreateAsync(parsed.Value.DatabasePath, Report).ConfigureAwait(false);
try
{
  Result<ApiOptions> resolved = await ApiOptions
      .ResolveAsync(composition.Preferences, composition.ApiKeys, parsed.Value, Report)
      .ConfigureAwait(false);
  if (!resolved.IsSuccess)
  {
    await Console.Error.WriteLineAsync($"[{resolved.Error.Code}] {resolved.Error.Message}")
        .ConfigureAwait(false);
    return 2;
  }

  // THE WORKSPACE'S OWN UI, WHEN ONE WAS NAMED: a launcher that wants a workspace's UI served
  // starts this process with --workspace and reads the address it prints.
  // Named decision (CA2000): the host is handed to the server, which owns it for the life of
  // the listener and disposes it when the server stops.
#pragma warning disable CA2000 // the server owns the host it is handed
  WorkspaceUiHost? workspaceUi = parsed.Value.WorkspaceRoot is { } workspaceRoot
      ? new WorkspaceUiHost(workspaceRoot, new DirectoryWorkspaceUiLocator(),
          new EsbuildWorkspaceUiBuilder(), new WorkspaceUiFiles(), resolved.Value.BearerToken)
      : null;
#pragma warning restore CA2000

  ApiServer server = await ApiServer
      .StartAsync(composition, resolved.Value, workspaceUi).ConfigureAwait(false);
  try
  {
    await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
        $"listening {server.BaseAddress}")).ConfigureAwait(false);

    // Serve until the process is stopped. A local service has no natural end, so the only ways
    // out are a signal (Ctrl+C) and the process being killed - and the host's own lifetime owns
    // both, so this process handles no key press itself.
    await server.WaitForShutdownAsync().ConfigureAwait(false);
    return 0;
  }
  finally
  {
    await server.DisposeAsync().ConfigureAwait(false);
  }
}
finally
{
  await composition.DisposeAsync().ConfigureAwait(false);
}

// Composition notes go to stderr: stdout carries the one line a launcher reads.
static void Report(string message) => Console.Error.WriteLine(message);
