namespace eThangAgent.Local.ACL;

/// <summary>Everything a call to a local model server needs to name: the address it is reached
///     on. There is no credential, because a server the user runs on their own machine has none
///     to present.
///     <para>THE ADDRESS IS A HOST, NOT A PATH. Every endpoint is built through
///     <see cref="Endpoint"/>, which appends to whatever path the base already carries, so a
///     server behind a reverse proxy under a prefix is reached rather than silently truncated.
///     </para>
///     <para>THE DEFAULT IS LM STUDIO'S, because that is the server this vendor exists for and
///     its default is the address a fresh install listens on. It is the value the settings field
///     OFFERS, not a configuration the harness assumes: an unstated address is an unconfigured
///     vendor, and <see cref="TryParse"/> refuses it rather than reaching a server the user
///     never named.</para>
///     <para>THE ADDRESS IS PARSED, NEVER GUESSED. <see cref="TryParse"/> refuses anything that
///     is not an absolute http or https URL, because a mistyped address must be a stated refusal
///     in the settings dialog rather than a connection fault on every turn.</para></summary>
/// <param name="Address">The address the server is reached on. Null is refused: a local server
///     is a vendor the user configured or one that does not exist.</param>
public sealed record LocalServerConfiguration(string? Address)
{
  /// <summary>The address LM Studio listens on out of the box, offered as the settings field's
  ///     placeholder.</summary>
#pragma warning disable S1075 // the local server's published default address, not a machine-local path
  public const string DefaultBaseUrl = "http://127.0.0.1:1234/";
#pragma warning restore S1075

  /// <summary>Warm-read freshness TTL for the model list. A local server's list changes when the
  ///     user loads or unloads a model, which is a rare, deliberate act; a short window keeps a
  ///     reopened picker honest without reading the server on every keystroke.</summary>
  public TimeSpan CatalogCacheTtl { get; init; } = TimeSpan.FromMinutes(2);

  /// <summary>The host every endpoint is built on. A record's positional member is not
  ///     validated, so this refuses an address a caller constructed without checking rather than
  ///     building a URL nobody can reach.</summary>
  public Uri BaseUrl { get; init; } = ParseOrThrow(Address);

  /// <summary>True when the configured address is a usable http or https URL. A local server
  ///     needs nothing else, so this is the whole of what 'configured' means.</summary>
  public bool IsConfigured => BaseUrl.Scheme is "http" or "https";

  /// <summary>The refusal an unconfigured local server reports, naming the setting that
  ///     configures it. A vendor reached without an address is a setup gap, not a connection
  ///     fault, and the message says which one it is.</summary>
  public const string NotConfiguredMessage =
      "no local model server address is configured. Enter the server's URL under Settings, "
      + "API Keys - for example " + DefaultBaseUrl;

  /// <summary>Builds an endpoint from a path that starts at the server root.
  ///     <para>The path is appended to whatever path the host already carries, so a base with a
  ///     segment keeps it. Every endpoint this ACL calls MUST be built through this method.
  ///     </para></summary>
  /// <param name="path">The server-relative path, with or without a leading '/' or a trailing
  ///     slash.</param>
  public Uri Endpoint(string path)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(path);
    UriBuilder builder = new(BaseUrl)
    {
      Path = $"{BaseUrl.AbsolutePath.TrimEnd('/')}/{path.Trim('/')}",
    };
    return builder.Uri;
  }

  /// <summary>Reads an address, or states why it cannot be used. A blank address is REFUSED:
  ///     an unstated address is a vendor that was never configured, and reaching LM Studio's
  ///     default on its behalf would report a connection fault for a server the user never named.
  ///     </summary>
  /// <param name="address">The address as the user typed it.</param>
  /// <param name="parsed">The address, or null when it was refused.</param>
  /// <param name="error">The refusal, or null when the address was accepted.</param>
  public static bool TryParse(string? address, out Uri? parsed, out string? error)
  {
    if (string.IsNullOrWhiteSpace(address))
    {
      parsed = null;
      error = NotConfiguredMessage;
      return false;
    }

    // AN ABSOLUTE URL IS THE WHOLE RULE: a bare host or a path cannot be reached, and a scheme
    // other than http(s) is not this server's. Uri.TryCreate would accept 'ftp://host' and a
    // drive-letter path, so the scheme is checked explicitly.
    if (Uri.TryCreate(address.Trim(), UriKind.Absolute, out Uri? candidate)
        && candidate.Scheme is "http" or "https")
    {
      parsed = candidate;
      error = null;
      return true;
    }

    parsed = null;
    error = $"'{address}' is not an http address. Enter the server's URL, for example "
        + $"{DefaultBaseUrl}.";
    return false;
  }

  /// <summary>The parsed address, refusing one that was never checked.</summary>
  /// <param name="address">The address, or null when none is configured.</param>
  private static Uri ParseOrThrow(string? address)
      => TryParse(address, out Uri? parsed, out string? error)
          ? parsed!
          : throw new ArgumentException(error, nameof(address));
}
