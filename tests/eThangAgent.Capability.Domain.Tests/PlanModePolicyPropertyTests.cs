using CsCheck;

namespace eThangAgent.CapabilityDomain.Tests;

/// <summary>Property tests for the plan mode policy: an action is allowed exactly when its
///     refusal is absent, a refusal always names the PlanMode code and the action, and any
///     name or verb outside the documented tables is refused for arbitrary arguments.</summary>
[Trait("Category", "Property")]
public class PlanModePolicyPropertyTests
{
  [Fact]
  public void IsAllowed_AgreesWithRefusal_AndARefusalNamesTheCodeAndTheAction()
      => Gen.Select(Gen.String, Gen.String).Sample((action, arguments) =>
      {
        bool allowed = PlanModePolicy.IsAllowed(action, arguments);
        string? refusal = PlanModePolicy.Refusal(action, arguments);

        Assert.Equal(allowed, refusal is null);
        Assert.True(refusal is null
            || (refusal.StartsWith("Error [PlanMode]:", StringComparison.Ordinal)
                && refusal.Contains($"'{action}'", StringComparison.Ordinal)));
      });

  [Fact]
  public void UnlistedActionName_IsRefusedForEveryArgumentDocument()
  {
    HashSet<string> listed = new(PlanModeInventory.ReadOnly, StringComparer.Ordinal);
    listed.UnionWith(PlanModeInventory.Mutating);
    listed.UnionWith(PlanModeInventory.MultiVerb.Keys);

    Gen.Select(Gen.String, Gen.String).Sample((action, arguments) =>
        Assert.True(listed.Contains(action) || !PlanModePolicy.IsAllowed(action, arguments)));
  }

  [Fact]
  public void MultiVerbAction_AllowsAVerbOnlyWhenItIsOneOfTheDocumentedReadOnlyVerbs()
      => Gen.String.Sample(verb =>
      {
        string arguments = System.Text.Json.JsonSerializer.Serialize(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["action"] = verb });

        foreach ((string tool, IReadOnlyList<string> verbs) in PlanModeInventory.MultiVerb)
        {
          Assert.Equal(
              verbs.Contains(verb, StringComparer.Ordinal),
              PlanModePolicy.IsAllowed(tool, arguments));
        }
      });
}
