namespace eThangAgent.ToolDomain.Tests;

// The reuse path a warm capture walks through: a fingerprint that carries the hash an
// earlier capture recorded is indistinguishable from a fresh one when the bytes agree,
// and the snapshot it belongs to keeps the same identity and diff.
public class WorkspaceSnapshotReuseTests
{
  private static readonly DateTimeOffset Stamp = new(2026, 10, 25, 10, 0, 0, TimeSpan.Zero);

  [Fact]
  public void Fingerprint_ReusedHash_AgreesWithAFreshFingerprintOfTheSameBytes()
  {
    WorkspaceFileFingerprint fresh = new(7, Stamp.UtcDateTime, 0xABCDEF);
    WorkspaceFileFingerprint reused = new(7, Stamp.UtcDateTime, fresh.ContentHash);

    Assert.True(fresh.SameContentAs(reused));
    Assert.True(reused.SameContentAs(fresh));
  }

  [Fact]
  public void Snapshot_WithReusedHashes_KeepsTheFreshSnapshotsDigest()
  {
    WorkspaceSnapshot fresh = Create("src/a.cs", 7, Stamp.UtcDateTime, 0xABCDEF);
    WorkspaceSnapshot reused = Create("src/a.cs", 7, Stamp.UtcDateTime, fresh.Files["src/a.cs"].ContentHash);

    Assert.Equal(fresh.Digest, reused.Digest);
    Assert.True(fresh.DiffTo(reused).IsEmpty);
  }

  [Fact]
  public void Snapshot_FingerprintWithoutAHash_DecidesOnMetadata()
  {
    WorkspaceSnapshot before = Create("big.bin", 2_000_000, Stamp.UtcDateTime, hash: null);
    WorkspaceSnapshot sameMetadata = Create("big.bin", 2_000_000, Stamp.UtcDateTime, hash: null);
    WorkspaceSnapshot movedStamp = Create("big.bin", 2_000_000, Stamp.AddSeconds(1).UtcDateTime, hash: null);

    Assert.True(before.DiffTo(sameMetadata).IsEmpty);
    Assert.Equal(["big.bin"], before.DiffTo(movedStamp).Modified);
  }

  private static WorkspaceSnapshot Create(string path, long length, DateTime lastWrite, ulong? hash) =>
      WorkspaceSnapshot.Create("C:\\\\ws",
          new Dictionary<string, WorkspaceFileFingerprint>(StringComparer.OrdinalIgnoreCase)
          {
            [path] = new(length, lastWrite, hash),
          });
}
