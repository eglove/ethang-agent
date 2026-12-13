using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;

namespace eThangAgent.Composition;

/// <summary>Reads a stored provider credential back to plaintext for a frontend that is
///     about to compose sessions. Every frontend needs the same two rules — an absent
///     preference is an absent credential, and a blob this process cannot decrypt is
///     reported and treated as unconfigured rather than crashing — so the rules live here
///     once instead of once per frontend.</summary>
public static class ProviderCredentialReader
{
  /// <summary>Recovers one stored key: absent stays null; undecryptable (corrupted or
  ///     foreign blob) reads as absent with a note, never a crash.</summary>
  /// <param name="preferences">The app preference store the key is sealed in.</param>
  /// <param name="protector">The protector that sealed it.</param>
  /// <param name="preferenceKey">The preference key the key is stored under.</param>
  /// <param name="report">Where an undecryptable blob is reported, or null to report nothing.</param>
  /// <param name="ct">Cancellation.</param>
  public static async Task<string?> ReadAsync(IAppPreferenceStore preferences,
      IApiKeyProtector protector, string preferenceKey, Action<string>? report = null,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(preferences);
    ArgumentNullException.ThrowIfNull(protector);
    ArgumentException.ThrowIfNullOrWhiteSpace(preferenceKey);

    string? stored = await preferences.GetAsync(preferenceKey, ct).ConfigureAwait(false);
    if (stored is null)
    {
      return null;
    }

    string? key = protector.Unprotect(stored);
    if (key is null)
    {
      report?.Invoke($"stored '{preferenceKey}' could not be decrypted; treating as unconfigured");
    }

    return key;
  }

  /// <summary>Recovers a stored protected secret, distinguishing 'nothing stored' from
  ///     'stored but unreadable'. Nothing stored answers null, which leaves whatever the
  ///     loader already carried. Stored but unreadable answers a BLANK string, which states
  ///     that no credential is configured: a blob this process cannot decrypt must never be
  ///     presented as a credential, and blank is a value rather than an absence so it is not
  ///     silently replaced by the loader's read of the same key.</summary>
  /// <param name="preferences">The app preference store the secret is sealed in.</param>
  /// <param name="protector">The protector that sealed it.</param>
  /// <param name="preferenceKey">The preference key the secret is stored under.</param>
  /// <param name="report">Where an undecryptable blob is reported, or null to report nothing.</param>
  /// <param name="ct">Cancellation.</param>
  public static async Task<string?> ReadProtectedAsync(IAppPreferenceStore preferences,
      IApiKeyProtector protector, string preferenceKey, Action<string>? report = null,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(preferences);
    ArgumentNullException.ThrowIfNull(protector);
    ArgumentException.ThrowIfNullOrWhiteSpace(preferenceKey);

    string? stored = await preferences.GetAsync(preferenceKey, ct).ConfigureAwait(false);
    if (stored is null)
    {
      return null;
    }

    string? key = protector.Unprotect(stored);
    if (key is null)
    {
      report?.Invoke($"stored '{preferenceKey}' could not be decrypted; treating as unconfigured");
    }

    return key ?? string.Empty;
  }
}
