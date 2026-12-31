namespace eThangAgent.HookDomain;

public sealed record HookMessage(string Role, string Text)
{
  public Guid? MessageId { get; init; }
  public static HookMessage User(string text, Guid? messageId = null) => new("user", text) { MessageId = messageId };
  public static HookMessage System(string text, Guid? messageId = null) => new("system", text) { MessageId = messageId };
}
