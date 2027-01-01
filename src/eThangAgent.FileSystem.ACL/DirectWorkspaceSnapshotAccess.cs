using System.Security.Cryptography;
using eThangAgent.ToolDomain;

// Named decision (CA1849): a workspace snapshot is local-disk directory enumeration and
// small-file hashing. Sync APIs inside the async wrapper keep the walk simple without
// meaningful thread blocking - the exec path already runs off the UI thread, and the walk
// reads length and last-write time from the directory listing itself, hashing only files
// whose metadata moved since the previous snapshot.
#pragma warning disable CA1849 // Call async methods when in an async method
namespace eThangAgent.FileSystem.ACL;

/// <summary>Content-true workspace snapshots over the local file system.
///     <para>WHY CONTENT AND NOT METADATA: the defect this exists to catch is a
///     read-modify-write whose anchor did not match - the file is written back
///     byte-identical, so its last-write time moves and its content does not. A
///     metadata-only comparison calls that a change and the report becomes a confident
///     lie. Content hashing is the only evidence that distinguishes the two.</para>
///     <para>EXCLUSIONS are load-bearing rather than an optimisation, for the same reason
///     the Git view excludes them: a <c>dotnet build</c> inside an exec script writes
///     thousands of files under <c>bin</c>/<c>obj</c>, and without pruning the report
///     would drown the one file the model actually edited. The trade is deliberate and
///     documented - a write INTO a build-output directory is not reported.</para>
///     <para>Matched as whole path SEGMENTS, case-insensitively, so a directory called
///     <c>objects</c> is never excluded by <c>obj</c>.</para></summary>
public sealed class DirectWorkspaceSnapshotAccess : IWorkspaceSnapshotAccess
{
  /// <summary>Directory names never walked into. Build output, VCS internals,
  ///     dependency trees, and tool caches - the trees that change by the thousand
  ///     without the model having touched anything.</summary>
  internal static readonly IReadOnlyList<string> ExcludedDirectories =
  [
    ".git", ".svn", ".hg",
    "bin", "obj", "node_modules", "packages",
    ".worktrees", ".venv", "venv", "__pycache__",
    ".idea", ".vs", ".vscode", ".nuget",
  ];

  /// <inheritdoc />
  public Task<WorkspaceSnapshot> CaptureAsync(string workspaceRoot, CancellationToken ct = default) =>
      CaptureAsync(workspaceRoot, previous: null, ct);

  /// <inheritdoc />
  /// <remarks>A file whose length and last-write time are unchanged since
  ///     <paramref name="previous"/> cannot have different content, so its recorded hash is
  ///     reused instead of the file being read again; only a file whose metadata moved is
  ///     hashed.
  ///     <para>The comparison stays content-true: a rewrite that left the bytes alone still
  ///     moves the last-write time, so the file is re-hashed and the report sees identical
  ///     content.</para></remarks>
  public Task<WorkspaceSnapshot> CaptureAsync(string workspaceRoot, WorkspaceSnapshot? previous,
      CancellationToken ct = default)
  {
    if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
    {
      // An unreadable tree is not an empty one (see WorkspaceSnapshot.Unavailable).
      return Task.FromResult(WorkspaceSnapshot.Unavailable(workspaceRoot ?? string.Empty));
    }

    IReadOnlyDictionary<string, WorkspaceFileFingerprint>? known =
        previous is not null && string.Equals(previous.Root, workspaceRoot, StringComparison.OrdinalIgnoreCase)
            ? previous.Files
            : null;
    Dictionary<string, WorkspaceFileFingerprint> files = [with(StringComparer.OrdinalIgnoreCase)];
    bool complete = Walk(new DirectoryInfo(workspaceRoot), string.Empty, files, known, ct);
    return Task.FromResult(WorkspaceSnapshot.Create(workspaceRoot, files, complete));
  }

  /// <summary>Depth-first walk with segment-aware pruning. Each directory is enumerated
  ///     through <see cref="DirectoryInfo"/>: the entries carry length and last-write time
  ///     from the directory listing itself, with no stat per file. Returns false when the
  ///     walk stopped early - the file cap was reached or a subtree could not be read - so
  ///     the snapshot never claims to be complete when it is not. <paramref name="known"/> is
  ///     the earlier walk's evidence, reused for a file whose metadata has not moved.
  ///     <paramref name="relativePrefix"/> is the directory's '/'-separated path relative to
  ///     the workspace root, empty at the root.</summary>
  private static bool Walk(DirectoryInfo directory, string relativePrefix,
      Dictionary<string, WorkspaceFileFingerprint> files,
      IReadOnlyDictionary<string, WorkspaceFileFingerprint>? known, CancellationToken ct)
  {
    ct.ThrowIfCancellationRequested();
    bool complete = true;

    try
    {
      foreach (FileInfo file in directory.EnumerateFiles())
      {
        if (files.Count >= WorkspaceSnapshotLimits.MaxFiles)
        {
          return false;
        }

        string relative = relativePrefix + file.Name;
        if (Fingerprint(file, known, relative) is { } fingerprint)
        {
          files[relative] = fingerprint;
        }
      }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return false;
    }

    List<DirectoryInfo> subdirectories;
    try
    {
      subdirectories = [.. directory.EnumerateDirectories()];
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return false;
    }

    foreach (DirectoryInfo child in subdirectories)
    {
      if (ExcludedDirectories.Contains(child.Name, StringComparer.OrdinalIgnoreCase))
      {
        continue;
      }

      complete &= Walk(child, relativePrefix + child.Name + "/", files, known, ct);
    }

    return complete;
  }

  /// <summary>One file's fingerprint, or null when it could not be read. The length and
  ///     last-write time come from <paramref name="info"/>'s directory-listing data.
  ///     <para>The hash is reused when <paramref name="known"/> holds this path at the same
  ///     length and last-write time, since identical metadata means the file has not been
  ///     written since. Anything else is hashed, so the fingerprint is always true of the bytes
  ///     on disk.</para></summary>
  private static WorkspaceFileFingerprint? Fingerprint(FileInfo info,
      IReadOnlyDictionary<string, WorkspaceFileFingerprint>? known, string relative)
  {
    try
    {
      long length = info.Length;
      DateTime lastWrite = info.LastWriteTimeUtc;
      if (known is not null && known.TryGetValue(relative, out WorkspaceFileFingerprint earlier)
          && earlier.Length == length && earlier.LastWriteUtc == lastWrite)
      {
        return new WorkspaceFileFingerprint(length, lastWrite, earlier.ContentHash);
      }

      ulong? hash = length <= WorkspaceSnapshotLimits.MaxHashedBytes ? Hash(info.FullName) : null;
      return new WorkspaceFileFingerprint(length, lastWrite, hash);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return null;
    }
  }

  /// <summary>The file's content hash, or null when it cannot be read. SHA-256 truncated
  ///     to 64 bits: this answers 'is this the same content', not 'is this file
  ///     authentic', so collision resistance beyond 64 bits buys nothing a change report
  ///     can use, and the shorter digest keeps the tree digest cheap to fold.</summary>
  private static ulong? Hash(string path)
  {
    try
    {
      using FileStream stream = File.OpenRead(path);
      Span<byte> digest = stackalloc byte[32];
      _ = SHA256.HashData(stream, digest);
      return BitConverter.ToUInt64(digest[..8]);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
      return null;
    }
  }
}
