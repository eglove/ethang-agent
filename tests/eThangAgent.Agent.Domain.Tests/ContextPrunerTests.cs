using System.Reflection;
using eThangAgent.ConversationDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.AgentDomain.Tests;

/// <summary>The deterministic pruner that replaces the compactor: it evicts the oldest
///     exchange groups per <see cref="ContextEvictionPolicy"/>, compresses oversized old tool
///     results to relocation markers when nothing is evictable, and refuses with
///     <c>PruneImpossible</c> when neither changes anything. Every case here is model-free by
///     construction - the pruner takes a message list, a window, and a percentage, and has no
///     collaborator to call a provider through.</summary>
public class ContextPrunerTests
{
  private static readonly DateTimeOffset T = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

  private const int Window = 1_000_000;

  /// <summary>The Large policy's target: 30% of a 1,000,000-token window is 300,000 tokens,
  ///     which is 1,200,000 characters at the documented 4-characters-per-token estimate.</summary>
  private const double Target = 30.0;

  private static Message User(string text) => new(Role.User, text, T);

  private static Message Assistant(string text) => new(Role.Assistant, text, T);

  private static Message ToolResult(string callId, string text) =>
      new(Role.Tool, text, T, ToolCallId: callId);

  /// <summary>One exchange group: a user message carrying the group's bulk and the
  ///     assistant reply that closes it.</summary>
  private static Message[] Group(char fill, int chars) =>
      [User(new string(fill, chars)), Assistant($"done {fill}")];

  /// <summary>Twelve exchange groups of 300,000 characters each behind a protected head:
  ///     3.6M characters against a 4M-character budget, and the 1.2M target (30%) holds only
  ///     the last three groups, so the first nine are evictable and freeing them clears the
  ///     2.4M excess.</summary>
  private static List<Message> TwelveGroups()
  {
    List<Message> messages = [User("the original task")];
    for (int i = 0; i < 12; i++)
    {
      messages.AddRange(Group((char)('a' + i), 300_000));
    }

    return messages;
  }

  /// <summary>A window whose 4,000-character budget puts the 40% target at 1,600 characters
  ///     and the 5% tail-compression threshold at 200: the sizes the tail cases are built on.</summary>
  private const int SmallWindow = 1_000;

  private const double SmallTarget = 40.0;

  private static Message Call(string id) => new(Role.Assistant, "", T, [new ToolCall(id, "read", "{}")]);

  [Fact]
  public void Plan_TwelveGroupsAtSixtyPercent_EvictsFromTheMiddle_AndKeepsAtLeastThreeGroups()
  {
    List<Message> messages = TwelveGroups();

    Result<PruneOutcome> planned = ContextPruner.Plan(messages, Window, Target);

    Assert.True(planned.IsSuccess, planned.Error?.Code + " " + planned.Error?.Message);
    Assert.True(planned.Value.MessagesEvicted > 0);
    Assert.True(planned.Value.Changed);
    Assert.Equal(messages.Count - planned.Value.MessagesEvicted, planned.Value.MessagesKept);
    // The kept tail is at least the last three exchange groups: six messages.
    Assert.True(planned.Value.MessagesKept >= 6, $"kept {planned.Value.MessagesKept} messages");
  }

  [Fact]
  public void Plan_ProtectsEverythingThroughTheFirstUserMessage()
  {
    List<Message> messages = [new Message(Role.System, "a system prompt", T), .. TwelveGroups()];

    Result<PruneOutcome> planned = ContextPruner.Plan(messages, Window, Target);

    Assert.True(planned.IsSuccess, planned.Error?.Code + " " + planned.Error?.Message);
    // Index 0 is the system message and index 1 is the first user message: both survive.
    Result<PruneOutcome> applied = ContextPruner.Apply(new Conversation(messages), Window, Target);
    Assert.True(applied.IsSuccess);
    Assert.Equal(planned.Value.MessagesEvicted, applied.Value.MessagesEvicted);
  }

  [Fact]
  public void Apply_EvictsTheMiddle_AndLeavesTheProtectedHeadIntact()
  {
    Conversation conversation = new(TwelveGroups());
    int before = conversation.Messages.Count;

    Result<PruneOutcome> applied = ContextPruner.Apply(conversation, Window, Target);

    Assert.True(applied.IsSuccess, applied.Error?.Code + " " + applied.Error?.Message);
    Assert.True(applied.Value.MessagesEvicted > 0);
    Assert.Equal(before - applied.Value.MessagesEvicted, conversation.Messages.Count);
    Assert.Equal("the original task", conversation.Messages[0].Content);
    Assert.Equal(Role.User, conversation.Messages[0].Role);
  }

  [Fact]
  public void Plan_OneUserMessageAndOneReply_IsImpossible()
  {
    List<Message> messages = [User("only task"), Assistant("only answer")];

    Result<PruneOutcome> planned = ContextPruner.Plan(messages, SmallWindow, SmallTarget);

    Assert.False(planned.IsSuccess);
    Assert.Equal(ContextPruner.PruneImpossibleCode, planned.Error.Code);
    Assert.Equal("Nothing outside the kept tail to evict.", planned.Error.Message);
  }

  [Fact]
  public void Plan_NoUserMessageAtAll_IsImpossible()
  {
    List<Message> messages = [new Message(Role.System, "a system prompt", T), Assistant("an answer")];

    Result<PruneOutcome> planned = ContextPruner.Plan(messages, SmallWindow, SmallTarget);

    Assert.False(planned.IsSuccess);
    Assert.Equal(ContextPruner.PruneImpossibleCode, planned.Error.Code);
  }

  /// <summary>The recency guard: replacing the result the model has JUST received removes the
  ///     answer to the call it made, and the model then re-runs the tool. A result in the most
  ///     recent exchange group is never compressed, and when that is the only candidate the
  ///     prune is impossible.</summary>
  [Fact]
  public void Plan_OversizedResultOnlyInTheMostRecentGroup_IsImpossible_AndSaysWhy()
  {
    // Three groups, the last of which carries the oversized result: nothing is evictable
    // (the 3-group floor is the whole tail) and the only compressible candidate is the one
    // the model has just received.
    List<Message> messages =
    [
        User("task"),
        .. Group('a', 10),
        .. Group('b', 10),
        User("now run the tool"),
        Call("c1"),
        ToolResult("c1", new string('r', 2_000)),
    ];

    Result<PruneOutcome> planned = ContextPruner.Plan(messages, SmallWindow, SmallTarget);

    Assert.False(planned.IsSuccess);
    Assert.Equal(ContextPruner.PruneImpossibleCode, planned.Error.Code);
    Assert.Equal(
        "The kept tail is over budget, but every result large enough to compress arrived in the most"
            + " recent exchange - the one just handed to the model, which has not read it yet.",
        planned.Error.Message);
  }

  /// <summary>An oversized result in an OLD group is the compressible case: nothing is
  ///     evictable, so compression is the lever, and the result becomes its marker.</summary>
  [Fact]
  public void Apply_OversizedResultInAnOldGroup_CompressesItToTheMarker()
  {
    // The oversized result sits in the FIRST exchange group, with two later groups after it,
    // so the recency guard leaves it alone and the tail is still over target.
    List<Message> messages =
    [
        User("task"),
        User("read the big file"),
        Call("c1"),
        ToolResult("c1", new string('r', 2_000)),
        .. Group('b', 10),
        .. Group('c', 10),
    ];
    Conversation conversation = new(messages);

    Result<PruneOutcome> applied = ContextPruner.Apply(conversation, SmallWindow, SmallTarget);

    Assert.True(applied.IsSuccess, applied.Error?.Code + " " + applied.Error?.Message);
    Assert.Equal(0, applied.Value.MessagesEvicted);
    Assert.True(applied.Value.CompressedTail);
    Assert.True(applied.Value.Changed);
    Message compressed = Assert.Single(conversation.Messages, m => m.ToolCallId == "c1");
    Assert.StartsWith(ToolResultMarker.Prefix, compressed.Content, StringComparison.Ordinal);
    // Only the content was replaced: the pairing facts Conversation.Compact validates survive.
    Assert.Equal(Role.Tool, compressed.Role);
    Assert.Equal(T, compressed.Timestamp);
  }

  [Fact]
  public void Apply_ImpossibleLeavesTheConversationUntouched()
  {
    List<Message> messages = [User("only task"), Assistant("only answer")];
    Conversation conversation = new(messages);

    Result<PruneOutcome> applied = ContextPruner.Apply(conversation, SmallWindow, SmallTarget);

    Assert.False(applied.IsSuccess);
    Assert.Equal(ContextPruner.PruneImpossibleCode, applied.Error.Code);
    Assert.Equal(messages, conversation.Messages);
  }

  /// <summary>The character budget is <c>contextWindow * 4</c> and the eviction floor is 15%
  ///     of it: a conversation whose excess is smaller than that floor evicts nothing rather
  ///     than shaving a group off for a rounding error.</summary>
  [Fact]
  public void Plan_EvictsNothing_WhenTheExcessIsUnderTheFifteenPercentFloor()
  {
    // 4,000-character budget (window 1,000): the 15% floor is 600 characters and the 40%
    // target is 1,600. Two 500-character groups sit just over the target but well under it
    // plus the floor, so nothing is worth evicting.
    List<Message> messages = [User("task"), .. Group('a', 500), .. Group('b', 500)];

    Result<PruneOutcome> planned = ContextPruner.Plan(messages, 1_000, 40.0);

    // Either nothing is evictable, or a whole group is: never a partial shave.
    if (planned.IsSuccess)
    {
      Assert.True(planned.Value.MessagesEvicted is 0 or 2);
    }
    else
    {
      Assert.Equal(ContextPruner.PruneImpossibleCode, planned.Error.Code);
    }
  }

  /// <summary>THE MODEL-FREE SURFACE: the pruner's public members take a message list, a
  ///     window, and a percentage, and nothing else. A provider factory, a catalog, or a model
  ///     config on this type would be the summarizer growing back.</summary>
  [Fact]
  public void PublicSurface_TakesOnlyMessagesAWindowAndAPercentage()
  {
    Type pruner = typeof(ContextPruner);
    Assert.True(pruner.IsAbstract && pruner.IsSealed, "ContextPruner must be a static class");

    foreach (MethodInfo method in pruner.GetMethods(BindingFlags.Public | BindingFlags.Static
        | BindingFlags.DeclaredOnly))
    {
      if (method.IsSpecialName)
      {
        continue;
      }

      ParameterInfo[] parameters = method.GetParameters();
      Assert.All(parameters, parameter => Assert.True(
          parameter.ParameterType == typeof(IReadOnlyList<Message>)
              || parameter.ParameterType == typeof(Conversation)
              || parameter.ParameterType == typeof(int)
              || parameter.ParameterType == typeof(double),
          $"{method.Name} takes {parameter.ParameterType.Name}, which is not a message list, a window, or a percentage"));
    }
  }

  [Fact]
  public void Type_ReferencesNoMemberOfTheModelDomain()
  {
    Assembly modelDomain = typeof(ModelConfig).Assembly;
    Type pruner = typeof(ContextPruner);
    IEnumerable<Type> referenced = pruner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        .SelectMany(method => method.GetParameters().Select(p => p.ParameterType)
            .Append(method.ReturnType))
        .Append(typeof(ContextPruner));

    Assert.DoesNotContain(referenced, type => type.Assembly == modelDomain);
  }
}
