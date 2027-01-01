namespace eThangAgent.ToolDomain;

/// <summary>A tool whose arguments the model may write as a literal template instead of a JSON
///     object. The agent resolves the tool a call names and passes the raw arguments through
///     <see cref="NormalizeArguments"/> before the call enters the conversation, so every
///     downstream reader — history replay, the transcript card, the repeat guard and the tool's
///     own parser — sees the canonical JSON arguments object.</summary>
public interface IToolCallArgumentsTemplate
{
  /// <summary>The canonical JSON arguments for <paramref name="rawArguments"/> when it was
  ///     written as the tool's literal template; <paramref name="rawArguments"/> unchanged when it
  ///     was not (already JSON, or text the tool's own parser reports on).</summary>
  string NormalizeArguments(string rawArguments);
}
