using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The installation record store: what was installed, from where, at which scope,
///     and that a removal drops the record.</summary>
public sealed class SqliteSkillInstallationStoreTests : IDisposable
{
  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _db;
  private readonly SqliteSkillInstallationStore _store;

  public SqliteSkillInstallationStoreTests()
  {
    _db = new AppDatabase(_dbPath);
    _store = new SqliteSkillInstallationStore(_db);
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108
    try
    {
      File.Delete(_dbPath);
    }
    catch
    {
    }
#pragma warning restore CA1031, S108
  }

  private static SkillInstallation Record(string kind, string name, string scope, string? workspaceId) =>
      new(kind, name, scope, workspaceId, "C:/skills/" + name, "owner/repo", "model",
          new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));

  [Fact]
  public async Task Record_ThenList_ReturnsTheRow_ScopedToTheWorkspace()
  {
    _ = await _store.RecordAsync(Record("skill", "alpha", "workspace", "ws-a"), TestContext.Current.CancellationToken);
    _ = await _store.RecordAsync(Record("skill", "beta", "global", null), TestContext.Current.CancellationToken);
    Result<IReadOnlyList<SkillInstallation>> listed = await _store.ListAsync("ws-a", TestContext.Current.CancellationToken);
    Assert.True(listed.IsSuccess);
    Assert.Equal(["alpha", "beta"], listed.Value.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal));

    Result<IReadOnlyList<SkillInstallation>> other = await _store.ListAsync("ws-b", TestContext.Current.CancellationToken);
    Assert.True(other.IsSuccess);
    Assert.Equal(["beta"], other.Value.Select(i => i.Name));
  }

  [Fact]
  public async Task Record_Twice_ForTheSameArtifact_ReplacesTheRow()
  {
    _ = await _store.RecordAsync(Record("skill", "alpha", "workspace", "ws-a"), TestContext.Current.CancellationToken);
    _ = await _store.RecordAsync(Record("skill", "alpha", "workspace", "ws-a") with { SourceAddress = "owner/other" },
        TestContext.Current.CancellationToken);
    Result<IReadOnlyList<SkillInstallation>> listed = await _store.ListAsync("ws-a", TestContext.Current.CancellationToken);
    Assert.True(listed.IsSuccess);
    Assert.Equal("owner/other", Assert.Single(listed.Value).SourceAddress);
  }

  [Fact]
  public async Task Remove_DropsTheRecord_AndAMissingRecordIsNotAnError()
  {
    _ = await _store.RecordAsync(Record("skill", "alpha", "workspace", "ws-a"), TestContext.Current.CancellationToken);
    Result<bool> removed = await _store.RemoveAsync("skill", "alpha", "ws-a", TestContext.Current.CancellationToken);
    Assert.True(removed.IsSuccess);
    Assert.True(removed.Value);
    Result<IReadOnlyList<SkillInstallation>> listed = await _store.ListAsync("ws-a", TestContext.Current.CancellationToken);
    Assert.True(listed.IsSuccess);
    Assert.Empty(listed.Value);

    Result<bool> again = await _store.RemoveAsync("skill", "alpha", "ws-a", TestContext.Current.CancellationToken);
    Assert.True(again.IsSuccess);
    Assert.False(again.Value);
  }
}
