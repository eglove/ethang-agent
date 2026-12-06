using eThangAgent.ModelDomain;

namespace eThangAgent.Agent.Application.Tests;

/// <summary>Test window source: knows NO model - the shape a catalog that does not list a model
///     produces, which is what a server asked for a model it does not serve answers.</summary>
internal sealed class UnknownModelWindowSource : IContextWindowSource
{
  public Task<int?> WindowForAsync(string modelId, string? vendorId = null, CancellationToken ct = default)
      => Task.FromResult<int?>(null);
}
