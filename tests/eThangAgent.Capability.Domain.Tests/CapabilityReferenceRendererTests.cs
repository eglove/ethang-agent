using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Capability.Domain.Tests;

public class CapabilityReferenceRendererTests
{
  [Fact]
  public void Render_GroupsByProvider_NamesOnly_AndPointsAtTheDetailSurfaces()
  {
    StubRegistry registry = new(
        new ProviderCapabilities("agent",
        [
            new ActionDescriptor("read", "Read lines from a text file.", "full",
                [
                    new ActionParameter("path", "String", "file path"),
                    new ActionParameter("startLine", "Integer", "first line"),
                    new ActionParameter("endLine", "Integer", "last line"),
                ]),
        ]));

    string text = CapabilityReferenceRenderer.Render(registry);

    Assert.Equal(
        "## Available actions\nagent: read\n" + CapabilityReferenceRenderer.DetailLine,
        text);
    // The index says what exists; parameters and summaries live behind Tools.List and
    // Tools.Describe, so the always-on prompt carries no per-action detail.
    Assert.DoesNotContain("startLine", text, StringComparison.Ordinal);
    Assert.DoesNotContain("Read lines from a text file", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Render_OneProviderManyActions_JoinsNamesWithCommaSpace()
  {
    StubRegistry registry = new(new ProviderCapabilities("agent",
        [new ActionDescriptor("read", "sum", "desc", []), new ActionDescriptor("grep", "sum", "desc", [])]));

    string text = CapabilityReferenceRenderer.Render(registry);

    Assert.Equal(
        "## Available actions\nagent: read, grep\n" + CapabilityReferenceRenderer.DetailLine,
        text);
  }

  [Fact]
  public void Render_NullRegistry_Throws()
      => Assert.Throws<ArgumentNullException>(() => CapabilityReferenceRenderer.Render(null!));

  private sealed class StubRegistry(params ProviderCapabilities[] providers) : ICapabilityRegistry
  {
    public IReadOnlyList<ProviderCapabilities> Providers { get; } = providers;

    public Result<ResolvedCapability> Resolve(string nameOrRef)
        => Result.Failure<ResolvedCapability>(new DomainError("UnknownAction", "stub"));

    public Task<CapabilityInvocationResult> InvokeAsync(
        ResolvedCapability capability, string jsonArguments, CancellationToken ct = default)
        => Task.FromResult(CapabilityInvocationResult.Fail("stub"));
  }
}
