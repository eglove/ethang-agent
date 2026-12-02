using eThangAgent.ToolDomain;

namespace eThangAgent.AgentDomain;

/// <summary>One advertised tool of a turn: the DEFINITION the registry advertises, executed
///     through whatever the registry resolves for that name at the moment it is called.
///     <para>ADVERTISEMENT AND DISPATCH ARE TWO LOOKUPS, and they must be: an anchored or
///     granted registry re-roots or refuses a tool at resolution time, so the model is told the
///     name the registry advertises while the call runs the instance the registry serves then.
///     Holding the resolved instance at advertisement time would run a tool the registry never
///     chose.</para></summary>
internal sealed class AdvertisedTool(IToolRegistry registry, ToolDefinition definition) : ITool
{
  /// <summary>The definition the model reads, verbatim from the registry.</summary>
  public ToolDefinition Definition { get; } = definition ?? throw new ArgumentNullException(nameof(definition));

  /// <summary>Runs the tool the registry resolves for this name now, or reports the miss as the
  ///     text the model reads. A name that stopped resolving between advertisement and the call
  ///     is a refusal, never a crash.</summary>
  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    return registry.Find(Definition.Name) is { } tool
        ? tool.ExecuteAsync(input, ct)
        : Task.FromResult(new ToolResult(ToolInvocationPolicy.UnknownTool(Definition.Name), true));
  }
}
