using CsCheck;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.FileSystem.ACL.Tests;

/// <summary>Multi-hunk edits are all or nothing over arbitrary input: a hunk that does not
///     match leaves the file byte-identical, and a run that succeeds applied every hunk.
///     </summary>
[Trait("Category", "Property")]
public sealed class HunkEditPropertyTests : IDisposable
{
  private readonly string _root = TestTempRoot.CreateDirectory("ethang-hunk-prop").FullName;
  private readonly DirectFileSystemAccess _access = new(TextConventionStub.For(LineEnding.Lf));

  public void Dispose()
  {
    _access.Dispose();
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

  private static readonly Gen<string> GenLine =
      Gen.Int[0, 4].Select(i => new[] { "alpha", "beta", "gamma", "delta", "alpha beta" }[i]);

  private static readonly Gen<EditHunk> GenHunk =
      from anchor in GenLine
      from replacement in GenLine
      from all in Gen.Bool
      select new EditHunk(anchor, replacement, all, all ? 0 : 1);

  private static readonly Gen<(string[] Lines, EditHunk[] Hunks)> GenCase =
      from lines in GenLine.Array[1, 6]
      from count in Gen.Int[1, 3]
      from hunks in GenHunk.Array[count, count]
      select (lines, hunks);

  [Fact]
  public void ReplaceHunks_ArbitraryHunks_AppliesEveryHunkOrChangesNothing()
  {
    GenCase.Sample(item =>
    {
      string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".txt");
      string before = string.Join('\n', item.Lines);
      File.WriteAllText(path, before);

      Result<HunkReplaceOutcome> result = _access
          .ReplaceHunksAsync(path, item.Hunks, TestContext.Current.CancellationToken)
          .GetAwaiter()
          .GetResult();

      string after = File.ReadAllText(path);
      if (result.IsSuccess)
      {
        Assert.All(result.Value.ReplacedPerHunk, count => Assert.True(count >= 1));
      }
      else
      {
        Assert.Equal(before, after);
      }

      File.Delete(path);
    });
  }
}
