using System.Globalization;
using eThangAgent.Composition;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.Windows.ACL;

namespace eThangAgent.Api;

/// <summary>What a launch named on its command line, before any preference is read.</summary>
/// <param name="Port">The port the launch asked for, or null to use the stored one.</param>
/// <param name="DatabasePath">The app database the launch named, or null for the default.</param>
/// <param name="Token">The bearer token this run demands, or null to use the stored one.</param>
internal sealed record ApiLaunchOptions(int? Port, string? DatabasePath, string? Token)
{
  /// <summary>Parses the launch's arguments. An unrecognized argument or a value that is not
  ///     a port is a named failure rather than a silently ignored token: a caller that typed
  ///     the wrong flag must learn that the server did not honour it.</summary>
  /// <param name="args">The process arguments.</param>
  internal static Result<ApiLaunchOptions> Parse(string[] args)
  {
    ArgumentNullException.ThrowIfNull(args);

    int? port = null;
    string? databasePath = null;
    string? token = null;
    int index = 0;

    while (index < args.Length)
    {
      string argument = args[index++];
      switch (argument)
      {
        case "--port":
          if (index >= args.Length)
          {
            return Result.Failure<ApiLaunchOptions>(new DomainError("MissingPortValue",
                "--port needs a value."));
          }

          string portText = args[index++];
          if (!int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture,
              out int parsed))
          {
            return Result.Failure<ApiLaunchOptions>(new DomainError("InvalidPortValue",
                $"--port '{portText}' is not a number."));
          }

          port = parsed;
          break;

        case "--database":
          if (index >= args.Length)
          {
            return Result.Failure<ApiLaunchOptions>(new DomainError("MissingDatabaseValue",
                "--database needs a path."));
          }

          databasePath = args[index++];
          break;

        case "--token":
          if (index >= args.Length)
          {
            return Result.Failure<ApiLaunchOptions>(new DomainError("MissingTokenValue",
                "--token needs a value."));
          }

          token = args[index++];
          break;

        default:
          return Result.Failure<ApiLaunchOptions>(new DomainError("UnknownArgument",
              $"unknown argument '{argument}'; the API accepts --port <n>, --database <path> and "
              + "--token <value>."));
      }
    }

    return Result.Success(new ApiLaunchOptions(port, databasePath, token));
  }
}

/// <summary>What the server binds and demands: the loopback port, and the bearer token a
///     client must present when one is configured.</summary>
/// <param name="Port">The loopback port to listen on.</param>
/// <param name="BearerToken">The required bearer token, or null when the server accepts any
///     local caller.</param>
/// <param name="DatabasePath">The app database the server reads and writes.</param>
internal sealed record ApiOptions(int Port, string? BearerToken, string? DatabasePath)
{
  /// <summary>The preference key holding the port. A row rather than a file, so the port is
  ///     configuration the app already owns.</summary>
  internal const string PortPreferenceKey = "api_port";

  /// <summary>The preference key holding the DPAPI-sealed bearer token.</summary>
  internal const string BearerTokenPreferenceKey = "api_bearer_token";

  /// <summary>The port used when nothing is stored and the launch named none.</summary>
  internal const int DefaultPort = 8787;

  /// <summary>Resolves the effective options: the launch's port wins over the stored one,
  ///     which wins over the default; the token is always the stored one.</summary>
  /// <param name="preferences">The app preference store.</param>
  /// <param name="protector">The protector the token is sealed with.</param>
  /// <param name="launch">What the command line named.</param>
  /// <param name="report">Where an unreadable token is reported, or null to report nothing.</param>
  /// <param name="ct">Cancellation.</param>
  internal static async Task<Result<ApiOptions>> ResolveAsync(IAppPreferenceStore preferences,
      IApiKeyProtector protector, ApiLaunchOptions launch, Action<string>? report = null,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(preferences);
    ArgumentNullException.ThrowIfNull(protector);
    ArgumentNullException.ThrowIfNull(launch);

    Result<int> port = await ResolvePortAsync(preferences, launch.Port, ct).ConfigureAwait(false);
    if (!port.IsSuccess)
    {
      return Result.Failure<ApiOptions>(port.Error);
    }

    // A launch that names a token demands it for THIS run and stores nothing: a secret on a
    // command line is already exposed to the process listing, so persisting it would widen the
    // exposure rather than save the caller anything.
    string? token = launch.Token ?? await ProviderCredentialReader.ReadProtectedAsync(preferences,
        protector, BearerTokenPreferenceKey, report, ct).ConfigureAwait(false);

    // A blank token states 'no credential configured', which for this setting means no
    // authentication is demanded rather than an empty one that no caller could ever present.
    return Result.Success(new ApiOptions(port.Value,
        string.IsNullOrWhiteSpace(token) ? null : token, launch.DatabasePath));
  }

  /// <summary>The port: the launch's value, else the stored one, else the default. A stored
  ///     value that is not a port is a named failure - the server must not silently listen
  ///     somewhere the operator did not ask for.</summary>
  private static async Task<Result<int>> ResolvePortAsync(IAppPreferenceStore preferences,
      int? launchPort, CancellationToken ct)
  {
    if (launchPort is { } named)
    {
      return IsPort(named)
          ? Result.Success(named)
          : Result.Failure<int>(new DomainError("InvalidPortValue",
              $"--port {named} is outside the range 1-65535."));
    }

    string? stored = await preferences.GetAsync(PortPreferenceKey, ct).ConfigureAwait(false);
    if (stored is null)
    {
      return Result.Success(DefaultPort);
    }

    bool readable = int.TryParse(stored, NumberStyles.Integer, CultureInfo.InvariantCulture,
        out int port);
    return readable && IsPort(port)
        ? Result.Success(port)
        : Result.Failure<int>(new DomainError("InvalidStoredPort",
            $"stored '{PortPreferenceKey}' value '{stored}' is not a port in the range 1-65535."));
  }

  private static bool IsPort(int port) => port is >= 1 and <= 65535;
}
