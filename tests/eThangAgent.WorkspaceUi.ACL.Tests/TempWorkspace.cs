using eThangAgent.TestSupport;

namespace eThangAgent.WorkspaceUi.ACL.Tests;

/// <summary>A workspace on disk for the life of one test, removed when the test ends.
///     <para>THE UI IS AUTHORED CONTENT, so a test that exercises it needs real files in a
///     real directory: the compiler resolves imports from the filesystem, and a fake one
///     would prove nothing about whether a workspace's source actually compiles.</para>
///     </summary>
internal sealed class TempWorkspace : IDisposable
{
  private bool _disposed;

  /// <summary>Creates an empty workspace.</summary>
  public TempWorkspace() => Root = TestTempRoot.CreateDirectory("ethang-ui-test").FullName;

  /// <summary>The workspace root.</summary>
  public string Root { get; }

  /// <summary>Writes one file, creating the directories it needs.</summary>
  /// <param name="relativePath">The path, relative to the root, with forward slashes.</param>
  /// <param name="content">The file's text.</param>
  /// <returns>The absolute path written.</returns>
  public string Write(string relativePath, string content)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
    ArgumentNullException.ThrowIfNull(content);

    string path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
    return path;
  }

  /// <summary>Writes a UI entry module under <c>.ethang/ui</c>.</summary>
  /// <param name="source">The module's text.</param>
  /// <returns>The absolute path written.</returns>
  public string WriteUi(string source) => Write(".ethang/ui/main.ts", source);

  /// <inheritdoc />
  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    try
    {
      Directory.Delete(Root, true);
    }
    catch (IOException)
    {
      // A directory the OS still holds is the OS's to collect.
    }
    catch (UnauthorizedAccessException)
    {
      // As above.
    }

    GC.SuppressFinalize(this);
  }
}
