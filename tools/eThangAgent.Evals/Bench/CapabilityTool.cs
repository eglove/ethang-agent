using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Evals;

/// <summary>Presents one capability action as a top-level <see cref="ITool"/>: the definition
///     comes from the action's descriptor and the invocation goes through the capability
///     registry, so the tool a minimal agent calls is the same implementation the harness
///     dispatches to.</summary>
/// <param name="registry">The capability registry the action is invoked through.</param>
/// <param name="descriptor">The action's descriptor.</param>
internal sealed class CapabilityTool(ICapabilityRegistry registry, ActionDescriptor descriptor) : ITool
{
  private readonly ICapabilityRegistry _registry = registry ?? throw new ArgumentNullException(nameof(registry));
  private readonly ActionDescriptor _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

  /// <inheritdoc />
  public ToolDefinition Definition { get; } = new(
      descriptor.Name,
      descriptor.Description,
      [.. descriptor.Parameters.Select(parameter => new ToolParameter(
          parameter.Name, Enum.Parse<ToolParameterType>(parameter.Type), parameter.Description))],
      descriptor.RequiredParameters ?? []);

  /// <inheritdoc />
  public async Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<ResolvedCapability> resolved = _registry.Resolve(_descriptor.Name);
    if (!resolved.IsSuccess)
    {
      return new ToolResult($"Error [{resolved.Error.Code}]: {resolved.Error.Message}", true);
    }

    CapabilityInvocationResult result = await _registry
        .InvokeAsync(resolved.Value, input.JsonArguments, ct).ConfigureAwait(false);
    return new ToolResult(result.Content, result.IsError);
  }
}
