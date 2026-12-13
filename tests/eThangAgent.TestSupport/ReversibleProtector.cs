using eThangAgent.SharedKernel;

namespace eThangAgent.TestSupport;

/// <summary>A protector whose storage form is a reversible transform, so a test can tell
///     a sealed value from the plaintext without DPAPI.</summary>
public sealed class ReversibleProtector : IApiKeyProtector
{
  private const string Marker = "sealed:";

  public string Protect(string secret) => Marker + new string([.. secret.Reverse()]);

  public string? Unprotect(string storedValue)
  {
    ArgumentNullException.ThrowIfNull(storedValue);
    return storedValue.StartsWith(Marker, StringComparison.Ordinal)
        ? new string([.. storedValue[Marker.Length..].Reverse()])
        : null;
  }
}
