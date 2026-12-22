using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

/// <summary>The experiment gate: it reports the open predictions in the ledgers THIS session
///     wrote to, and nothing else. Advisory by contract - a null line means there is nothing to
///     say.</summary>
public class ExperimentGateTests
{
  private const string Key = "sci.alpha/ledger";

  private static ExperimentGate Make(ISessionExperimentSlugs slugs, params (string Key, string Value)[] ledgers)
  {
    FakeLedgerStore store = new();
    foreach ((string key, string value) in ledgers)
    {
      store.Seed(key, value);
    }

    return new ExperimentGate(store, slugs);
  }

  [Fact]
  public async Task NoTouchedLedgers_NoNudgeAndNoWarning()
  {
    ExperimentGate gate = Make(new SessionExperimentSlugs());

    Assert.Null(await gate.NudgeLineAsync(ct: TestContext.Current.CancellationToken));
    Assert.Null(await gate.WarningLineAsync(ct: TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task TouchedLedgerWithOpenPrediction_NudgeNamesTheKeyAndThePrediction()
  {
    SessionExperimentSlugs slugs = new();
    slugs.Touch("alpha");
    ExperimentGate gate = Make(slugs, (Key,
        "hypothesis 1: H\nprediction 1 (hypothesis 1): P \u2014 falsified by: dotnet test --filter Slow"));

    string? nudge = await gate.NudgeLineAsync(ct: TestContext.Current.CancellationToken);

    Assert.NotNull(nudge);
    Assert.StartsWith("[experiment gate]", nudge, StringComparison.Ordinal);
    Assert.Contains("1 open prediction(s) in sci.alpha/ledger", nudge, StringComparison.Ordinal);
    Assert.Contains("prediction 1: P \u2014 falsified by: dotnet test --filter Slow", nudge, StringComparison.Ordinal);
    Assert.Contains("Note for your completion claim", nudge, StringComparison.Ordinal);
    Assert.Contains("not a stop instruction", nudge, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TouchedLedgerAllClosed_NoNudge()
  {
    SessionExperimentSlugs slugs = new();
    slugs.Touch("alpha");
    ExperimentGate gate = Make(slugs, (Key,
        "hypothesis 1: H\nprediction 1 (hypothesis 1): P \u2014 falsified by: cmd\n" +
        "verdict 1 (prediction 1): confirmed \u2014 ev"));

    Assert.Null(await gate.NudgeLineAsync(ct: TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task UntouchedLedgerWithOpenPrediction_NotReported()
  {
    ExperimentGate gate = Make(new SessionExperimentSlugs(), (Key,
        "hypothesis 1: H\nprediction 1 (hypothesis 1): P \u2014 falsified by: cmd"));

    Assert.Null(await gate.NudgeLineAsync(ct: TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task TouchedLedgerReadFails_GateStandsDown()
  {
    SessionExperimentSlugs slugs = new();
    slugs.Touch("alpha");
    FakeLedgerStore store = new() { ReadFailure = new DomainError("StoreDown", "unavailable") };
    ExperimentGate gate = new(store, slugs);

    Assert.Null(await gate.NudgeLineAsync(ct: TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task TwoTouchedLedgers_BothNamed()
  {
    SessionExperimentSlugs slugs = new();
    slugs.Touch("alpha");
    slugs.Touch("beta");
    ExperimentGate gate = Make(slugs,
        (Key, "hypothesis 1: H\nprediction 1 (hypothesis 1): P \u2014 falsified by: cmd"),
        ("sci.beta/ledger", "hypothesis 1: H\nprediction 1 (hypothesis 1): Q \u2014 falsified by: cmd2"));

    string? nudge = await gate.NudgeLineAsync(ct: TestContext.Current.CancellationToken);

    Assert.NotNull(nudge);
    Assert.Contains("sci.alpha/ledger", nudge, StringComparison.Ordinal);
    Assert.Contains("sci.beta/ledger", nudge, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TouchedLedgerWithOpenPrediction_WarningNamesThePredictionAndProceeds()
  {
    SessionExperimentSlugs slugs = new();
    slugs.Touch("alpha");
    ExperimentGate gate = Make(slugs, (Key,
        "hypothesis 1: H\nprediction 1 (hypothesis 1): P \u2014 falsified by: cmd"));

    string? warning = await gate.WarningLineAsync(ct: TestContext.Current.CancellationToken);

    Assert.NotNull(warning);
    Assert.StartsWith("[warning] experiment gate:", warning, StringComparison.Ordinal);
    Assert.Contains("1 open prediction(s) in sci.alpha/ledger", warning, StringComparison.Ordinal);
    Assert.Contains("The commit proceeds", warning, StringComparison.Ordinal);
  }

  private sealed class FakeLedgerStore : IExperimentLedgerStore
  {
    private readonly Dictionary<string, string> _keys = [with(StringComparer.Ordinal)];

    public DomainError? ReadFailure { get; init; }

    public void Seed(string key, string value) => _keys[key] = value;

    public Task<Result<string>> ReadAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(ReadFailure is { } failure ? Result.Failure<string>(failure) : Stored(key));

    private Result<string> Stored(string key) =>
        _keys.TryGetValue(key, out string? value)
            ? Result.Success(value)
            : Result.Failure<string>(new DomainError("KeyNotFound", $"'{key}' does not exist."));

    public Task<Result<int>> AppendAsync(string key, string text, int? expectedVersion,
        CancellationToken ct = default) => Task.FromResult(Result.Success(1));
  }
}
