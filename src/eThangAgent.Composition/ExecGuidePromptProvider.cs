using eThangAgent.ModelDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.Composition;

/// <summary>The always-on exec contract: discovery through Tools.Search and Tools.Describe, the
///     return/Output rules, the in-band error line, Shell and path basics, and the pointer to the
///     exec-guide skill that carries the long-form contract.</summary>
public sealed class ExecGuidePromptProvider : ISystemPromptProvider
{
  public string Build() => ExecGuide.Text;
}
