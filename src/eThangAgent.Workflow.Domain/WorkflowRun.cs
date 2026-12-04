namespace eThangAgent.WorkflowDomain;

/// <summary>One execution of one workflow version: which definition it ran, the version it
///     started from, where it stands, the script it ran, the session that owns it, and the state
///     of every node reached so far.
///     <para>THE DEFINITION VERSION IS FROZEN AT START. Editing the workflow afterwards
///     increments the definition's version and changes nothing here, so a run always reports the
///     document it actually executed.</para>
///     <para>THE CHECKPOINT IS AN OPAQUE STRING. The runtime's checkpoint type stays inside the
///     ACL that owns it; crossing this seam as a string is what keeps the framework out of the
///     domain.</para>
///     <para>IMMUTABLE. Every mutation returns a copy, and the mutations refuse a transition the
///     run cannot make rather than silently recording it.</para></summary>
/// <param name="Id">The store-assigned id; 0 on a run that has not been saved.</param>
/// <param name="WorkflowId">The definition this run executes.</param>
/// <param name="DefinitionVersion">The definition version the run started from.</param>
/// <param name="Status">Where the run stands.</param>
/// <param name="StartedAt">When the run began, or null while it is Pending.</param>
/// <param name="EndedAt">When the run stopped, or null while it can still advance.</param>
/// <param name="CheckpointId">The checkpoint the run can resume from, or null before the first
///     boundary.</param>
/// <param name="SessionId">The session that owns the run, or null when none was recorded.</param>
/// <param name="Nodes">Every node reached so far, in the order the run reached them.</param>
public sealed record WorkflowRun(
    int Id,
    int WorkflowId,
    int DefinitionVersion,
    WorkflowRunStatus Status,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    string? CheckpointId,
    string? SessionId,
    IReadOnlyList<WorkflowNodeState> Nodes)
{
  /// <summary>The fingerprint of the script this run started with, or null on a run recorded
  ///     before scripts carried one.
  ///     <para>IT IS WHAT MAKES A RESUME SAFE. A replay re-executes the script from the top and
  ///     matches each call to its journal row by id, so a script edited between two runs would
  ///     replay a journal that no longer describes it - and the mismatch would surface as a
  ///     silently skipped step rather than as a refusal. A resume compares this with the script as
  ///     it now stands and refuses a difference.</para>
  ///     <para>NULL IS THE OLD SHAPE, NOT A MISSING VALUE. A run recorded before scripts were
  ///     fingerprinted carries none, which reads as 'readable but not resumable' rather than as a
  ///     corrupt record.</para></summary>
  public string? ScriptFingerprint { get; init; }

  /// <summary>What the script produced when it reached its end, or null while it has not.
  ///     <para>IT IS THE SCRIPT'S OUTPUT AS THE EXEC ENGINE REPORTS IT: every line it printed plus
  ///     the value it returned. Splitting the two apart would be a guess about a boundary the
  ///     engine does not mark.</para></summary>
  public string? ExitValue { get; init; }

  /// <summary>True when this run was recorded before scripts carried a fingerprint, so its journal
  ///     cannot be trusted to describe the script that produced it.</summary>
  public bool IsLegacy => ScriptFingerprint is null;

  /// <summary>The calls this run has settled, which is what a replay reads to decide which calls
  ///     to skip and which to execute.
  ///     <para>IT IS THE REPLAY'S WHOLE INPUT. A run's node list says where the graph stood; the
  ///     journal says which calls produced which values, and only the journal can answer that.
  ///     A run recorded before journals existed carries an empty one, which reads as 'nothing is
  ///     replayable' rather than as a corrupt record.</para></summary>
  public WorkflowJournal Journal { get; init; } = WorkflowJournal.Empty;
  /// <summary>Builds an unsaved Pending run bound to <paramref name="definitionVersion"/>.
  ///     <para>A definition version below <see cref="WorkflowDefinition.FirstVersion"/> is
  ///     refused: no saved definition has ever carried one, so a run claiming to execute it
  ///     names a document that cannot exist.</para></summary>
  /// <param name="workflowId">The definition this run executes.</param>
  /// <param name="definitionVersion">The version it starts from.</param>
  /// <param name="sessionId">The session that owns the run, or null.</param>
  public static WorkflowRun New(int workflowId, int definitionVersion, string? sessionId)
  {
    ArgumentOutOfRangeException.ThrowIfLessThan(workflowId, 1);
    return new WorkflowRun(0, workflowId, RequireDefinitionVersion(definitionVersion),
        WorkflowRunStatus.Pending, null, null, null, sessionId, []);
  }

  /// <summary>True once the run can no longer advance.</summary>
  public bool IsTerminal => WorkflowRunStatuses.IsTerminal(Status);

  /// <summary>True while the run can still advance.</summary>
  public bool CanAdvance => !IsTerminal;

  /// <summary>Marks the run as started, recording when. A run that already started is
  ///     refused: two starts would advance one run twice.</summary>
  /// <param name="now">The clock.</param>
  public WorkflowRun Start(DateTimeOffset now) =>
      StartedAt is not null
          ? throw new WorkflowInputException(
              $"run #{Id} already started at {StartedAt:u}; a run starts once.")
          : this with { Status = WorkflowRunStatus.Running, StartedAt = now };

  /// <summary>Moves the run to <paramref name="status"/>. A terminal run is frozen, and a
  ///     terminal target stamps <paramref name="now"/> as the end.</summary>
  /// <param name="status">The status to move to.</param>
  /// <param name="now">The clock.</param>
  public WorkflowRun SetStatus(WorkflowRunStatus status, DateTimeOffset now)
  {
    WorkflowRunStatus target = WorkflowRunStatuses.Require(status);
    if (IsTerminal)
    {
      throw new WorkflowInputException(
          $"run #{Id} is {Status}; a terminal run does not change status.");
    }

    DateTimeOffset? ended = WorkflowRunStatuses.IsTerminal(target) ? now : EndedAt;
    return this with { Status = target, EndedAt = ended };
  }

  /// <summary>Records the checkpoint the run can resume from.</summary>
  /// <param name="checkpointId">The checkpoint id; non-blank.</param>
  public WorkflowRun WithCheckpoint(string? checkpointId) =>
      this with
      {
        CheckpointId = string.IsNullOrWhiteSpace(checkpointId)
            ? throw new WorkflowInputException("a checkpoint id cannot be blank.")
            : checkpointId,
      };

  /// <summary>Records the session that owns the run.</summary>
  /// <param name="sessionId">The session id, or null to clear it.</param>
  public WorkflowRun WithSession(string? sessionId) => this with { SessionId = sessionId };

  /// <summary>Records the fingerprint of the script the run executes.</summary>
  /// <param name="fingerprint">The fingerprint; non-blank.</param>
  public WorkflowRun WithScriptFingerprint(string? fingerprint) =>
      this with
      {
        ScriptFingerprint = string.IsNullOrWhiteSpace(fingerprint)
            ? throw new WorkflowInputException("a script fingerprint cannot be blank.")
            : fingerprint,
      };

  /// <summary>Records what the script produced.</summary>
  /// <param name="exitValue">The script's output, or null when it produced none.</param>
  public WorkflowRun WithExitValue(string? exitValue) => this with { ExitValue = exitValue };

  /// <summary>Records a settled call, replacing any row already recorded for its id.</summary>
  /// <param name="step">The call state to record.</param>
  public WorkflowRun WithStep(WorkflowStepState step) =>
      this with { Journal = Journal.Record(step) };

  /// <summary>Records a node's state, replacing any state already recorded for that action id.
  ///     <para>REPLACING RATHER THAN APPENDING, because a node re-runs after an interruption and
  ///     the record must show where it stands now rather than every attempt it made.</para>
  ///     </summary>
  /// <param name="node">The node state to record.</param>
  public WorkflowRun WithNode(WorkflowNodeState node)
  {
    ArgumentNullException.ThrowIfNull(node);
    List<WorkflowNodeState> nodes = [.. Nodes.Where(existing => existing.ActionId != node.ActionId), node];
    return this with { Nodes = nodes };
  }

  private static int RequireDefinitionVersion(int definitionVersion) =>
      definitionVersion < WorkflowDefinition.FirstVersion
          ? throw new WorkflowInputException(
              $"definitionVersion is {definitionVersion}; a saved definition starts at "
              + $"version {WorkflowDefinition.FirstVersion}.")
          : definitionVersion;
}
