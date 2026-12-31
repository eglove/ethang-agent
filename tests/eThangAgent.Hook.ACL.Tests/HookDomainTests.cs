using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Hook.ACL.Tests;

public class HookDomainTests
{
  [Fact]
  public void HookPoint_All_ListsTheThreeKnownPoints()
  {
    Assert.Equal(["end-turn", "start-turn", "turn-failed"],
        HookPoint.All.Select(p => p.Name));
  }

  [Fact]
  public void HookPoint_Refusal_IsNullForKnownNames_AndUnknownHookPointOtherwise()
  {
    Assert.Null(HookPoint.Refusal("end-turn"));
    Assert.Null(HookPoint.Refusal("start-turn"));
    Assert.Null(HookPoint.Refusal("turn-failed"));
    DomainError? refused = HookPoint.Refusal("EndTurn");
    Assert.NotNull(refused);
    Assert.Equal("UnknownHookPoint", refused.Code);
    Assert.Contains("EndTurn", refused.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void HookMessage_Factories_SetRoleAndOptionalIdentity()
  {
    Guid id = Guid.NewGuid();
    HookMessage user = HookMessage.User("hello", id);
    Assert.Equal("user", user.Role);
    Assert.Equal("hello", user.Text);
    Assert.Equal(id, user.MessageId);

    HookMessage system = HookMessage.System("note");
    Assert.Equal("system", system.Role);
    Assert.Equal("note", system.Text);
    Assert.Null(system.MessageId);
  }

  [Fact]
  public void HookApi_User_PostsOneMessageWithThePinnedIdentity()
  {
    Conversation conversation = new();
    HookApi hook = new(conversation, new HookTurn("success", 2, 0));

    hook.User("hello");

    HookMessage posted = Assert.Single(hook.Posted);
    Assert.Equal("user", posted.Role);
    Assert.Equal("hello", posted.Text);
    Guid id = Assert.NotNull(posted.MessageId);
    Message stored = Assert.Single(conversation.Messages);
    Assert.Equal(Role.User, stored.Role);
    Assert.Equal("hello", stored.Content);
    Assert.Equal(id.ToString("D", System.Globalization.CultureInfo.InvariantCulture), stored.UserMessageId);
  }

  [Fact]
  public void HookApi_System_PostsSystemMessage_AndOrderIsPreserved()
  {
    Conversation conversation = new();
    HookApi hook = new(conversation, new HookTurn("starting", 0, 0));

    hook.System("first");
    hook.User("second");
    hook.System("third");

    Assert.Equal(["system", "user", "system"], hook.Posted.Select(m => m.Role));
    Assert.Equal(["first", "second", "third"], hook.Posted.Select(m => m.Text));
    Assert.Equal([Role.System, Role.User, Role.System], conversation.Messages.Select(m => m.Role));
  }

  [Fact]
  public void HookApi_BlankText_IsRefused()
  {
    HookApi hook = new(new Conversation(), new HookTurn("success", 0, 0));
    _ = Assert.Throws<ArgumentException>(() => hook.User("  "));
    _ = Assert.Throws<ArgumentException>(() => hook.System(""));
    Assert.Empty(hook.Posted);
  }

  [Fact]
  public void HookRunOutcome_Empty_CarriesNothing()
  {
    Assert.Empty(HookRunOutcome.Empty.Posted);
    Assert.Empty(HookRunOutcome.Empty.Notices);
  }
}
