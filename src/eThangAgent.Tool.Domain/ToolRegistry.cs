namespace eThangAgent.ToolDomain;

public sealed class ToolRegistry : IToolRegistry
{
  private readonly Dictionary<string, ITool> _tools;

  public ToolRegistry(IEnumerable<ITool> tools)
  {
    _tools = tools.ToDictionary(t => t.Definition.Name, StringComparer.Ordinal);
    Definitions = [.. _tools.Values.Select(t => t.Definition)];
  }

  public ITool? Find(string name)
      => _tools.TryGetValue(name, out ITool? tool) ? tool : null;

  public IReadOnlyList<ToolDefinition> Definitions { get; }
}
