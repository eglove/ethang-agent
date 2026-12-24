using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

// JSON002 fires only in the format/IDE host, which cannot see that these literals are wire
// fixtures under test - the pragma pair is the repo's named decision for hand-written shapes.
#pragma warning disable JSON002 // Probable JSON string detected

namespace eThangAgent.Composition.Tests;

/// <summary>The two workspace-scoped model rows: one key per workspace per choice, a stored
///     value that names the model and the vendor that serves it, and strict parsing that
///     refuses anything else.</summary>
public class WorkspaceModelPreferencesTests
{
  private const string Root = @"C:\work\project";

  [Fact]
  public void Keys_AreScopedToTheWorkspaceRoot()
  {
    Assert.Equal("workspace_subagent_model:" + Root, WorkspaceModelPreferences.SubAgentKey(Root));
    Assert.Equal("workspace_narration_model:" + Root, WorkspaceModelPreferences.NarrationKey(Root));
  }

  [Fact]
  public void RoundTrip_KeepsTheModelAndItsVendor()
  {
    ModelSelectionEntry entry = new("ornith-ai/Ornith-1.5-9B-GGUF:Q4_K_M", ModelVendors.Local);

    Result<ModelSelectionEntry?> parsed = WorkspaceModelPreferences.Parse(
        WorkspaceModelPreferences.Serialize(entry));

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Equal(entry, parsed.Value);
  }

  [Fact]
  public void RoundTrip_KeepsAModelThatNamesNoVendor()
  {
    ModelSelectionEntry entry = new("openrouter/gpt-5");

    Result<ModelSelectionEntry?> parsed = WorkspaceModelPreferences.Parse(
        WorkspaceModelPreferences.Serialize(entry));

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Null(parsed.Value.Vendor);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void AnAbsentRow_IsNoChoice(string? stored)
  {
    Result<ModelSelectionEntry?> parsed = WorkspaceModelPreferences.Parse(stored);

    Assert.True(parsed.IsSuccess, parsed.Error?.Message);
    Assert.Null(parsed.Value);
  }

  [Theory]
  [InlineData("not json")]
  [InlineData("[]")]
  [InlineData("{\"ProviderId\":\"openrouter\"}")]
  [InlineData("{\"ModelId\":\"   \"}")]
  [InlineData("{\"ModelId\":7}")]
  public void AValueThatIsNotAModelReference_IsANamedFailure(string stored)
  {
    Result<ModelSelectionEntry?> parsed = WorkspaceModelPreferences.Parse(stored);

    Assert.False(parsed.IsSuccess);
    Assert.Equal("InvalidWorkspaceModel", parsed.Error.Code);
  }
}
