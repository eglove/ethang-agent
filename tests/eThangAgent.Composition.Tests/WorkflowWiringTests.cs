using eThangAgent.AgentDomain;
using eThangAgent.CapabilityDomain;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using Microsoft.Extensions.DependencyInjection;

namespace eThangAgent.Composition.Tests;

/// <summary>The workflow stack is reachable from the container a model's turn runs in, and a
///     two-node document runs to completion through it.
///     <para>THE SURFACE IS THE ASSERTION. Nothing reached these actions before this wiring, so a
///     provider registered but unresolved - or an action name that collides with another
///     provider's - is the failure this class exists to catch: capability action names are
///     globally unique, and a collision throws when the registry is built.</para></summary>
[Trait("Category", "Process")]
public class WorkflowWiringTests
{
  private const string TwoSteps = """
      var first = Workflow.Step("set_one", () => "hello from the workflow");
      Workflow.Log("said: " + first);
      return first;
      """;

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
  public void Container_ResolvesTheWorkflowProvider_WithThirteenValidActions()
  {
    using ServiceProvider services = Build();
    WorkflowCapabilityProvider provider = services.GetRequiredService<WorkflowCapabilityProvider>();

    Assert.Equal("workflow", provider.Id);
    Assert.Equal(13, provider.Actions.Count);
    Assert.All(provider.Actions, a => Assert.True(CapabilityNameRules.IsValidActionName(a.Name)));
  }

  [Fact]
  public void RootSurface_ResolvesWorkflowActions()
  {
    using ServiceProvider services = Build();
    Func<ICapabilityRegistry> surface = services.GetRequiredService<Func<ICapabilityRegistry>>();

    Assert.True(surface().Resolve("workflow.create").IsSuccess);
    Assert.True(surface().Resolve("workflow.start").IsSuccess);
    Assert.True(surface().Resolve("workflow.validate").IsSuccess);
  }

  /// <summary>Every workflow action keeps its own name on the shared surface. A collision throws
  ///     when the registry is built, so this is the assertion that the rename held.</summary>
  [Fact]
  public void EveryWorkflowActionName_IsUniqueOnTheSurface()
  {
    using ServiceProvider services = Build();
    ICapabilityRegistry registry = services.GetRequiredService<ICapabilityRegistry>();

    List<string> duplicates = [.. registry.Providers.SelectMany(p => p.Actions)
        .GroupBy(a => a.Name, StringComparer.Ordinal)
        .Where(g => g.Count() > 1)
        .Select(g => g.Key)];

    Assert.Empty(duplicates);
  }

  /// <summary>A container that owns no run HANDS THE COMMAND OVER: the fact is published for
  ///     the process that owns a cell, and the run stays Pending here.
  ///     <para>THIS IS THE HOST'S SHAPE. A conversation host runs a turn but owns no cell, so a
  ///     run it started itself would launch nothing for its session nodes and report work it
  ///     never did; the handover is what makes the app perform it instead.</para></summary>
  [Fact]
  public async Task AContainerWithNoOwner_HandsTheStartOver_AndLeavesTheRunPending()
  {
    using ServiceProvider services = Build();
    IWorkflowStore store = services.GetRequiredService<IWorkflowStore>();
    IAgentEvents events = services.GetRequiredService<IAgentEvents>();
    CancellationToken ct = TestContext.Current.CancellationToken;
    int runId = await SeedRunAsync(store, ct).ConfigureAwait(true);
    List<WorkflowChangedEvent> facts = [];
    using IDisposable lease = events.Subscribe(new Collector(facts));

    Result<bool> started = await services.GetRequiredService<IWorkflowGraphRunner>()
        .StartAsync(runId, ct).ConfigureAwait(true);

    Assert.True(started.IsSuccess, started.Error?.Message);
    Assert.Contains(facts, fact => fact.RunId == runId && fact.Change == "started");
    Result<WorkflowRun> run = await store.GetRunAsync(runId, ct).ConfigureAwait(true);
    Assert.True(run.IsSuccess, run.Error?.Message);
    Assert.Equal(WorkflowRunStatus.Pending, run.Value.Status);
  }

  /// <summary>A container that has installed an owner RUNS the script: the same command, the same
  ///     seam, and the run reaches its end with the journal a resume would replay.
  ///     <para>THE RUN IS OBSERVED ON ITS OWN STREAM, which is what a graph view reads: the wait
  ///     is the completion fact, bounded by the ceiling, and the record is asserted afterwards so
  ///     the journal and the fingerprint are proven to have been written.</para></summary>
  [Fact]
  public async Task AContainerWithAnOwner_RunsATwoStepScript_ToCompletion()
  {
    using ServiceProvider services = Build();
    IWorkflowStore store = services.GetRequiredService<IWorkflowStore>();
    WorkflowOwnerCarrier carrier = services.GetRequiredService<WorkflowOwnerCarrier>();
    WorkflowChangePublisher owned = services.GetRequiredService<WorkflowChangePublisher>();
    carrier.Install(new WorkflowOwner(owned, services.GetRequiredService<IWorkflowSessionRunner>(),
        services.GetService<IWorkflowCompletionGate>()));
    IWorkflowGraphRunner runner = services.GetRequiredService<IWorkflowGraphRunner>();
    CancellationToken ct = TestContext.Current.CancellationToken;
    int runId = await SeedRunAsync(store, ct).ConfigureAwait(true);

    List<WorkflowGraphEvent> facts = [];
    Task collect = Task.Run(async () =>
    {
      await foreach (WorkflowGraphEvent fact in runner.EventsAsync(runId, ct)
          .ConfigureAwait(false))
      {
        facts.Add(fact);
      }
    }, ct);

    Result<bool> started = await runner.StartAsync(runId, ct).ConfigureAwait(true);
    Assert.True(started.IsSuccess, started.Error?.Message);
    await collect.WaitAsync(TestCeiling.Value, ct).ConfigureAwait(true);
    // THE RECORD IS WRITTEN ASYNCHRONOUSLY, so the wait is for the writer to finish rather than
    // for a moment to pass: reading the run before its facts are recorded would assert on a
    // checkpoint that is on its way.
    await owned.WhenRecordedAsync(runId, ct).ConfigureAwait(true);

    Assert.Contains(facts, fact => fact.Kind == WorkflowGraphEventKind.RunCompleted);
    Result<WorkflowRun> settled = await store.GetRunAsync(runId, ct).ConfigureAwait(true);
    Assert.True(settled.IsSuccess, settled.Error?.Message);
    Assert.Equal(WorkflowRunStatus.Completed, settled.Value.Status);
    Assert.False(string.IsNullOrWhiteSpace(settled.Value.ScriptFingerprint),
        "a completed run carries the fingerprint a resume compares against");
    Assert.True(settled.Value.Journal.IsReplayable("set_one"),
        "the step the script settled is in the run's journal");
    Assert.Contains("hello from the workflow", settled.Value.ExitValue, StringComparison.Ordinal);
  }

  /// <summary>Stores the two-step script and a Pending run of it, answering the run id.</summary>
  private static async Task<int> SeedRunAsync(IWorkflowStore store, CancellationToken ct)
  {
    Result<WorkflowDefinition> created = await store.CreateAsync(
        WorkflowDefinition.New("probe", TwoSteps, null, null, null, DateTimeOffset.UtcNow), ct)
        .ConfigureAwait(true);
    Assert.True(created.IsSuccess, created.Error?.Message);
    Result<WorkflowRun> run = await store.CreateRunAsync(
        WorkflowRun.New(created.Value.Id, created.Value.Version, null), ct).ConfigureAwait(true);
    Assert.True(run.IsSuccess, run.Error?.Message);
    return run.Value.Id;
  }

  /// <summary>The delegating runner cannot be installed as the owner it delegates to.
  ///     <para>THE FAILURE THIS PREVENTS IS A CRASH, NOT A WRONG ANSWER. A container's
  ///     IWorkflowGraphRunner resolves the installed owner's runner; installing that same
  ///     instance as the owner makes every command resolve back to itself, and the recursion
  ///     exhausts the stack - which no test can catch after the fact, because the process is
  ///     gone. The refusal is what makes the mistake a message instead.</para></summary>
  [Fact]
  public void InstallingTheDelegatingRunnerAsTheOwner_IsRefused()
  {
    using ServiceProvider services = Build();
    WorkflowOwnerCarrier carrier = services.GetRequiredService<WorkflowOwnerCarrier>();
    IWorkflowGraphRunner delegator = services.GetRequiredService<IWorkflowGraphRunner>();

    InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() =>
        carrier.Install(new WorkflowOwner(delegator,
            services.GetRequiredService<IWorkflowSessionRunner>(),
            services.GetService<IWorkflowCompletionGate>())));

    Assert.Contains("delegating runner", refused.Message, StringComparison.Ordinal);
    Assert.Null(carrier.Owner);
  }

  /// <summary>The publisher is installable as the owner, and the container then performs the
  ///     command instead of handing it over.
  ///     <para>THE DESKTOP INSTALLS THIS INSTANCE. A guard that refused the publisher too would
  ///     leave the app unable to own its own runs, so the refusal above has to name exactly one
  ///     runner and this asserts the other side of that line.</para></summary>
  [Fact]
  public void InstallingThePublisherAsTheOwner_IsAccepted()
  {
    using ServiceProvider services = Build();
    WorkflowOwnerCarrier carrier = services.GetRequiredService<WorkflowOwnerCarrier>();

    carrier.Install(new WorkflowOwner(services.GetRequiredService<WorkflowChangePublisher>(),
        services.GetRequiredService<IWorkflowSessionRunner>(),
        services.GetService<IWorkflowCompletionGate>()));

    Assert.NotNull(carrier.Owner);
  }

  /// <summary>Collects the workflow facts a container publishes.</summary>
  private sealed class Collector(List<WorkflowChangedEvent> facts) : IAgentEventSubscriber
  {
    public void OnEvent(AgentEvent evt)
    {
      if (evt is WorkflowChangedEvent changed)
      {
        facts.Add(changed);
      }
    }
  }
}
