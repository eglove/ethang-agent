using System.Globalization;
using eThangAgent.Composition;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;

namespace eThangAgent.Api;

/// <summary>What a launch named on its command line, before any preference is read.</summary>
/// <param name="Port">The port the launch asked for, or null to use the stored one.</param>
/// <param name="DatabasePath">The app database the launch named, or null for the default.</param>
/// <param name="Token">The bearer token this run demands, or null to use the stored one.</param>
/// <param name="WorkspaceRoot">The workspace whose own UI this run serves, or null to serve
///     none.</param>
internal sealed record ApiLaunchOptions(int? Port, string? DatabasePath, string? Token,
    string? WorkspaceRoot = null)
{
  /// <summary>Parses the launch's arguments. An unrecognized argument or a value that is not
  ///     a port is a named failure rather than a silently ignored token: a caller that typed
  ///     the wrong flag must learn that the server did not honour it.</summary>
  /// <param name="args">The process arguments.</param>
  internal static Result<ApiLaunchOptions> Parse(string[] args)
  {
    ArgumentNullException.ThrowIfNull(args);

    Launch launch = new();
    int index = 0;

    while (index < args.Length)
    {
      string argument = args[index++];
      Result<bool> applied = Apply(argument, args, ref index, launch);
      if (!applied.IsSuccess)
      {
        return Result.Failure<ApiLaunchOptions>(applied.Error);
      }
    }

    return Result.Success(new ApiLaunchOptions(launch.Port, launch.DatabasePath, launch.Token,
        launch.WorkspaceRoot));
  }

  /// <summary>Applies one flag and its value to the launch being built.</summary>
  /// <param name="argument">The flag.</param>
  /// <param name="args">The process arguments.</param>
  /// <param name="index">The next argument to read.</param>
  /// <param name="launch">The launch being built.</param>
  /// <returns>Success, or the refusal for this flag.</returns>
  private static Result<bool> Apply(string argument, string[] args, ref int index, Launch launch) =>
      argument switch
      {
        "--port" => SetPort(args, ref index, launch),
        "--database" => SetText(args, ref index, "--database", "MissingDatabaseValue",
            value => launch.DatabasePath = value),
        "--token" => SetText(args, ref index, "--token", "MissingTokenValue",
            value => launch.Token = value),
        "--workspace" => SetText(args, ref index, "--workspace", "MissingWorkspaceValue",
            value => launch.WorkspaceRoot = value),
        _ => Result.Failure<bool>(new DomainError("UnknownArgument",
            $"unknown argument '{argument}'; the API accepts --port <n>, --database <path>, "
            + "--token <value> and --workspace <path>.")),
      };

  /// <summary>Reads one flag's value into the launch being built.</summary>
  /// <param name="args">The process arguments.</param>
  /// <param name="index">The next argument to read, advanced past the value.</param>
  /// <param name="flag">The flag, for the message.</param>
  /// <param name="code">The error code a missing value earns.</param>
  /// <param name="assign">Where the value goes.</param>
  /// <returns>Success, or the refusal.</returns>
  private static Result<bool> SetText(string[] args, ref int index, string flag, string code,
      Action<string> assign)
  {
    if (index >= args.Length)
    {
      return Result.Failure<bool>(new DomainError(code, $"{flag} needs a value."));
    }

    assign(args[index++]);
    return Result.Success(true);
  }

  /// <summary>Reads the port, which must be a number.</summary>
  /// <param name="args">The process arguments.</param>
  /// <param name="index">The next argument to read.</param>
  /// <param name="launch">The launch being built.</param>
  /// <returns>Success, or the refusal.</returns>
  private static Result<bool> SetPort(string[] args, ref int index, Launch launch)
  {
    Result<bool> read = SetText(args, ref index, "--port", "MissingPortValue",
        value => launch.PortText = value);
    if (!read.IsSuccess)
    {
      return read;
    }

    if (!int.TryParse(launch.PortText, NumberStyles.Integer, CultureInfo.InvariantCulture,
        out int parsed))
    {
      return Result.Failure<bool>(new DomainError("InvalidPortValue",
          $"--port '{launch.PortText}' is not a number."));
    }

    launch.Port = parsed;
    return Result.Success(true);
  }

  /// <summary>The launch being built, one flag at a time.</summary>
  private sealed class Launch
  {
    /// <summary>The port, once parsed.</summary>
    public int? Port { get; set; }

    /// <summary>The port as it was written, for the refusal message.</summary>
    public string? PortText { get; set; }

    /// <summary>The app database the launch named.</summary>
    public string? DatabasePath { get; set; }

    /// <summary>The bearer token the launch named.</summary>
    public string? Token { get; set; }

    /// <summary>The workspace whose UI the launch serves.</summary>
    public string? WorkspaceRoot { get; set; }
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
      // PORT 0 MEANS 'ANY FREE PORT': a launcher that starts a server for its own use asks the
      // operating system to pick one rather than guessing at a number that may be taken.
      return named is >= 0 and <= 65535
          ? Result.Success(named)
          : Result.Failure<int>(new DomainError("InvalidPortValue",
              $"--port {named} is outside the range 0-65535."));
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
