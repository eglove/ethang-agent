using CsCheck;
using eThangAgent.CapabilityDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.HookDomain;
using eThangAgent.Roslyn.ACL;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;

namespace eThangAgent.Hook.ACL.Tests;

/// <summary>Property tests for the hook surface: name classification, the Hook posting sequence,
///     the locator's partition of a hooks directory, and the round trip of a posted message
///     through a generated hook script.</summary>
[Trait("Category", "Property")]
public class HookPropertyTests
{
  private static readonly Gen<string> GenText = Gen.String[Gen.Char['a', 'z'], 1, 30];

  [Fact]
  public void HookPoint_Refusal_IsNullExactlyForKnownNames()
  {
    Gen.String[Gen.Char['A', 'z'], 0, 20].Sample(name =>
    {
      bool known = HookPoint.All.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal));
      Assert.Equal(known, HookPoint.Refusal(name) is null);
    }, iter: 200);
  }

  [Fact]
  public void HookApi_PostingSequence_AppendsInOrder_WithDistinctUserIdentities()
  {
    (from flags in Gen.Bool.Array[0, 8]
     from texts in GenText.Array[0, 8]
     select flags.Zip(texts, (isUser, text) => (IsUser: isUser, Text: text)).ToArray())
    .Sample(entries =>
    {
      Conversation conversation = new();
      HookApi hook = new(conversation, new HookTurn("success", 1, 0));
      foreach ((bool isUser, string text) in entries)
      {
        if (isUser)
        {
          hook.User(text);
        }
        else
        {
          hook.System(text);
        }
      }

      Assert.Equal(entries.Length, hook.Posted.Count);
      Assert.Equal(entries.Length, conversation.Messages.Count);
      for (int i = 0; i < entries.Length; i++)
      {
        Assert.Equal(entries[i].IsUser ? "user" : "system", hook.Posted[i].Role);
        Assert.Equal(entries[i].Text, hook.Posted[i].Text);
        Assert.Equal(entries[i].Text, conversation.Messages[i].Content);
        Assert.Equal(entries[i].IsUser, conversation.Messages[i].Role == Role.User);
      }

      Guid[] ids = [.. hook.Posted.Where(m => m.Role == "user").Select(m => m.MessageId!.Value)];
      Assert.Equal(ids.Length, ids.Distinct().Count());
      Assert.All(ids, id => Assert.NotEqual(Guid.Empty, id));
      string[] stored = [.. conversation.Messages.Where(m => m.Role == Role.User)
          .Select(m => m.UserMessageId ?? string.Empty)];
      Assert.Equal(ids.Select(id => id.ToString("D", System.Globalization.CultureInfo.InvariantCulture)), stored);
    }, iter: 50);
  }

  [Fact]
  public void Locator_PartitionsHookFiles_IntoScriptsAndUnknownNames()
  {
    (from picks in Gen.Int[0, 2].Array[0, 3]
     from extras in GenText.Array[0, 3]
     select (Picks: picks, Extras: extras))
    .Sample(input =>
    {
      string temp = TestTempRoot.CreateDirectory("hook-prop-locator").FullName;
      string hooksDir = Path.Combine(temp, HookConvention.RelativeDirectory);
      _ = Directory.CreateDirectory(hooksDir);
      string[] knownNames = [.. input.Picks.Select(i => HookPoint.All[i].Name).Distinct()];
      string[] unknownNames = [.. input.Extras.Select((name, i) => name + i)
          .Where(name => !HookPoint.All.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)))];
      foreach (string name in knownNames.Concat(unknownNames))
      {
        File.WriteAllText(Path.Combine(hooksDir, name + ".cs"), "");
      }
      File.WriteAllText(Path.Combine(hooksDir, "ignored.txt"), "");

      Result<HookScriptListing> listing = new HookScriptLocator(temp)
          .ListAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();

      Assert.True(listing.IsSuccess);
      Assert.Equal([.. knownNames.Order(StringComparer.Ordinal)],
          listing.Value.Scripts.Select(s => s.Point.Name));
      Assert.Equal([.. unknownNames.Order(StringComparer.Ordinal)], listing.Value.UnknownNames);
    }, iter: 10);
  }

  [Fact]
  public void Runner_HookUserText_RoundTripsThroughAScript()
  {
    GenText.Sample(text =>
    {
      string temp = TestTempRoot.CreateDirectory("hook-prop-runner").FullName;
      string hooksDir = Path.Combine(temp, HookConvention.RelativeDirectory);
      _ = Directory.CreateDirectory(hooksDir);
      File.WriteAllText(Path.Combine(hooksDir, "end-turn.cs"), "Hook.User(\"" + text + "\");");
      ICapabilityRegistry registry = CapabilityRegistry.Create([]);
      CSharpScriptExecEngine engine = new(() => registry, () => temp, null);
      Conversation conversation = new();
      HookScriptRunner runner = new(engine, new HookScriptLocator(temp), conversation);

      Result<HookRunOutcome> outcome = Run(runner, TestContext.Current.CancellationToken);

      Assert.True(outcome.IsSuccess);
      HookMessage message = Assert.Single(outcome.Value.Posted);
      Assert.Equal("user", message.Role);
      Assert.Equal(text, message.Text);
      Assert.Equal(text, Assert.Single(conversation.Messages).Content);
    }, iter: 4);
  }

  private static Result<HookRunOutcome> Run(HookScriptRunner runner, CancellationToken ct) =>
      runner.RunAsync(HookPoint.EndTurn, new HookTurn("success", 1, 0), ct).GetAwaiter().GetResult();
}
