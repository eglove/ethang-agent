using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Roslyn.ACL.Tests;

/// <summary>Tools.Search is the discovery surface inside exec: it matches keywords and
///     descriptions without dispatching anything, and a bad query comes back in-band so an
///     enclosing script keeps running.</summary>
public class ScriptToolsSearchTests
{
  private sealed class RecordingProvider : ICapabilityProvider
  {
    public string Id => "agent";
    public int Invoked { get; private set; }
    public IReadOnlyList<ActionDescriptor> Actions { get; } =
    [
        new ActionDescriptor("remove_file", "Delete a file.", "Removes a workspace file.",
            [new ActionParameter("path", "Text", "File to delete.")],
            Keywords: ["delete", "remove", "unlink"]),
        new ActionDescriptor("read", "Read a file range.", "Reads lines.", []),
    ];

    public Task<CapabilityInvocationResult> InvokeAsync(string actionName,
        string jsonArguments, CancellationToken ct = default)
    {
      Invoked++;
      return Task.FromResult(CapabilityInvocationResult.Ok("ok"));
    }
  }

  private static (ScriptTools Tools, RecordingProvider Provider) Make()
  {
    RecordingProvider provider = new();
    ScriptGlobals globals = new(CapabilityRegistry.Create([provider]), ".", TestTempRoot.Root);
    return (globals.Tools, provider);
  }

  [Fact]
  public void Search_KeywordMatch_ListsNameSummaryAndDescribeHint_WithoutDispatching()
  {
    (ScriptTools tools, RecordingProvider provider) = Make();

    string result = tools.Search("delete");

    Assert.Contains("remove_file — Delete a file.", result, StringComparison.Ordinal);
    Assert.Contains(CapabilitySearch.DescribeHint, result, StringComparison.Ordinal);
    Assert.DoesNotContain("read — Read a file range.", result, StringComparison.Ordinal);
    Assert.Equal(0, provider.Invoked);
  }

  [Fact]
  public void Search_NoMatch_NamesTheListFallback()
  {
    (ScriptTools tools, RecordingProvider provider) = Make();

    string result = tools.Search("screenshot");

    Assert.Contains("screenshot", result, StringComparison.Ordinal);
    Assert.Contains("Tools.List()", result, StringComparison.Ordinal);
    Assert.Equal(0, provider.Invoked);
  }

  [Fact]
  public void Search_BlankQuery_ReturnsInBandError()
  {
    (ScriptTools tools, _) = Make();

    Assert.StartsWith("Error [InvalidParameterValue]", tools.Search("  "), StringComparison.Ordinal);
  }

  [Fact]
  public void List_StillPrintsEveryActionNameWithParameters()
  {
    (ScriptTools tools, _) = Make();

    string list = tools.List();

    Assert.Contains("remove_file(path: Text)", list, StringComparison.Ordinal);
    Assert.Contains("read()", list, StringComparison.Ordinal);
  }

  [Fact]
  public void Describe_ReturnsSummaryDescriptionAndParameters()
  {
    (ScriptTools tools, _) = Make();

    string described = tools.Describe("remove_file");

    Assert.Contains("remove_file — Delete a file.", described, StringComparison.Ordinal);
    Assert.Contains("path: Text — File to delete.", described, StringComparison.Ordinal);
  }

  [Fact]
  public void UnknownAction_ResolveError_PointsAtSearchInsteadOfListingTheSurface()
  {
    CapabilityRegistry registry = CapabilityRegistry.Create([new RecordingProvider()]);

    Result<ResolvedCapability> resolved = registry.Resolve("nope");
    Assert.False(resolved.IsSuccess);
    string message = resolved.Error?.Message ?? string.Empty;

    Assert.Contains("Tools.Search", message, StringComparison.Ordinal);
    Assert.DoesNotContain("remove_file", message, StringComparison.Ordinal);
  }
}
