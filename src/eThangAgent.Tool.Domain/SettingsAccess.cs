using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>One configured entry in a preference list: the path and whether it is enabled.</summary>
public sealed record SettingEntry(string Path, bool Enabled);

/// <summary>The settings seam: the model's door to the preference lists the user edits in the
///     Settings dialogs - session files, skill directories, and workflow directories, at the
///     global scope or the open workspace's. The tool in this domain parses and renders; the
///     implementation owns the preference keys, the stored shape, and the write.
///     <para>TRUSTED DIRECTORIES ARE NOT HERE, by design: approving an external root is a
///     permission decision the user makes, not a setting the model may grant itself.</para></summary>
public interface ISettingsAccess
{
  /// <summary>The entries configured for one kind at one scope, in stored order.</summary>
  Task<Result<IReadOnlyList<SettingEntry>>> ListAsync(string kind, string scope, CancellationToken ct = default);

  /// <summary>Adds one entry (enabled) or enables an existing one; returns the stored path.</summary>
  Task<Result<string>> AddAsync(string kind, string scope, string path, CancellationToken ct = default);

  /// <summary>Removes one entry by path; returns the removed path.</summary>
  Task<Result<string>> RemoveAsync(string kind, string scope, string path, CancellationToken ct = default);
}
