namespace eThangAgent.ToolDomain;

/// <summary>Directory names a workspace walk never descends into: version-control internals,
///     build output, dependency folders, and tool caches. Every tool that walks the workspace
///     tree shares this list so the exclusions cannot drift between them.</summary>
public static class WorkspaceTreeExclusions
{
  private static readonly string[] Names =
  [
    ".git", ".svn", ".hg",
    "bin", "obj", "node_modules", "packages", "bower_components",
    ".worktrees", ".venv", "__pycache__", ".idea", ".vs", ".vscode",
    "dist", "target", "coverage",
    ".astro", ".wrangler", ".next", ".nuxt", ".turbo", ".cache", ".parcel-cache",
    ".pytest_cache", ".mypy_cache", ".ruff_cache", ".gradle", ".terraform",
  ];

  /// <summary>True when the directory's own name is an excluded one. Matched as a whole
  ///     segment, so 'obj' never excludes a directory called 'objects'.</summary>
  /// <param name="directory">A directory path, or a bare directory name.</param>
  public static bool IsExcluded(string directory)
  {
    ArgumentNullException.ThrowIfNull(directory);
    return Names.Contains(Path.GetFileName(directory), StringComparer.OrdinalIgnoreCase);
  }
}
