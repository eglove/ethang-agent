using CsCheck;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL.Tests;

/// <summary>A warm capture is indistinguishable from a cold one over arbitrary trees, and
///     after an arbitrary rewrite the change report names exactly the files whose bytes
///     moved - a rewrite that kept the bytes reports nothing even though its timestamp
///     moved.</summary>
[Trait("Category", "Property")]
public sealed class WorkspaceSnapshotReusePropertyTests : IDisposable
{
  private static readonly DateTime Stamp = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
  private readonly string _root = TestTempRoot.CreateDirectory("ethang-snapshot-prop").FullName;

  public void Dispose()
  {
    try
    {
      Directory.Delete(_root, recursive: true);
    }
    catch (IOException)
    {
      // best-effort temp cleanup
    }
    catch (UnauthorizedAccessException)
    {
      // best-effort temp cleanup
    }

    GC.SuppressFinalize(this);
  }

  private static readonly Gen<(string Name, string Before, string After)> GenFile =
      from directory in Gen.Int[0, 2]
      from index in Gen.Int[0, 4]
      from before in Gen.String[Gen.Char['a', 'c'], 0, 8]
      from after in Gen.String[Gen.Char['a', 'c'], 0, 8]
      select ((directory == 0 ? "" : "d" + directory + "/") + "f" + index, before, after);

  private static readonly Gen<(string Name, string Before, string After)[]> GenTree =
      GenFile.Array[1, 4].Select(files => files
          .GroupBy(file => file.Name)
          .Select(group => group.First())
          .ToArray());

  [Fact]
  public void Capture_WarmAgainstCold_AgreesOnTheTree_AndReportsExactlyTheRewrittenFiles()
  {
    GenTree.Sample(tree =>
    {
      string dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
      _ = Directory.CreateDirectory(dir);
      try
      {
        DirectWorkspaceSnapshotAccess access = new();
        foreach ((string name, string before, _) in tree)
        {
          string path = Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar));
          _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
          File.WriteAllText(path, before);
          File.SetLastWriteTimeUtc(path, Stamp);
        }

        WorkspaceSnapshot cold = access.CaptureAsync(dir, TestContext.Current.CancellationToken)
            .GetAwaiter().GetResult();
        WorkspaceSnapshot warm = access.CaptureAsync(dir, cold, TestContext.Current.CancellationToken)
            .GetAwaiter().GetResult();
        Assert.Equal(cold.Digest, warm.Digest);
        Assert.True(warm.IsComplete);

        List<string> expected = [.. tree
            .Where(file => !string.Equals(file.Before, file.After, StringComparison.Ordinal))
            .Select(file => file.Name)
            .OrderBy(name => name, StringComparer.Ordinal)];

        foreach ((string name, _, string after) in tree)
        {
          string path = Path.Combine(dir, name.Replace('/', Path.DirectorySeparatorChar));
          File.WriteAllText(path, after);
          File.SetLastWriteTimeUtc(path, Stamp.AddSeconds(1));
        }

        WorkspaceSnapshot rewritten = access.CaptureAsync(dir, warm, TestContext.Current.CancellationToken)
            .GetAwaiter().GetResult();
        WorkspaceChangeSet changes = warm.DiffTo(rewritten);

        List<string> actual = [.. changes.Modified.OrderBy(name => name, StringComparer.Ordinal)];
        Assert.True(expected.SequenceEqual(actual),
            $"expected modified [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
        Assert.Empty(changes.Added);
        Assert.Empty(changes.Removed);
      }
      finally
      {
        Directory.Delete(dir, recursive: true);
      }
    });
  }
}
