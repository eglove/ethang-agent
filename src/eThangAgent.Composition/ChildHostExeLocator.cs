namespace eThangAgent.Composition;

/// <summary>Locates the ChildHost executable in EITHER layout: under a repo root
///     (the dev layout: probe the live output, fall back to Release) or NEXT TO THE APP
///     (the deployed layout: the host ships beside the app it serves). Configuration-
///     agnostic resolution matters because the caller's own build configuration does not
///     determine which configuration the host project was last built in — CI builds
///     Release only, dev machines usually Debug. A Debug-only probe returned a path that
///     does not exist and every remote-host session failed at spawn (run 33987882753).
///     <para>The deployed layout exists because a published app has NO repo above it: the
///     repo-only probe walked past the filesystem root and the caller dereferenced the
///     null — the 2026-10-21 crash that killed the app on workspace open.</para></summary>
public static class ChildHostExeLocator
{
  private static readonly string[] ConfigurationPreference = ["Debug", "Release"];

  /// <summary>The host project's target framework folder, which is the live output shape.
  ///     </summary>
  private const string LiveTfm = "net11.0-windows10.0.19041.0";

  /// <summary>The host executable's file name.</summary>
  public const string HostExeName = "eThangAgent.ChildHost.exe";

  public static string ResolveFromRepoRoot(string repoRoot) =>
      ResolveFromRepoRoot(repoRoot, ConfigurationPreference);

  /// <summary>Core probe with the configuration order injected for tests.</summary>
  public static string ResolveFromRepoRoot(string repoRoot, IReadOnlyList<string> configurationPreference)
  {
    ArgumentNullException.ThrowIfNull(configurationPreference);
    // TFM folders: the project targets net11.0-windows10.0.19041.0 (the live output shape);
    // the two older shapes linger on dev machines only.
    string[] tfmPreference = [LiveTfm, "net11.0-windows", "net10.0-windows"];
    foreach (string configuration in configurationPreference)
    {
      foreach (string tfm in tfmPreference)
      {
        string candidate = Path.Combine(repoRoot, "src", "eThangAgent.ChildHost", "bin", configuration, tfm, "eThangAgent.ChildHost.exe");
        if (File.Exists(candidate))
        {
          return candidate;
        }
      }
    }

    // No built host found: return the live-shape location so the caller's
    // not-found error names where the build actually lands.
    return Path.Combine(repoRoot, "src", "eThangAgent.ChildHost", "bin", configurationPreference[0], LiveTfm, "eThangAgent.ChildHost.exe");
  }

  /// <summary>The checkout that CONTAINS the given assembly, or null when the assembly
  ///     lives outside any checkout (a published app). The null is an ordinary answer,
  ///     never a fault: the deployed layout is the fallback, not a failure.</summary>
  public static string? FindRepoRoot(string assemblyLocation)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(assemblyLocation);
    DirectoryInfo? dir = new(assemblyLocation);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "eThangAgent.slnx")))
    {
      dir = dir.Parent;
    }

    return dir?.FullName;
  }

  /// <summary>The DEPLOYED layout: the host ships NEXT TO THE APP, so a published build
  ///     finds the host it was shipped with without a repo above it. The Desktop project
  ///     references the host project, so every build and publish output carries the exe
  ///     beside the app's own.</summary>
  public static string ResolveFromAppDirectory(string appDirectory)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(appDirectory);
    return Path.Combine(appDirectory, HostExeName);
  }

  /// <summary>The resolution ORDER: the copy shipped NEXT TO THE APP first, then the
  ///     repo's live build output (the dev layout, for a caller that ships no host of
  ///     its own — a test host, for instance). A null repo root is an ORDINARY case,
  ///     not a failure: a published app has no repo above it, and the deployed copy is
  ///     the answer. When neither candidate exists, the DEPLOYED path is returned so the
  ///     caller's not-found error names where the host is expected to live.
  ///     <para>THE SHIPPED COPY WINS because it is the SAME BUILD as the app. The wire
  ///     protocol between them (the root-turn envelopes, the session-id stamp) is
  ///     versioned by BUILD and never negotiated, so a host from another build fails in
  ///     ways that look like product bugs: a Release app that picked the repo's Debug
  ///     output launched whatever that folder last held, and a stale host answered
  ///     every turn with "this conversation host is not bound to a root session" while
  ///     the app looked for a wiring fault (2026-10-22). The repo output stays the
  ///     fallback so a developer who builds only the host project can still point the
  ///     app at it (the host-exe-path override).</para></summary>
  public static string Resolve(string? repoRoot, string appDirectory)
  {
    string deployed = ResolveFromAppDirectory(appDirectory);
    if (File.Exists(deployed))
    {
      return deployed;
    }

    if (string.IsNullOrWhiteSpace(repoRoot))
    {
      return deployed;
    }

    string fromRepo = ResolveFromRepoRoot(repoRoot);
    return File.Exists(fromRepo) ? fromRepo : deployed;
  }
}
