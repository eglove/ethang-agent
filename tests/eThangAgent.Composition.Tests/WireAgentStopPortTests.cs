using System.Text.Json;
using eThangAgent.AgentDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Transport.ACL;

namespace eThangAgent.Composition.Tests;

/// <summary>The stop port over the session-request channel: a model's agent.cancel for an agent
///     its own runtime does not own rides the wire the app already answers launches on.
///     <para>WHAT THESE PIN: the payload names the agent to stop and starts nothing; the answer
///     is parsed strictly as an id; an unreachable stop fails with the channel's own code; and
///     the app's refusal reaches the caller verbatim.</para></summary>
public class WireAgentStopPortTests
{
  private static (WireAgentStopPort Port, SessionRequestChannel Channel, List<string> Emitted) Make()
  {
    SessionRequestChannel channel = new();
    List<string> emitted = [];
    channel.Connect(emitted.Add);
    return (new WireAgentStopPort(channel), channel, emitted);
  }

  [Fact]
  public async Task StopAsync_EmitsAStopRequestNamingTheAgent_AndAnswersWithItsId()
  {
    (WireAgentStopPort port, SessionRequestChannel channel, List<string> emitted) = Make();
    AgentId target = AgentId.NewId();

    Task<Result<AgentId>> pending = port.StopAsync(target, TestContext.Current.CancellationToken);
    SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(Assert.Single(emitted))!;
    channel.Complete(sent.RequestId, Result.Success(target.ToString()));

    Result<AgentId> stopped = await pending.ConfigureAwait(true);
    Assert.True(stopped.IsSuccess, stopped.Error?.Message);
    Assert.Equal(target, stopped.Value);
    Assert.Equal(target.ToString(), sent.StopAgentId);
    Assert.Equal(string.Empty, sent.Prompt);
  }

  [Fact]
  public async Task StopAsync_WithoutALiveTurn_FailsUnreachable()
  {
    WireAgentStopPort port = new(new SessionRequestChannel());

    Result<AgentId> stopped = await port.StopAsync(AgentId.NewId(),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.False(stopped.IsSuccess);
    Assert.Equal("SessionRequestUnreachable", stopped.Error.Code);
  }

  [Fact]
  public async Task StopAsync_AppRefusal_ReachesTheCallerVerbatim()
  {
    (WireAgentStopPort port, SessionRequestChannel channel, List<string> emitted) = Make();

    Task<Result<AgentId>> pending = port.StopAsync(AgentId.NewId(),
        TestContext.Current.CancellationToken);
    SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(Assert.Single(emitted))!;
    channel.Complete(sent.RequestId, Result.Failure<string>(
        new DomainError("NotRunning", "agent is idle; nothing to stop.")));

    Result<AgentId> stopped = await pending.ConfigureAwait(true);
    Assert.False(stopped.IsSuccess);
    Assert.Equal("NotRunning", stopped.Error.Code);
  }

  [Fact]
  public async Task StopAsync_MalformedAnswer_FailsMalformed()
  {
    (WireAgentStopPort port, SessionRequestChannel channel, List<string> emitted) = Make();

    Task<Result<AgentId>> pending = port.StopAsync(AgentId.NewId(),
        TestContext.Current.CancellationToken);
    SessionRequestPayload sent = JsonSerializer.Deserialize<SessionRequestPayload>(Assert.Single(emitted))!;
    channel.Complete(sent.RequestId, Result.Success("not-a-guid"));

    Result<AgentId> stopped = await pending.ConfigureAwait(true);
    Assert.False(stopped.IsSuccess);
    Assert.Equal("SessionResponseMalformed", stopped.Error.Code);
  }
}
