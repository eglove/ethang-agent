namespace eThangAgent.SharedKernel;

/// <summary>The harness's public source repository: the single place the project's
///     URL is stated. Every surface that names the harness's origin — the OpenRouter
///     app-attribution referer and the session bootstrap — reads it from here.</summary>
public static class HarnessOrigin
{
  /// <summary>The canonical repository URL.</summary>
#pragma warning disable S1075 // the harness's public repository, not a machine-local path
  public const string RepositoryUrl = "https://github.com/eThang-Org/ethang-agent";
#pragma warning restore S1075

  /// <summary>The harness's display name.</summary>
  public const string Name = "eThang Agent";
}
