using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The endpoint-refusal ledger: a 4xx that names the provider which refused is
///     recorded against the model and provider, expires, and is pruned once it has expired.
///     <para>ROWS ARE WRITTEN THROUGH THE PRODUCTION STORE and read through the production
///     query, so a column shape that drifted between the two fails here rather than in a live
///     session.</para></summary>
public sealed class SqliteEndpointRefusalStoreTests : IDisposable
{
  private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
  private const string Workspace = "ws-1";
  private const string Model = "moonshotai/kimi-k3.1-pro";

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteEndpointRefusalStore _store;

  public SqliteEndpointRefusalStoreTests()
  {
    _database = new AppDatabase(_dbPath);
    _store = new SqliteEndpointRefusalStore(_database);
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch { }
#pragma warning restore CA1031, S108
  }

  private static CancellationToken Ct => TestContext.Current.CancellationToken;

  private Task<Result<bool>> Record(string provider, DateTimeOffset expiresAt,
      string model = Model, string workspace = Workspace)
      => _store.RecordAsync(workspace,
          new EndpointRefusal(model, provider, "RateLimited", Now, expiresAt), Ct);

  private async Task<EndpointRefusals> ReadAt(DateTimeOffset now)
      => (await _store.ReadAsync(Workspace, now, Ct).ConfigureAwait(true)).Value
          ?? EndpointRefusals.None;

  [Fact]
  public async Task ARecordedRefusal_DropsThatProvidersEndpoints()
  {
    _ = await Record("Sail Research", Now.AddMinutes(5)).ConfigureAwait(true);
    EndpointRefusals refusals = await ReadAt(Now).ConfigureAwait(true);

    ModelProviderEntry sail = Endpoint("sail-research/fp4", "Sail Research");
    ModelProviderEntry other = Endpoint("parasail/fp4", "Parasail");

    Assert.Equal(["parasail/fp4"],
        refusals.Reachable([sail, other], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public async Task AnExpiredRefusal_IsNotReadBack()
  {
    _ = await Record("Sail Research", Now.AddSeconds(-1)).ConfigureAwait(true);
    EndpointRefusals refusals = await ReadAt(Now).ConfigureAwait(true);
    ModelProviderEntry sail = Endpoint("sail-research/fp4", "Sail Research");

    Assert.Equal(["sail-research/fp4"],
        refusals.Reachable([sail], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public async Task ARefusalRecordedForAnotherWorkspace_IsNotRead()
  {
    _ = await Record("Sail Research", Now.AddMinutes(5), workspace: "ws-other")
        .ConfigureAwait(true);

    EndpointRefusals refusals = await ReadAt(Now).ConfigureAwait(true);
    ModelProviderEntry sail = Endpoint("sail-research/fp4", "Sail Research");

    Assert.Equal(["sail-research/fp4"],
        refusals.Reachable([sail], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public async Task RecordingTheSameProviderTwice_KeepsOneRow_WithTheLaterExpiry()
  {
    _ = await Record("Sail Research", Now.AddMinutes(1)).ConfigureAwait(true);
    _ = await Record("Sail Research", Now.AddMinutes(9)).ConfigureAwait(true);

    // The later refusal wins: a provider that refuses again has just told us it is still out
    // of capacity, and keeping the earlier expiry would re-try it sooner than it asked.
    EndpointRefusals refusals = await ReadAt(Now.AddMinutes(5)).ConfigureAwait(true);
    ModelProviderEntry sail = Endpoint("sail-research/fp4", "Sail Research");
    ModelProviderEntry other = Endpoint("parasail/fp4", "Parasail");

    Assert.Equal(["parasail/fp4"],
        refusals.Reachable([sail, other], Now.AddMinutes(5)).Select(e => e.Variant.Slug));
  }

  [Fact]
  public async Task Purging_RemovesOnlyExpiredRows()
  {
    _ = await Record("Expired", Now.AddSeconds(-1)).ConfigureAwait(true);
    _ = await Record("Live", Now.AddMinutes(5)).ConfigureAwait(true);

    int purged = await _store.PurgeExpiredAsync(Now, Ct).ConfigureAwait(true);
    EndpointRefusals refusals = await ReadAt(Now).ConfigureAwait(true);
    ModelProviderEntry live = Endpoint("x/fp4", "Live");
    ModelProviderEntry gone = Endpoint("y/fp4", "Expired");

    // The purged row was the expired one, so its provider is reachable again while the live
    // refusal still holds: purging removes evidence nothing will consult, not evidence in force.
    Assert.Equal(1, purged);
    Assert.Equal(["y/fp4"],
        refusals.Reachable([live, gone], Now).Select(e => e.Variant.Slug));
  }

  [Fact]
  public async Task NoRows_ReadsAsNoRefusals()
  {
    EndpointRefusals refusals = await ReadAt(Now).ConfigureAwait(true);
    ModelProviderEntry sail = Endpoint("sail-research/fp4", "Sail Research");

    Assert.Equal(["sail-research/fp4"],
        refusals.Reachable([sail], Now).Select(e => e.Variant.Slug));
  }

  private static ModelProviderEntry Endpoint(string slug, string provider)
      => new(Model, provider, 1e-7m, 1e-8m, 2e-7m, 128_000, 8_192,
          SupportsToolUse: true, SupportsVision: false, SupportsTextOutput: true,
          IntelligenceScore: null, CodingScore: null, AgenticScore: null,
          LatencyMs: null, ThroughputTokensPerSec: null, Description: null)
      {
        Variant = new EndpointVariant(slug),
      };
}
