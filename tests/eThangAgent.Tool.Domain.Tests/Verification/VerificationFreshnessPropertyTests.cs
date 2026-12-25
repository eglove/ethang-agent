using CsCheck;
using eThangAgent.ToolDomain.Verification;

namespace eThangAgent.ToolDomain.Tests.Verification;

/// <summary>Property tests for the freshness predicate: a run that started before the newest
///     change never satisfies it, and nothing changed always does.</summary>
[Trait("Category", "Property")]
public class VerificationFreshnessPropertyTests
{
  private static readonly Gen<ShellExecutionRecord> GenRun =
      from exitCode in Gen.Int[0, 2]
      from start in Gen.Long[0, 1000]
      select new ShellExecutionRecord(["cmd"], exitCode,
          DateTimeOffset.UnixEpoch.AddSeconds(start), DateTimeOffset.UnixEpoch.AddSeconds(start + 1));

  private static readonly Gen<(string Path, DateTimeOffset ModifiedUtc)> GenChanged =
      from seconds in Gen.Long[0, 1000]
      select ("a.cs", DateTimeOffset.UnixEpoch.AddSeconds(seconds));

  [Fact]
  public void IsSatisfiedBy_AgreesWithTheWitnessRun()
  {
    (from runs in GenRun.Array[0, 5]
     from changed in GenChanged.Array[0, 3]
     select (runs, changed)).Sample(pair =>
     {
       (ShellExecutionRecord[] runs, (string Path, DateTimeOffset ModifiedUtc)[] changed) = pair;
       if (changed.Length == 0)
       {
         Assert.True(VerificationFreshnessSpecification.IsSatisfiedBy(runs, changed));
         return;
       }

       DateTimeOffset newest = changed.Max(c => c.ModifiedUtc);
       bool witness = runs.Any(r => r.ExitCode == 0 && r.StartedUtc > newest);
       Assert.Equal(witness, VerificationFreshnessSpecification.IsSatisfiedBy(runs, changed));
     });
  }

  [Fact]
  public void IsSatisfiedBy_NoChangedFiles_AlwaysSatisfied()
  {
    GenRun.Array[0, 5].Sample(runs =>
        Assert.True(VerificationFreshnessSpecification.IsSatisfiedBy(runs, [])));
  }
}
