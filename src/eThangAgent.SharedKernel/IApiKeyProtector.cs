namespace eThangAgent.SharedKernel;

/// <summary>Protects stored secrets at rest: plaintext never touches durable storage.
///     Provider API keys and MCP server OAuth tokens both resolve this seam, so the
///     storage form is one rule rather than one per secret; tests substitute fakes.</summary>
public interface IApiKeyProtector
{
  /// <summary>Returns the storage form of <paramref name="secret"/> (opaque, not
  ///     human-readable). The result is what <see cref="Unprotect"/> expects.</summary>
  string Protect(string secret);

  /// <summary>Recovers the plaintext secret behind <paramref name="storedValue"/>, or
  ///     null when it cannot be decrypted (corrupted or foreign blob). A null result
  ///     means "treat the secret as unconfigured", never a crash.</summary>
  string? Unprotect(string storedValue);
}
