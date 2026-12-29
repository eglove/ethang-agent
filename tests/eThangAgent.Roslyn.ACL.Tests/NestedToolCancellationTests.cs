using eThangAgent.CapabilityDomain;
using eThangAgent.TestSupport;

namespace eThangAgent.Roslyn.ACL.Tests;

/// <summary>A turn stop reaches a nested capability invocation that is still in flight: the
///     tool's own cancellation token fires, so a long-running computer-tool broker request
///     is cancelled instead of running to its own nested budget after the turn stopped.</summary>
public class NestedToolCancellationTests
{
  private sealed class BlockingProvider : ICapabilityProvider
  {
    public string Id => "cap";

    public IReadOnlyList<ActionDescriptor> Actions { get; } =
        [new ActionDescriptor("block", "Blocks until cancelled.", "Contract text.", [])];

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource<bool> ObservedCancellation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<CapabilityInvocationResult> InvokeAsync(string actionName,
        string jsonArguments, CancellationToken ct = default)
    {
      _ = Started.TrySetResult();
      using CancellationTokenRegistration registration =
          ct.Register(
              static state =>
              {
                if (state is TaskCompletionSource<bool> source)
                {
                  _ = source.TrySetResult(true);
                }
              },
              ObservedCancellation);
      try
      {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
      }
      finally
      {
        _ = ObservedCancellation.TrySetResult(true);
      }

      return CapabilityInvocationResult.Ok("unreachable");
    }
  }

  [Fact]
  public async Task TurnStop_PropagatesToAWaitingNestedToolCall()
  {
    BlockingProvider provider = new();
    CapabilityRegistry registry = CapabilityRegistry.Create([provider]);
    using CancellationTokenSource turn = new();
    ScriptGlobals globals = new(registry, TestTempRoot.Root, TestTempRoot.Root, shellToken: turn.Token);

    Task<string> invocation = Task.Run(
        () => globals.Tools.Invoke("block", new { timeoutSeconds = 30 }),
        TestContext.Current.CancellationToken);
    await provider.Started.Task.WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    await turn.CancelAsync().ConfigureAwait(true);

    // The waiting call ends with the turn's cancellation, never with Error [ToolTimeout]:
    // a timeout outcome would let the script keep running and mask the stop.
    _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invocation).ConfigureAwait(true);
    bool observed = await provider.ObservedCancellation.Task
        .WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(observed, "the nested tool must see its cancellation token fire");
  }
}
