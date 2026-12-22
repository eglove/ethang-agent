using System.Text.Json;
using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.Transport.ACL;

namespace eThangAgent.Composition.Tests;

/// <summary>The launch port over the session-request channel (issue #338): the third caller of
///     a seam that already carried a chain launch.
///     <para>WHAT THESE PIN: the payload it emits names the caller's WORKSPACE and nothing else
///     about the relationship; the answer is parsed strictly as an id; an unreachable launch
///     fails with the channel's own code instead of hanging; and the payload grows no parent and
///     no depth - the structural half of the issue.</para></summary>
public class WireAgentLaunchPortTests
{
  private const string Workspace = "ws-alpha";

  private static (WireAgentLaunchPort Port, SessionRequestChannel Channel, List<string> Emitted) Make()
  {
    SessionRequestChannel channel = new();
    List<string> emitted = [];
    channel.Connect(emitted.Add);
    return (new WireAgentLaunchPort(channel, Workspace), channel, emitted);
  }

  [Fact]
  public async Task StartAsync_EmitsThePromptAsARequest_AndAnswersWithTheNewId()
  {
    (WireAgentLaunchPort port, SessionRequestChannel channel, List<string> emitted) = Make();
    string newSessionId = Guid.NewGuid().ToString("D");

    Task<Result<AgentId>> pending = port.StartAsync(
        new AgentLaunchRequest("audit the retry path", AgentLaunchPlacement.Background),
        TestContext.Current.CancellationToken);
    SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(Assert.Single(emitted))!;
    channel.Complete(sent.RequestId, Result.Success(newSessionId));

    Result<AgentId> started = await pending.ConfigureAwait(true);
    Assert.True(started.IsSuccess, started.Error?.Message);
    Assert.Equal(newSessionId, started.Value.ToString());
    Assert.Equal("audit the retry path", sent.Prompt);
  }

  /// <summary>THE SIBLING INTENT IS THE WORKSPACE AND NOTHING MORE. This asserts the payload
  ///     the app receives carries no parent and no depth, which is the acceptance rule stated as
  ///     a property of the wire rather than as a convention.</summary>
  [Fact]
  public async Task StartAsync_PayloadNamesTheCallersWorkspace_AndNoParentAndNoDepth()
  {
    (WireAgentLaunchPort port, SessionRequestChannel channel, List<string> emitted) = Make();

    Task<Result<AgentId>> pending = port.StartAsync(
        new AgentLaunchRequest("go", AgentLaunchPlacement.Cell, Label: "auditor",
            Choice: ModelChoice.For("prov/m")),
        TestContext.Current.CancellationToken);
    string raw = Assert.Single(emitted);
    SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(raw)!;
    channel.Complete(sent.RequestId, Result.Success(Guid.NewGuid().ToString("D")));
    _ = await pending.ConfigureAwait(true);

    Assert.Equal(Workspace, sent.WorkspaceId);
    Assert.Equal(SessionRequestPlacements.Sibling, sent.Placement);
    Assert.Equal("auditor", sent.Label);
    Assert.Equal(/*lang=json,strict*/ "{\"Models\":[\"prov/m\"]}", sent.Choice);
    Assert.DoesNotContain("parent", raw, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("depth", raw, StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>A MODEL'S OWN LAUNCH NAMES THE BACKGROUND: the app opens a session with no
  ///     cell and rolls its spend into the requesting agent's statusline.</summary>
  [Fact]
  public async Task StartAsync_ModelStartedTheAgent_EmitsABackgroundPlacement()
  {
    (WireAgentLaunchPort port, SessionRequestChannel channel, List<string> emitted) = Make();

    Task<Result<AgentId>> pending = port.StartAsync(
        new AgentLaunchRequest("go", AgentLaunchPlacement.Background),
        TestContext.Current.CancellationToken);
    SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(Assert.Single(emitted))!;
    channel.Complete(sent.RequestId, Result.Success(Guid.NewGuid().ToString("D")));
    _ = await pending.ConfigureAwait(true);

    Assert.Equal(SessionRequestPlacements.Background, sent.Placement);
    Assert.Equal(Workspace, sent.WorkspaceId);
  }

  /// <summary>A HANDOFF REPLACES THE CELL THAT ASKED, so it names no workspace: the app answers
  ///     it in the requesting tab and puts the successor where the requester was.</summary>
  [Fact]
  public async Task StartAsync_HandoffTurn_EmitsAReplacePlacement_AndNamesNoWorkspace()
  {
    (WireAgentLaunchPort port, SessionRequestChannel channel, List<string> emitted) = Make();

    using (HandoffLedger.Push())
    {
      HandoffLedger.Current!.RequestHandoff();
      Task<Result<AgentId>> pending = port.StartAsync(
          new AgentLaunchRequest("finish the parser", AgentLaunchPlacement.Replace),
          TestContext.Current.CancellationToken);
      SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(Assert.Single(emitted))!;
      channel.Complete(sent.RequestId, Result.Success(Guid.NewGuid().ToString("D")));
      _ = await pending.ConfigureAwait(true);

      Assert.Equal(SessionRequestPlacements.Replace, sent.Placement);
      Assert.Null(sent.WorkspaceId);
    }
  }

  [Fact]
  public async Task StartAsync_WithNoLiveTurn_FailsUnreachableImmediately()
  {
    // No channel.Connect: the turn that could carry the request does not exist.
    WireAgentLaunchPort port = new(new SessionRequestChannel(), Workspace);

    Result<AgentId> started = await port
        .StartAsync(new AgentLaunchRequest("go", AgentLaunchPlacement.Background),
            TestContext.Current.CancellationToken)
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.False(started.IsSuccess);
    Assert.Equal("SessionRequestUnreachable", started.Error.Code);
  }

  [Fact]
  public async Task StartAsync_WithNoPrompt_IsRefused_AndEmitsNothing()
  {
    (WireAgentLaunchPort port, SessionRequestChannel _, List<string> emitted) = Make();

    Result<AgentId> started = await port
        .StartAsync(new AgentLaunchRequest("  ", AgentLaunchPlacement.Background),
            TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    Assert.False(started.IsSuccess);
    Assert.Equal("InvalidActionInput", started.Error.Code);
    Assert.Empty(emitted);
  }

  [Fact]
  public async Task StartAsync_WhenTheAppRefuses_PropagatesItsTypedCode()
  {
    (WireAgentLaunchPort port, SessionRequestChannel channel, List<string> emitted) = Make();

    Task<Result<AgentId>> pending = port.StartAsync(
        new AgentLaunchRequest("go", AgentLaunchPlacement.Background),
        TestContext.Current.CancellationToken);
    SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(Assert.Single(emitted))!;
    channel.Complete(sent.RequestId, Result.Failure<string>(new DomainError("TabClosed", "gone")));

    Result<AgentId> started = await pending.ConfigureAwait(true);
    Assert.False(started.IsSuccess);
    Assert.Equal("TabClosed", started.Error.Code);
  }

  [Fact]
  public async Task StartAsync_AnsweringWithANonGuid_FailsMalformed_RatherThanInventingAnId()
  {
    (WireAgentLaunchPort port, SessionRequestChannel channel, List<string> emitted) = Make();

    Task<Result<AgentId>> pending = port.StartAsync(
        new AgentLaunchRequest("go", AgentLaunchPlacement.Background),
        TestContext.Current.CancellationToken);
    SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(Assert.Single(emitted))!;
    channel.Complete(sent.RequestId, Result.Success("not-a-guid"));

    Result<AgentId> started = await pending.ConfigureAwait(true);
    Assert.False(started.IsSuccess);
    Assert.Equal("SessionResponseMalformed", started.Error.Code);
  }
}
