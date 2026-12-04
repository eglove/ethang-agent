using System.Collections.ObjectModel;
using System.Globalization;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One connection between two steps of a run's graph: the sequence the script actually
///     took.
///     <para>AN EDGE IS A FACT ABOUT THE RUN, not a declaration. A script declares no edges, so
///     the only sequence that exists is the order the journal recorded - which is why a graph of
///     a script can only be drawn after it has run.</para></summary>
/// <param name="FromStepId">The step the edge leaves.</param>
/// <param name="ToStepId">The step the edge enters.</param>
internal sealed record WorkflowEdgeViewModel(string FromStepId, string ToStepId)
{
  /// <summary>The edge as one line, which is what a text rendering shows and a test asserts.
  ///     </summary>
  public string Display => string.Create(CultureInfo.InvariantCulture, $"{FromStepId} -> {ToStepId}");
}

/// <summary>The graph of one run: every step its journal recorded, in the order the script
///     reached them, and where the run has got to.
///     <para>THE JOURNAL IS THE WHOLE SHAPE. A script declares no node list - its steps are
///     whatever its calls produce - so the graph grows as the run advances and there is nothing
///     to draw before it starts. That is the plan's accepted loss: a declared graph could be
///     drawn ahead of time, a journal cannot.</para>
///     <para>A RUN THAT IS WAITING SAYS WHAT IT WAITS FOR. The step in flight carries the session
///     it is blocked on, so a reader can tell a slow session from a stuck run.</para>
///     <para>READ-ONLY BY CONSTRUCTION. There is no command here that changes a step, an edge, or
///     a script.</para></summary>
internal sealed class WorkflowGraphViewModel
{
  private WorkflowGraphViewModel(IReadOnlyList<WorkflowNodeViewModel> steps,
      IReadOnlyList<WorkflowEdgeViewModel> edges, string? message)
  {
    Nodes = [.. steps];
    Edges = [.. edges];
    Message = message;
  }

  /// <summary>Every step the run recorded, in the order the script reached them.</summary>
  public ObservableCollection<WorkflowNodeViewModel> Nodes { get; }

  /// <summary>The sequence between them.</summary>
  public ObservableCollection<WorkflowEdgeViewModel> Edges { get; }

  /// <summary>Why the graph area is empty, or null when it has something to draw.
  ///     <para>AN EMPTY GRAPH SAYS WHY. A workflow that has never run and a run whose journal is
  ///     empty both draw nothing, and neither is a broken script.</para></summary>
  public string? Message { get; }

  /// <summary>True when there is nothing to draw.</summary>
  public bool IsEmpty => Nodes.Count == 0;

  /// <summary>True when the graph has steps, so the view shows them rather than the message.
  ///     </summary>
  public bool HasNodes => Nodes.Count > 0;

  /// <summary>The step count, as the header reports it.</summary>
  public int NodeCount => Nodes.Count;

  /// <summary>The edge count, as the header reports it.</summary>
  public int EdgeCount => Edges.Count;

  /// <summary>The step the run is in, or null when nothing is in flight.
  ///     <para>THE RUNNING STEP IS WHAT A READER LOOKS FOR FIRST on a long run, so it is
  ///     projected rather than left to be found by scanning.</para></summary>
  public WorkflowNodeViewModel? Running => Nodes.FirstOrDefault(node => node.IsRunning);

  /// <summary>What the run is waiting for, as one line, or null when it waits for nothing.
  ///     <para>IT NAMES THE SESSION, not just the step: a run blocked on an agent step is
  ///     blocked on one session's turn, and which session is the fact a reader cannot derive.
  ///     </para></summary>
  public string? Waiting => Running is { WaitingOnSession: { } session } step
      ? string.Create(CultureInfo.InvariantCulture,
          $"waiting on session {session} in step '{step.ActionId}'.")
      : null;

  /// <summary>A graph with nothing in it and a reason.</summary>
  /// <param name="message">Why there is nothing to draw.</param>
  public static WorkflowGraphViewModel Empty(string message) => new([], [], message);

  /// <summary>Builds one run's graph from its journal.
  ///     <para>THE EDGES ARE THE JOURNAL'S OWN ORDER, one per adjacent pair. A script's control
  ///     flow is its code, so the recorded sequence is the only path that ran - and drawing a
  ///     path the script did not take would be inventing one.</para></summary>
  /// <param name="journal">The run's journal.</param>
  /// <param name="waitingOnSession">The session the in-flight step waits for, or null.
  ///     </param>
  public static WorkflowGraphViewModel For(WorkflowJournal? journal,
      string? waitingOnSession = null)
  {
    IReadOnlyList<WorkflowStepState> steps = journal?.Steps ?? [];
    if (steps.Count == 0)
    {
      return Empty("this run has recorded no step yet; its graph appears as the script reaches them.");
    }

    List<WorkflowNodeViewModel> drawn = [.. steps.Select((step, index) =>
        WorkflowNodeViewModel.For(step, index + 1,
            step.Status == WorkflowNodeStatus.Running ? waitingOnSession : null))];
    List<WorkflowEdgeViewModel> edges = [.. drawn
        .Zip(drawn.Skip(1), (from, to) => new WorkflowEdgeViewModel(from.ActionId, to.ActionId))];
    return new WorkflowGraphViewModel(drawn, edges, null);
  }
}
