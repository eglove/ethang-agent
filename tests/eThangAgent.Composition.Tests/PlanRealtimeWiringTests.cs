using eThangAgent.AgentDomain;
using eThangAgent.ModelDomain;
using eThangAgent.PlanDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.ToolDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The workbench's Plans view is event-driven (issue #8). Two things must hold
///     for it to be INSTANT in production, and both were broken:
///     <list type="number">
///     <item>the cross-process change signal must be REGISTERED, or the view's poller
///     never starts (MainViewModel resolves it with GetService and gets null);</item>
///     <item>a plan write must publish a <see cref="PlanChangedEvent"/> onto the
///     session's event stream, because every production write is dispatched by the
///     model in the ChildHost process - the app container's PlanService never sees it,
///     so its in-process events can never fire.</item>
///     </list>
///     <para>Together these make one subscribable: the same stream a parent agent
///     follows plan work, so an agent marking a plan step
///     done is visible to the parent AND to the view.</para></summary>
[Trait("Category", "Process")]
public class PlanRealtimeWiringTests
{
  private static ServiceProvider Build()
  {
    using TestAppDatabase db = TestAppDatabase.Create();
    AgentSettings settings = new(
        new OpenRouterSettings("sk-or-test", new Uri("https://openrouter.test")),
        new AgentRunOptions(null, 2));
    return new ServiceCollection()
        .AddEThangAgentCore(settings, Providers.OpenRouter,
            ModelConfig.Create("test/model", 512, 0.5f, 8192).Value!,
            new AgentHostOptions(
                FixedWorkspaceContext.ForPath("app"), new UnrootedPathResolver()), db.Database)
        .BuildServiceProvider();
  }

  [Fact]
  public void Container_RegistersTheChangeSignal()
  {
    // Without this registration MainViewModel's GetService<IChangeSignal>() returns
    // null, PlansViewViewModel.Start() skips its poller, and NOTHING re-reads the
    // plan table until the user switches workbench views.
    using ServiceProvider services = Build();

    IChangeSignal? signal = services.GetService<IChangeSignal>();

    Assert.NotNull(signal);
  }

  [Fact]
  public void Container_WiresThePlanChangePublisherOntoTheService()
  {
    // The bridge is wired INSIDE PlanService's own factory, because DI is lazy and
    // nothing resolves the publisher by name: a separate registration would never be
    // constructed, so it would subscribe to nothing. Resolving the service is
    // therefore what proves the subscription exists - and the publish test below is
    // the behavioral proof that the wiring is live.
    using ServiceProvider services = Build();

    Assert.NotNull(services.GetService<PlanService>());
  }

  [Fact]
  public async Task PlanStatusChange_PublishesAPlanChangedEvent()
  {
    using ServiceProvider services = Build();
    IAgentEvents events = services.GetRequiredService<IAgentEvents>();
    PlanService plans = services.GetRequiredService<PlanService>();
    RecordingSubscriber recorder = new();
    using IDisposable lease = events.Subscribe(recorder);

    Result<Plan> created = await plans.CreateAsync("realtime", "goal", "sess-1", null,
        DateTimeOffset.UtcNow, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(created.IsSuccess, created.Error?.Message ?? "expected success");

    PlanChangedEvent? change = recorder.Events.OfType<PlanChangedEvent>().LastOrDefault();
    Assert.NotNull(change);
    Assert.Equal(created.Value.Id, change.PlanId);
  }

  [Fact]
  public async Task PlanStart_PublishesItsOwnChangeTag()
  {
    // A start is its own act: the plan's status does not move and no step changed, so a reader
    // told only 'steps' or 'status' could not tell 'the plan began' from 'the plan was edited'.
    // The runner advances on this fact, so it has to arrive.
    using ServiceProvider services = Build();
    IAgentEvents events = services.GetRequiredService<IAgentEvents>();
    PlanService plans = services.GetRequiredService<PlanService>();
    RecordingSubscriber recorder = new();
    using IDisposable lease = events.Subscribe(recorder);

    Result<Plan> created = await plans.CreateAsync("realtime", "goal", "sess-1",
        [("one", null)], DateTimeOffset.UtcNow, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(created.IsSuccess, created.Error?.Message ?? "expected success");
    Result<Plan> started = await plans.StartAsync(created.Value.Id, created.Value.Version,
        DateTimeOffset.UtcNow, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(started.IsSuccess, started.Error?.Message ?? "expected the start to succeed");

    PlanChangedEvent? change = recorder.Events.OfType<PlanChangedEvent>()
        .LastOrDefault(e => e.PlanId == created.Value.Id);
    Assert.NotNull(change);
    Assert.Equal("started", change.Change);
    Assert.Null(change.Status);
  }

  /// <summary>A step marked done publishes the fact that says so, and a step ADDED
  ///     publishes a different one.
  ///     <para>THE TWO ARE NOT INTERCHANGEABLE: a chain reader treats a step change as a
  ///     completion, so an append that arrived carrying no kind was read as one - the chain
  ///     settled its step and completed while the session was still working. The kind is what
  ///     separates 'the plan's steps moved' from 'this step is finished'.</para></summary>
  [Fact]
  public async Task AStepMarkedDone_AndAStepAdded_PublishDifferentKinds()
  {
    using ServiceProvider services = Build();
    IAgentEvents events = services.GetRequiredService<IAgentEvents>();
    PlanService plans = services.GetRequiredService<PlanService>();
    RecordingSubscriber recorder = new();
    using IDisposable lease = events.Subscribe(recorder);
    DateTimeOffset now = DateTimeOffset.UtcNow;

    Result<Plan> created = await plans.CreateAsync("kinds", "goal", "sess-1",
        [("one", null)], now, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(created.IsSuccess, created.Error?.Message ?? "expected success");
    Result<Plan> added = await plans.AddStepAsync(created.Value.Id, "two", null,
        created.Value.Version, now, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(added.IsSuccess, added.Error?.Message ?? "expected success");
    Result<Plan> done = await plans.UpdateStepAsync(created.Value.Id, 1,
        step => step with { Status = PlanStepStatus.Done }, added.Value.Version, now,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(done.IsSuccess, done.Error?.Message ?? "expected success");

    List<PlanChangedEvent> facts = [.. recorder.Events.OfType<PlanChangedEvent>()];
    Assert.Contains(facts, fact => fact.StepChange == "added");
    Assert.Contains(facts, fact => fact.StepChange == "updated");
    Assert.DoesNotContain(facts, fact => fact.Change == "steps" && fact.StepChange is null);
  }

  private sealed class RecordingSubscriber : IAgentEventSubscriber
  {
    public List<AgentEvent> Events { get; } = [];

    public void OnEvent(AgentEvent evt) => Events.Add(evt);
  }
}
