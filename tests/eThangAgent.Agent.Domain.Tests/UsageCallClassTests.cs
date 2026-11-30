using System.Text.Json;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain.Tests;

// B10 (issue #22): the call class is a closed set validated at construction, and B-legacy:
// a null class reads as main_loop because every row written before the class existed came
// from the loop.
public class UsageCallClassTests
{
  [Fact]
  public void FromWire_KnownNames_ResolveTheClass()
  {
    Assert.Same(UsageCallClass.MainLoop,
        UsageCallClass.FromWire("main_loop").Value);
  }

  /// <summary>A RETIRED WIRE NAME STILL READS (the plan's trap): rows persisted while the set
  ///     had a second member carry <c>compaction</c>, and a rejected record is a DROPPED record.
  ///     The set has one member, so that name is the only honest mapping left.</summary>
  [Fact]
  public void FromWire_RetiredCompactionName_ReadsAsMainLoop()
  {
    Result<UsageCallClass> parsed = UsageCallClass.FromWire("compaction");

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Same(UsageCallClass.MainLoop, parsed.Value);
  }

  /// <summary>THE SET HAS EXACTLY ONE MEMBER: a second one reappearing is a new call site, and
  ///     this asserts the closed set is what the class says it is.</summary>
  [Fact]
  public void TheClosedSet_HasExactlyOneMember()
  {
    UsageCallClass[] members = [.. typeof(UsageCallClass)
        .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(p => p.PropertyType == typeof(UsageCallClass))
        .Select(p => (UsageCallClass)p.GetValue(null)!)];

    Assert.Same(UsageCallClass.MainLoop, Assert.Single(members));
  }

  [Fact]
  public void FromWire_NullName_ReadsAsMainLoop()
  {
    // The legacy rule: a row written before the class existed came from the loop, so null
    // has exactly one correct meaning.
    Result<UsageCallClass> parsed = UsageCallClass.FromWire(null);

    Assert.True(parsed.IsSuccess);
    Assert.Same(UsageCallClass.MainLoop, parsed.Value);
  }

  [Theory]
  [InlineData("model_selection")]
  [InlineData("MainLoop")]
  [InlineData("")]
  [InlineData("unknown")]
  public void FromWire_UnknownName_FailsWithDomainError(string wireName)
  {
    Result<UsageCallClass> parsed = UsageCallClass.FromWire(wireName);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidCallClass", parsed.Error.Code);
  }

  [Fact]
  public void Serialize_WritesTheBareWireName()
      => Assert.Equal("\"main_loop\"", JsonSerializer.Serialize(UsageCallClass.MainLoop));

  [Fact]
  public void Deserialize_KnownName_RoundTrips()
      => Assert.Same(UsageCallClass.MainLoop,
          JsonSerializer.Deserialize<UsageCallClass>("\"main_loop\""));

  /// <summary>A PERSISTED RETIRED NAME DESERIALIZES, it does not throw: the converter delegates
  ///     to <see cref="UsageCallClass.FromWire"/>, so a row written by the older build reads as
  ///     the class the set still has instead of failing the record out of existence.</summary>
  [Fact]
  public void Deserialize_RetiredCompactionName_ReadsAsMainLoop()
      => Assert.Same(UsageCallClass.MainLoop,
          JsonSerializer.Deserialize<UsageCallClass>("\"compaction\""));

  [Fact]
  // Corrupt persisted data is an infrastructure fault, never a silent coercion.
  public void Deserialize_UnknownName_ThrowsJsonException()
      => _ = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UsageCallClass>("\"nope\""));

  [Fact]
  public void EffectiveCallClass_NullClass_ReadsAsMainLoop()
  {
    AgentUsageRecorded legacy = new(AgentId.NewId(), DateTimeOffset.UtcNow, Guid.NewGuid(), 0, 10, 2, null, null);

    Assert.Null(legacy.CallClass);
    Assert.Same(UsageCallClass.MainLoop, legacy.EffectiveCallClass);
  }

  [Fact]
  public void EffectiveCallClass_ExplicitClass_IsPreserved()
  {
    AgentUsageRecorded row = new(AgentId.NewId(), DateTimeOffset.UtcNow, Guid.NewGuid(), 0, 10, 2, null, null,
        UsageCallClass.MainLoop);

    Assert.Same(UsageCallClass.MainLoop, row.EffectiveCallClass);
  }
}
