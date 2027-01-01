namespace eThangAgent.ToolDomain;

public interface IToolRegistry
{
  ITool? Find(string name);
  IReadOnlyList<ToolDefinition> Definitions { get; }

  /// <summary>Resolves <paramref name="name"/> without side effects — no denial audit and no
  ///     callback — for a caller that only inspects the resolved tool's own seams. Defaults to
  ///     <see cref="Find"/>.</summary>
  ITool? Peek(string name) => Find(name);
}
