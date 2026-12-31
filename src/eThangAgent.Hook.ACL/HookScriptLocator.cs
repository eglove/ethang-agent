using eThangAgent.HookDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Hook.ACL;

/// <summary>Finds a workspace's hook scripts: what the hooks directory holds, and which of its
///     scripts name no known hook point.</summary>
public sealed class HookScriptLocator(string? workspaceRoot)
{
  /// <summary>The workspace root, or null when the host has none.</summary>
  public string? WorkspaceRoot { get; } = workspaceRoot;

  /// <summary>Lists the hook scripts the hooks directory holds and the script names that match
  ///     no known hook point.</summary>
  /// <param name="ct">Cancellation.</param>
  public Task<Result<HookScriptListing>> ListAsync(CancellationToken ct = default)
  {
    _ = ct;
    if (WorkspaceRoot is not { } root || !Directory.Exists(root))
    {
      return Task.FromResult(Result.Success(HookScriptListing.Empty));
    }

    string directory = Path.Combine(root, HookConvention.RelativeDirectory);
    if (!Directory.Exists(directory))
    {
      return Task.FromResult(Result.Success(HookScriptListing.Empty));
    }

    List<HookScript> scripts = [];
    List<string> unknown = [];
    foreach (string file in Directory.GetFiles(directory, $"*{HookConvention.Extension}"))
    {
      string name = Path.GetFileNameWithoutExtension(file);
      HookPoint? point = HookPoint.All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
      if (point is null)
      {
        unknown.Add(name);
        continue;
      }
      scripts.Add(new HookScript(point, file));
    }

    return Task.FromResult(Result.Success(new HookScriptListing(
        [.. scripts.OrderBy(s => s.Point.Name, StringComparer.Ordinal)],
        [.. unknown.Order(StringComparer.Ordinal)])));
  }
}

/// <summary>One located hook script: the hook point it serves and its path on disk.</summary>
public sealed record HookScript(HookPoint Point, string Path);

/// <summary>The hooks directory's contents: scripts whose names name a hook point, and script
///     names that match no known hook point.</summary>
public sealed record HookScriptListing(IReadOnlyList<HookScript> Scripts, IReadOnlyList<string> UnknownNames)
{
  /// <summary>An empty listing.</summary>
  public static HookScriptListing Empty { get; } = new([], []);
}
