using eThangAgent.CapabilityDomain;
using eThangAgent.ToolDomain;

namespace eThangAgent.Capability.Domain.Tests;

/// <summary>Dispatch resumes on the thread pool, never back through the caller's
///     synchronization context: a provider that completes off the calling thread must not
///     post its continuation to a UI context.</summary>
public class DispatchSynchronizationContextTests
{
  [Fact]
  public async Task CapabilityRegistry_InvokeAsync_DoesNotCaptureTheCallersContext()
  {
    TaskCompletionSource<CapabilityInvocationResult> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    GatedProvider provider = new("agent", gate.Task);
    CapabilityRegistry registry = CapabilityRegistry.Create([provider]);
    ResolvedCapability capability = registry.Resolve("read").Value!;
    CountingSynchronizationContext context = new();

    Task<CapabilityInvocationResult> pending = RunUnder(context,
        () => registry.InvokeAsync(capability, "{}", TestContext.Current.CancellationToken));
    gate.SetResult(CapabilityInvocationResult.Ok("ok"));
    CapabilityInvocationResult result = await pending.ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal(0, context.Posts);
  }

  [Fact]
  public async Task MergedCapabilityProvider_InvokeAsync_DoesNotCaptureTheCallersContext()
  {
    TaskCompletionSource<CapabilityInvocationResult> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    MergedCapabilityProvider provider = new("merged", [new GatedProvider("a", gate.Task)]);
    CountingSynchronizationContext context = new();

    Task<CapabilityInvocationResult> pending = RunUnder(context,
        () => provider.InvokeAsync("read", "{}", TestContext.Current.CancellationToken));
    gate.SetResult(CapabilityInvocationResult.Ok("ok"));
    CapabilityInvocationResult result = await pending.ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal(0, context.Posts);
  }

  [Fact]
  public async Task AgentToolsProvider_InvokeAsync_DoesNotCaptureTheCallersContext()
  {
    TaskCompletionSource<ToolResult> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    AgentToolsProvider provider = new("agent", [new AgentToolBinding(new GatedTool(gate.Task), "Gated.")]);
    CountingSynchronizationContext context = new();

    Task<CapabilityInvocationResult> pending = RunUnder(context,
        () => provider.InvokeAsync("gated", "{}", TestContext.Current.CancellationToken));
    gate.SetResult(new ToolResult("ok", false));
    CapabilityInvocationResult result = await pending.ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal(0, context.Posts);
  }

  [Fact]
  public async Task PlanModeCapabilityRegistry_InvokeAsync_DoesNotCaptureTheCallersContext()
  {
    TaskCompletionSource<CapabilityInvocationResult> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    GatedProvider provider = new("agent", gate.Task);
    PlanModeCapabilityRegistry registry = new(CapabilityRegistry.Create([provider]), () => false, static () => { });
    ResolvedCapability capability = registry.Resolve("read").Value!;
    CountingSynchronizationContext context = new();

    Task<CapabilityInvocationResult> pending = RunUnder(context,
        () => registry.InvokeAsync(capability, "{}", TestContext.Current.CancellationToken));
    gate.SetResult(CapabilityInvocationResult.Ok("ok"));
    CapabilityInvocationResult result = await pending.ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal(0, context.Posts);
  }

  private static Task<T> RunUnder<T>(SynchronizationContext context, Func<Task<T>> call)
  {
    SynchronizationContext? previous = SynchronizationContext.Current;
    SynchronizationContext.SetSynchronizationContext(context);
    try
    {
      return call();
    }
    finally
    {
      SynchronizationContext.SetSynchronizationContext(previous);
    }
  }

  private sealed class CountingSynchronizationContext : SynchronizationContext
  {
    private int _posts;

    public int Posts => Volatile.Read(ref _posts);

    public override void Post(SendOrPostCallback d, object? state)
    {
      _ = Interlocked.Increment(ref _posts);
      base.Post(d, state);
    }
  }

  private sealed class GatedProvider(string id, Task<CapabilityInvocationResult> pending) : ICapabilityProvider
  {
    public string Id { get; } = id;
    public IReadOnlyList<ActionDescriptor> Actions { get; } = [new ActionDescriptor("read", "sum", "desc", [])];

    public Task<CapabilityInvocationResult> InvokeAsync(
        string actionName, string jsonArguments, CancellationToken ct = default) => pending;
  }

  private sealed class GatedTool(Task<ToolResult> pending) : ITool
  {
    public ToolDefinition Definition { get; } = new("gated", "Gated tool.", []);

    public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default) => pending;
  }
}
