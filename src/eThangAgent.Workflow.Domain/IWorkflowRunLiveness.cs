namespace eThangAgent.WorkflowDomain;

/// <summary>Whether a run is actually advancing right now, answered by the party that would
///     know: the process driving it.
///     <para>A RUN'S STATUS IS A RECORD, NOT A LIVENESS SIGNAL. A row left Running by a process
///     that is gone reads exactly like one being driven, so a decision made on the status alone
///     lets a dead run block live work for ever. This seam is the question that separates the
///     two, and it is deliberately narrow: it says nothing about what a run is doing, only
///     whether anything is doing it.</para>
///     <para>A HOST THAT CANNOT DRIVE ANYTHING ANSWERS FALSE, which is the honest answer: a
///     container that hands its runs over is not driving them.</para></summary>
public interface IWorkflowRunLiveness
{
  /// <summary>True when this process is driving <paramref name="runId"/>.</summary>
  /// <param name="runId">The run to ask about.</param>
  bool IsBeingDriven(int runId);

  /// <summary>The runs this process is driving right now: the same question as
  ///     <see cref="IsBeingDriven"/>, asked for the whole set rather than one id.
  ///     <para>A snapshot, so a caller that walks it is not racing the runner's own map.
  ///     </para></summary>
  IReadOnlyCollection<int> DrivenRunIds { get; }
}
