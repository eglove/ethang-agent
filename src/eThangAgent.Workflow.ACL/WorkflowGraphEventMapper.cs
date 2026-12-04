using eThangAgent.WorkflowDomain;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Declarative;

namespace eThangAgent.Workflow.ACL;

/// <summary>Translates the runtime's own event types into the domain's fact record, so nothing
///     outside this project references the runtime to read a run.
///     <para>THE MAPPER IS TOTAL, NOT SELECTIVE. A runtime event with no domain equivalent maps to
///     null and is dropped rather than being coerced into the nearest kind: a reader told 'a node
///     started' when what happened was a conversation update would act on a fact that did not
///     occur.</para>
///     <para>THE EXECUTOR ID IS THE ACTION ID. A declarative document names each action, and the
///     runtime carries that name as the executor id, so the id a checkpoint addresses and the id a
///     node state records are the same string.</para></summary>
public static class WorkflowGraphEventMapper
{
  /// <summary>Maps one runtime event, or returns null when the domain has no fact for it.</summary>
  /// <param name="runId">The run the event belongs to.</param>
  /// <param name="source">The runtime's event.</param>
  /// <param name="at">When it was observed.</param>
  public static WorkflowGraphEvent? Map(int runId, WorkflowEvent source, DateTimeOffset at)
  {
    ArgumentNullException.ThrowIfNull(source);
    return source is ExecutorEvent executor ? MapExecutor(runId, executor, at) : MapRun(runId, source, at);
  }

  private static WorkflowGraphEvent? MapExecutor(int runId, ExecutorEvent source, DateTimeOffset at) =>
      KindOf(source) is { } kind ? WorkflowGraphEvent.Node(runId, kind, source.ExecutorId, DetailOf(source), at) : null;

  private static WorkflowGraphEvent? MapRun(int runId, WorkflowEvent source, DateTimeOffset at) => source switch
  {
    WorkflowStartedEvent => WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.RunStarted, null, at),
    // A GRAPH OUTPUT IS NOT THE RUN'S COMPLETION. Every activity node yields one, so reading an
    // output as completion reported a run finished once per activity - and before the node that
    // produced it had settled. The end of the stream is what completes a run, and the runner
    // publishes that itself.
    MessageActivityEvent activity => WorkflowGraphEvent.Run(runId,
        WorkflowGraphEventKind.NodeSpoke, activity.Message, at),
    WorkflowErrorEvent error => WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.RunFailed,
        Describe(error.Data), at),
    SuperStepCompletedEvent superStep => WorkflowGraphEvent.Run(runId, WorkflowGraphEventKind.Checkpointed,
        superStep.CompletionInfo?.Checkpoint?.CheckpointId, at),
    _ => null,
  };

  /// <summary>The domain kind an executor event reports, or null when it reports none.</summary>
  private static WorkflowGraphEventKind? KindOf(ExecutorEvent source) => source switch
  {
    ExecutorInvokedEvent => WorkflowGraphEventKind.NodeStarted,
    ExecutorCompletedEvent => WorkflowGraphEventKind.NodeSucceeded,
    ExecutorFailedEvent => WorkflowGraphEventKind.NodeFailed,
    _ => null,
  };

  private static string? DetailOf(ExecutorEvent source) =>
      source is ExecutorFailedEvent failed ? Describe(failed.Data) : null;

  /// <summary>A fault's message, unwrapped from the invocation wrapper the runtime adds when a
  ///     handler throws.</summary>
  private static string? Describe(object? fault) => fault switch
  {
    null => null,
    Exception { InnerException: { } inner } => inner.Message,
    Exception outer => outer.Message,
    _ => fault.ToString(),
  };
}
