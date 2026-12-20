using System.Globalization;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Desktop.ViewModels;

/// <summary>One step of a run's journal, as the Workflows view draws it: what the script called, how
///     it settled, how long it took, and a preview of what it produced.
///     <para>THE JOURNAL IS THE ONLY SOURCE. A script declares no node list, so what the graph
///     draws is exactly what the run recorded - which is why a workflow that has never run draws
///     nothing and says so.</para>
///     <para>THE PREVIEW IS THE RECORDED VALUE, BOUNDED. A step's value is JSON, and a reader
///     scanning a run wants the shape of what it produced rather than the whole of it; the full
///     record is what `workflow.run-status` renders.</para></summary>
internal sealed record WorkflowNodeViewModel
{
  /// <summary>The step's id, which is its identity in the journal.</summary>
  public required string ActionId { get; init; }

  /// <summary>Which workflow call recorded the step.</summary>
  public required WorkflowStepKind Kind { get; init; }

  /// <summary>The step's 1-based position in the order the script reached it.</summary>
  public required int Position { get; init; }

  /// <summary>Where the step stands.</summary>
  public required WorkflowNodeStatus Status { get; init; }

  /// <summary>What the step produced or why it failed, or null.</summary>
  public string? Detail { get; init; }

  /// <summary>How long the step took, or null while it has not settled.
  ///     <para>A STEP THAT HAS NOT ENDED HAS NO DURATION. Reporting zero would read as
  ///     instantaneous rather than as still running.</para></summary>
  public TimeSpan? Duration { get; init; }

  /// <summary>The session the step is waiting for, or null when it waits for none.
  ///     <para>A RUN BLOCKED ON A SESSION SAYS WHICH ONE. An agent step spends its whole turn
  ///     waiting, and a reader who cannot see which session it waits for cannot tell a slow
  ///     session from a stuck run.</para></summary>
  public string? WaitingOnSession { get; init; }

  /// <summary>The step's caption: its id, which is the name the script gave it.</summary>
  public string DisplayName => ActionId.Length > 0
      ? ActionId
      : string.Create(CultureInfo.InvariantCulture, $"(step {Position})");

  /// <summary>The step's second line: its kind and how long it took.
  ///     <para>THE DURATION IS PART OF THE SUBTITLE rather than a column, because the pane is a
  ///     narrow rail and a per-step column would push the value preview off it.</para></summary>
  public string Subtitle => Duration is { } took
      ? string.Create(CultureInfo.InvariantCulture, $"{KindWord} \u00B7 {Elapsed(took)}")
      : KindWord;

  /// <summary>Which workflow call recorded the step, as a reader reads it: the harness's own
  ///     word for the call, never the enum's name.</summary>
  public string KindWord => Kind switch
  {
    WorkflowStepKind.Step => "step",
    WorkflowStepKind.Agent => "agent session",
    WorkflowStepKind.Parallel => "parallel, stops at first failure",
    WorkflowStepKind.ParallelSettled => "parallel, per-item outcome",
    _ => Kind.ToString(),
  };

  /// <summary>The status as one word, for the box's own label.</summary>
  public string StatusText => Status switch
  {
    WorkflowNodeStatus.Pending => "not reached",
    WorkflowNodeStatus.Running => "running",
    WorkflowNodeStatus.Succeeded => "done",
    WorkflowNodeStatus.Failed => "failed",
    WorkflowNodeStatus.Skipped => "skipped",
    _ => Status.ToString(),
  };

  /// <summary>True while the step is in flight, which the view draws differently from a settled
  ///     one.</summary>
  public bool IsRunning => Status == WorkflowNodeStatus.Running;

  /// <summary>True once the step can no longer change.</summary>
  public bool IsSettled => Status is WorkflowNodeStatus.Succeeded
      or WorkflowNodeStatus.Failed
      or WorkflowNodeStatus.Skipped;

  /// <summary>True when the step finished and counted as done.</summary>
  public bool IsSucceeded => Status == WorkflowNodeStatus.Succeeded;

  /// <summary>True for a step the run has not reached.</summary>
  public bool IsUnreached => Status == WorkflowNodeStatus.Pending;

  /// <summary>True for a step the run deliberately did not run.</summary>
  public bool IsSkipped => Status == WorkflowNodeStatus.Skipped;

  /// <summary>True when the step settled as refused, which fails the run and must not read like
  ///     a step that merely finished.</summary>
  public bool IsFailed => Status == WorkflowNodeStatus.Failed;

  /// <summary>True when the step is waiting for a session, which the view marks so a waiting
  ///     run does not read like a stalled one.</summary>
  public bool IsWaiting => WaitingOnSession is not null;

  /// <summary>Draws one journal row.
  ///     <para>THE DURATION IS THE RECORD'S OWN TWO TIMESTAMPS, never a clock read at render
  ///     time: a step that settled an hour ago took what it took, and a view that subtracted
  ///     from now would report a duration that grows while nobody is looking.</para></summary>
  /// <param name="step">The journal row.</param>
  /// <param name="position">Its 1-based position in the journal.</param>
  /// <param name="waitingOnSession">The session it waits for, or null.</param>
  public static WorkflowNodeViewModel For(WorkflowStepState step, int position,
      string? waitingOnSession = null)
  {
    ArgumentNullException.ThrowIfNull(step);
    return new WorkflowNodeViewModel
    {
      ActionId = step.StepId,
      Kind = step.Kind,
      Position = position,
      Status = step.Status,
      Detail = step.Detail,
      Duration = step.StartedAt is { } started && step.EndedAt is { } ended
          ? ended - started
          : null,
      WaitingOnSession = waitingOnSession,
    };
  }

  /// <summary>A duration as a reader reads it: milliseconds under a second, seconds under a
  ///     minute, and minutes and seconds beyond.
  ///     </summary>
  /// <param name="took">The duration to render.</param>
  public static string Elapsed(TimeSpan took) => took switch
  {
    { TotalSeconds: < 1 } => string.Create(CultureInfo.InvariantCulture,
        $"{took.TotalMilliseconds:F0} ms"),
    { TotalMinutes: < 1 } => string.Create(CultureInfo.InvariantCulture, $"{took.TotalSeconds:F1} s"),
    _ => string.Create(CultureInfo.InvariantCulture, $"{took.Minutes} m {took.Seconds} s"),
  };
}
