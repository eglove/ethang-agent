namespace eThangAgent.ConversationDomain.Tests;

/// <summary>Automatic duplicate trim: when a tool result repeats content the conversation
///     already holds, the earlier copy becomes the relocation marker and the fresh copy stays.
///     </summary>
public class DuplicateTrimTests
{
  private static string Big => new('x', Conversation.DuplicateTrimMinChars + 50);

  [Fact]
  public void RepeatedResult_TrimsTheEarlierCopyAndKeepsTheFreshOne()
  {
    Conversation conversation = new();
    conversation.AddAssistantMessage("", [new ToolCall("c1", "exec", "{}")]);
    conversation.AddToolResult("c1", Big);
    conversation.AddAssistantMessage("", [new ToolCall("c2", "exec", "{}")]);
    conversation.AddToolResult("c2", Big);

    int trimmed = conversation.TrimEarlierDuplicateToolResult(Big);

    Assert.Equal(1, trimmed);
    Assert.StartsWith(ToolResultMarker.Prefix, conversation.Messages[1].Content, StringComparison.Ordinal);
    Assert.Equal(Big, conversation.Messages[^1].Content);
  }

  [Fact]
  public void ShortRepeatedResult_IsLeftAlone()
  {
    Conversation conversation = new();
    conversation.AddAssistantMessage("", [new ToolCall("c1", "exec", "{}")]);
    conversation.AddToolResult("c1", "ok");
    conversation.AddAssistantMessage("", [new ToolCall("c2", "exec", "{}")]);
    conversation.AddToolResult("c2", "ok");

    Assert.Equal(-1, conversation.TrimEarlierDuplicateToolResult("ok"));
  }

  [Fact]
  public void DistinctResults_AreLeftAlone()
  {
    Conversation conversation = new();
    conversation.AddAssistantMessage("", [new ToolCall("c1", "exec", "{}")]);
    conversation.AddToolResult("c1", Big);
    conversation.AddAssistantMessage("", [new ToolCall("c2", "exec", "{}")]);
    conversation.AddToolResult("c2", Big + "-other");

    Assert.Equal(-1, conversation.TrimEarlierDuplicateToolResult(Big + "-other"));
  }

  [Fact]
  public void AlreadyTrimmedContent_IsNotTrimmedAgain()
  {
    Conversation conversation = new();
    string marker = ToolResultMarker.Prefix + " exec({}) - original result ~1 tokens evicted; re-run the tool if needed]";
    conversation.AddAssistantMessage("", [new ToolCall("c1", "exec", "{}")]);
    conversation.AddToolResult("c1", marker);
    conversation.AddAssistantMessage("", [new ToolCall("c2", "exec", "{}")]);
    conversation.AddToolResult("c2", marker);

    Assert.Equal(-1, conversation.TrimEarlierDuplicateToolResult(marker));
  }
}
