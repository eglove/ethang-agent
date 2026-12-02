using Microsoft.Extensions.AI;

namespace eThangAgent.ToolDomain;

/// <summary>The one place an <see cref="ITool"/> becomes the tool seam an agent runtime
///     advertises and invokes, so every tool reaches the model through the same adapter.</summary>
public static class ToolFunctionFactory
{
  public static AIFunction Create(ITool tool) => new ToolFunction(tool);
}
