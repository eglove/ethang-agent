using System.Globalization;
using System.Text;
using System.Text.Json;
using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>The model-facing capability door over workflows: twelve actions with strict JSON
///     argument parsing, validation before every save, and verbatim output contracts.
///     <para>VALIDATION PRECEDES PERSISTENCE, ALWAYS. A create or an edit that saved first and
///     validated afterwards would leave a row behind for a document the runtime cannot build, and
///     the row would then be the thing every later reader has to defend against. The refusal
///     happens before the write, so a refused call changes nothing.</para>
///     <para>THE DOCUMENT'S SHAPE COMES FROM THE VALIDATOR. A start that has to know whether a
///     document declares anything runnable, and a show that has to name its nodes, read the shape
///     the validator already parsed rather than reading the YAML a second time - one reader for
///     the document, so a document cannot be valid to one and empty to the other.</para>
///     <para>PARSE FAILURES RENDER 'Error [InvalidActionInput]'; an unknown action renders
///     'Error [UnknownAction]'; every other refusal renders its own code verbatim so a caller can
///     branch on the name rather than on the sentence.</para></summary>
/// <param name="store">The definitions, runs and node states.</param>
/// <param name="validator">The YAML validator, consulted before every save and before every
///     start.</param>
/// <param name="runner">The graph runner that starts, pauses, resumes and cancels a run.</param>
/// <param name="reviewStore">The review record, or null on a host that cannot record one.</param>
/// <param name="sessionId">The session authoring the call, or null when the host has none.
///     </param>
/// <param name="clock">The clock.</param>
public sealed class WorkflowCapabilityProvider(
    IWorkflowStore store,
    IWorkflowYamlValidator validator,
    IWorkflowGraphRunner runner,
    IWorkflowReviewStore? reviewStore = null,
    Func<string?>? sessionId = null,
    Func<DateTimeOffset>? clock = null)
    : ICapabilityProvider
{
  /// <summary>The provider's id: the prefix every action is addressed by.</summary>
  public const string ProviderId = "workflow";

  private const string IdParam = "id";
  private const string RunIdParam = "runId";
  private const string NameParam = "name";
  private const string YamlParam = "yaml";
  private const string DescriptionParam = "description";
  private const string MaxConcurrencyParam = "maxConcurrency";
  private const string EvidenceParam = "evidence";
  private const string StatusParam = "status";
  private const string VerdictParam = "verdict";
  private const string ScoresParam = "scores";
  private const string FindingsParam = "findings";
  private const string NotesParam = "notes";

  private const string InvalidActionInputCode = "InvalidActionInput";
  private const string InvalidTransitionCode = "InvalidTransition";
  private const string InvalidWorkflowYamlCode = "InvalidWorkflowYaml";
  private const string ReviewUnsupportedCode = "ReviewUnsupported";
  private const string NotStarted = "not started";
  private const string NotEnded = "not ended";
  private const string NoCheckpoint = "none";

  private static readonly string[] CreateParameters =
      [NameParam, YamlParam, DescriptionParam, MaxConcurrencyParam, EvidenceParam];

  private readonly IWorkflowStore _store = store ?? throw new ArgumentNullException(nameof(store));
  private readonly IWorkflowYamlValidator _validator =
      validator ?? throw new ArgumentNullException(nameof(validator));
  private readonly IWorkflowGraphRunner _runner = runner ?? throw new ArgumentNullException(nameof(runner));
  private readonly IWorkflowReviewStore? _reviewStore = reviewStore;
  private readonly Func<string?> _sessionId = sessionId ?? (() => null);
  private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);

  public string Id => ProviderId;

  public IReadOnlyList<ActionDescriptor> Actions { get; } =
  [
      new("create", "Create a workflow from a YAML document, validating it first.",
          "VALIDATION PRECEDES THE SAVE: a document the runtime cannot build is refused and NO ROW IS CREATED, so the catalog never holds a definition that cannot run. yaml must declare its actions under beginDialog (kind: OnConversationStart) or a trigger; an action at the document's root is refused, because the runtime builds no executor for it and the action would never run. Output contract: '[workflow] created #<id>' and nothing else - show renders the definition, its nodes and its runs. Errors: InvalidActionInput (bad params), InvalidWorkflowYaml (the document was refused; the message names the root kind, the action id, or the rule it broke).",
          [
            new ActionParameter(NameParam, ActionParameterTypes.StringType, "Required. Non-empty catalog name."),
            new ActionParameter(YamlParam, ActionParameterTypes.StringType, "Required. The whole YAML document, non-empty."),
            new ActionParameter(DescriptionParam, ActionParameterTypes.StringType, "Optional. Prose for the catalog."),
            new ActionParameter(MaxConcurrencyParam, ActionParameterTypes.IntegerType, "Optional. How many session nodes may run at once; at least 1. Omit for 1."),
            new ActionParameter(EvidenceParam, ActionParameterTypes.StringType, "Optional. JSON declaring the evidence a session node must produce before it counts as done."),
          ],
          [NameParam, YamlParam]),
      new("validate", "Validate a YAML document and report what is wrong with it, saving nothing.",
          "VALIDATE WITHOUT SAVING is the call to make while a document is still being written: nothing is stored, no row is touched, and the answer is the same report create and edit apply. Output contract: '[workflow] valid: <n> node(s)' when the document is runnable; otherwise '[workflow] invalid: <n> error(s)' followed by one line per fault, two-space indented, each naming the action id it belongs to when the fault belongs to one. Errors: InvalidActionInput (bad params). An invalid document is NOT an error: it is a successful call carrying the report.",
          [new ActionParameter(YamlParam, ActionParameterTypes.StringType, "Required. The whole YAML document to check.")],
          [YamlParam]),
      new("show", "Display one workflow: its definition, its nodes, its runs, and each run's node states.",
          "Output contract:\n[workflow #<id> v<version> | <maxConcurrency> session(s) at a time | updated <timestamp>] <name>\n<description, or 'no description'>\n<n> node(s):\n  <position>. [ <kind> ] <actionId>\n<r> run(s):\n  run #<runId> [ <status> ] v<definitionVersion> started <timestamp|'not started'> ended <timestamp|'not ended'> checkpoint <id|'none'>\n    <actionId> [ <nodeStatus> ] <detail>\nyaml:\n<the document, verbatim>\nA workflow with no nodes prints '0 node(s):' and no node lines; one with no runs prints '0 run(s):'. A run's node lines are two-space indented under it and appear in the order the run reached them. Errors: InvalidActionInput (bad params), WorkflowNotFound.",
          [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1.")],
          [IdParam]),
      new("index", "List workflows, optionally filtered by the status of their newest run.",
          "Output contract: header '[workflow] <n> workflow(s)' then one line per workflow:\n#<id> [ <newest-run-status|none> ] <name> (<n> node(s), v<version>, <maxConcurrency> at a time)\nAn empty list prints only the header. A row that cannot be read is NOT fatal: it is skipped and reported on its own line '#<id> [ CorruptWorkflowRow ] <reason>' after the healthy workflows, so one bad row never blanks the catalog. status, when present, must be exactly Pending|Running|Paused|Completed|Failed|Cancelled and filters on each workflow's newest run. Errors: InvalidActionInput (bad params).",
          [new ActionParameter(StatusParam, ActionParameterTypes.StringType, "Optional. Exactly Pending|Running|Paused|Completed|Failed|Cancelled; omit for every workflow.")]),
      new("edit-document", "Replace a workflow's YAML document, validating it first.",
          "VALIDATION PRECEDES THE SAVE: a refused document leaves the stored version, name and description exactly as they were, so a bad edit costs nothing. A successful edit increments the definition's version, which is what makes a run started before the edit keep reporting the document it actually executed. Output contract: '[workflow] edited #<id> to v<version>'. Errors: InvalidActionInput (bad params), InvalidWorkflowYaml (the document was refused), WorkflowNotFound, VersionConflict (re-get with show, reconcile, retry).",
          [
            new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1."),
            new ActionParameter(YamlParam, ActionParameterTypes.StringType, "Required. The whole replacement document, non-empty."),
          ],
          [IdParam, YamlParam]),
      new("start", "Create a run of a workflow and hand it to the graph runner.",
          "STARTING IS WHAT MAKES A WORKFLOW EXECUTE: it creates a run at the definition's current version and hands it to the runner, which advances it node by node and launches a harness session for every session node. A STARTING RUN IS THE ONLY ONE: a workflow whose newest run is still Running is refused rather than run twice. Output contract: '[workflow] started run #<runId> of #<id> v<version>'. Errors: InvalidActionInput (bad params), WorkflowNotFound, InvalidTransition (the document declares no runnable node, the document is not runnable, or the workflow is already running - the message names which).",
          [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1.")],
          [IdParam]),
      new("pause", "Pause a running run at its next node boundary.",
          "The run finishes the node it is in and stops with its checkpoint intact, so resume continues from there rather than from the beginning. Output contract: '[workflow] run #<runId> is <status>'. Errors: InvalidActionInput (bad params), RunNotFound, InvalidTransition (only a Running run can pause).",
          [new ActionParameter(RunIdParam, ActionParameterTypes.IntegerType, "Required. Run id, >= 1.")],
          [RunIdParam]),
      new("resume-run", "Resume a paused run from its last checkpoint.",
          "RESUMING DOES NOT RE-RUN THE NODES THE CHECKPOINT COVERS: the run continues from the boundary it stopped at, so a paused run's completed work is not repeated. Output contract: '[workflow] run #<runId> is <status>'. Errors: InvalidActionInput (bad params), RunNotFound, InvalidTransition (only a Paused or Running run can resume, and a run with no checkpoint has nothing to resume from).",
          [new ActionParameter(RunIdParam, ActionParameterTypes.IntegerType, "Required. Run id, >= 1.")],
          [RunIdParam]),
      new("cancel-run", "Cancel a run and its in-flight sessions.",
          "CANCELLING IS TERMINAL: the run stops, its sessions are cancelled, and it cannot be resumed afterwards. Output contract: '[workflow] run #<runId> is <status>'. Errors: InvalidActionInput (bad params), RunNotFound, InvalidTransition (a terminal run cannot be cancelled).",
          [new ActionParameter(RunIdParam, ActionParameterTypes.IntegerType, "Required. Run id, >= 1.")],
          [RunIdParam]),
      new("run-status", "Render one run's nodes in order with their statuses.",
          "Output contract:\n[workflow run #<runId> of #<workflowId> | <status> | v<definitionVersion> | checkpoint <id|none>]\nstarted <timestamp|'not started'> ended <timestamp|'not ended'>\n<n> node(s) reached:\n  <actionId> [ <nodeStatus> ] <detail>\nA run that has reached no node prints '0 node(s) reached:' and no node lines. Node lines appear in the order the run reached them, which is the order a re-run node was last recorded at. Errors: InvalidActionInput (bad params), RunNotFound.",
          [new ActionParameter(RunIdParam, ActionParameterTypes.IntegerType, "Required. Run id, >= 1.")],
          [RunIdParam]),
      new("review", "Record a review of a workflow version: a verdict, four rubric scores, and cited findings.",
          "Records a review of the workflow's CURRENT version, and nothing else: the version is resolved by the harness, so a reviewer cannot record a verdict against content nobody reviewed. This judges the workflow before it runs - the stakeholder's gate on whether it is worth executing - and it starts no work. Output contract: '[workflow] recorded <verdict> review #<id> of #<workflowId> v<version>' followed by one line per finding, each carrying its citation. verdict must be exactly approve|deny|approve-with-conditions; scores are non-negative integers for requirementCoverage, testability, blastRadius and stepDesign; every finding needs both text and a citation, and a finding that cites nothing is refused with the refusal naming its index. Errors: InvalidActionInput (bad params), UnknownVerdict, UncitedFinding, InvalidRubricScore, WorkflowNotFound, ReviewUnsupported (this host cannot record a review).",
          [
            new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1."),
            new ActionParameter(VerdictParam, ActionParameterTypes.StringType, "Required. Exactly approve|deny|approve-with-conditions."),
            new ActionParameter(ScoresParam, "Object", "Required. { 'requirementCoverage', 'testability', 'blastRadius', 'stepDesign' } - non-negative integers."),
            new ActionParameter(FindingsParam, "Array", "Required. Findings: [{ 'text' (non-empty), 'citation' (non-empty: a requirement id or a node action id) }]. An empty array is legal for a clean approve."),
            new ActionParameter(NotesParam, ActionParameterTypes.StringType, "Optional. Free-text context from the reviewer."),
          ],
          [IdParam, VerdictParam, ScoresParam, FindingsParam]),
      new("remove", "Remove a workflow and every run recorded against it.",
          "A WORKFLOW WITH A RUNNING RUN IS REFUSED: deleting it would leave a run advancing a definition that no longer exists. Pause or cancel the run first. Output contract: '[workflow] deleted #<id>'. Errors: InvalidActionInput (bad params), WorkflowNotFound, InvalidTransition (a run is Running).",
          [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1.")],
          [IdParam]),
  ];

  public async Task<CapabilityInvocationResult> InvokeAsync(
      string actionName, string jsonArguments, CancellationToken ct = default)
  {
    try
    {
      return await DispatchAsync(actionName, jsonArguments, ct).ConfigureAwait(false);
    }
    catch (WorkflowInputException ex)
    {
      return Fail(InvalidActionInputCode, ex.Message);
    }
  }

  /// <summary>Routes one action to its handler, READS first and writes second.</summary>
  /// <param name="actionName">The action the caller named.</param>
  /// <param name="json">Its raw arguments.</param>
  /// <param name="ct">Cancellation.</param>
  private Task<CapabilityInvocationResult> DispatchAsync(string actionName, string json,
      CancellationToken ct) => actionName switch
      {
        "show" => ShowAsync(json, ct),
        "index" => IndexAsync(json, ct),
        "run-status" => StatusAsync(json, ct),
        "validate" => Task.FromResult(Validate(json)),
        _ => CommandAsync(actionName, json, ct),
      };

  /// <summary>The mutating actions, or the unknown-action refusal.
  ///     <para>TWO SWITCHES RATHER THAN ONE, because the read and write halves are different
  ///     kinds of act: a query returns what the record holds and changes nothing, while a command
  ///     changes it. Keeping them apart is also what keeps each dispatch small enough to read at a
  ///     glance.</para></summary>
  /// <param name="actionName">The action the caller named.</param>
  /// <param name="json">Its raw arguments.</param>
  /// <param name="ct">Cancellation.</param>
  private Task<CapabilityInvocationResult> CommandAsync(string actionName, string json,
      CancellationToken ct) => actionName switch
      {
        "create" => CreateAsync(json, ct),
        "edit-document" => EditAsync(json, ct),
        "start" => StartAsync(json, ct),
        "pause" => TransitionAsync(json, RunAction.Pause, ct),
        "resume-run" => TransitionAsync(json, RunAction.Resume, ct),
        "cancel-run" => TransitionAsync(json, RunAction.Cancel, ct),
        "review" => ReviewAsync(json, ct),
        "remove" => DeleteAsync(json, ct),
        _ => Task.FromResult(CapabilityInvocationResult.Fail(
            $"Error [UnknownAction]: Unknown action: {actionName}.")),
      };

  // ---- validation ----------------------------------------------------------

  /// <summary>Validates a document and renders the report. Nothing is saved.</summary>
  /// <param name="json">The raw arguments.</param>
  private CapabilityInvocationResult Validate(string json)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, YamlParam);
    string yaml = WorkflowActionArguments.RequireString(args, YamlParam);
    Result<WorkflowValidationReport> report = _validator.Validate(yaml);
    return report.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderReport(report.Value))
        : Gutter(report.Error);
  }

  /// <summary>The report as a caller reads it: one line when valid, a header and one line per
  ///     fault when not.
  ///     <para>AN INVALID DOCUMENT IS A SUCCESSFUL CALL. Validation always answers with a report;
  ///     making it an error would leave a caller unable to tell 'your document is wrong' from
  ///     'the tool broke'.</para></summary>
  /// <param name="report">The report to render.</param>
  private static string RenderReport(WorkflowValidationReport report)
  {
    if (report.IsValid)
    {
      return string.Create(CultureInfo.InvariantCulture, $"[workflow] valid: {report.NodeCount} node(s)");
    }

    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[workflow] invalid: {report.Errors.Count} error(s)");
    foreach (string line in report.Lines)
    {
      _ = sb.Append(CultureInfo.InvariantCulture, $"\n  - {line}");
    }

    return sb.ToString();
  }

  /// <summary>The refusal a document earns when it cannot be saved: the report's own lines, so
  ///     the message names the root kind, the action id, or the rule the document broke.</summary>
  /// <param name="report">The report that refused the document.</param>
  private static CapabilityInvocationResult RefuseDocument(WorkflowValidationReport report) =>
      Fail(InvalidWorkflowYamlCode, string.Join("; ", report.Lines));

  // ---- create and edit -----------------------------------------------------

  private async Task<CapabilityInvocationResult> CreateAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, CreateParameters);
    string name = WorkflowActionArguments.RequireString(args, NameParam);
    string yaml = WorkflowActionArguments.RequireString(args, YamlParam);
    string? description = WorkflowActionArguments.OptionalString(args, DescriptionParam);
    int? maxConcurrency = WorkflowActionArguments.OptionalInt(args, MaxConcurrencyParam);
    string? evidence = WorkflowActionArguments.OptionalString(args, EvidenceParam);
    Result<WorkflowValidationReport> report = _validator.Validate(yaml);
    if (!report.IsSuccess)
    {
      return Gutter(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return RefuseDocument(report.Value);
    }

    Result<WorkflowDefinition> created = await _store.CreateAsync(
        WorkflowDefinition.New(name, yaml, description, maxConcurrency, evidence, _clock()), ct)
        .ConfigureAwait(false);
    return created.IsSuccess
        ? CapabilityInvocationResult.Ok(
            string.Create(CultureInfo.InvariantCulture, $"[workflow] created #{created.Value.Id}"))
        : Gutter(created.Error);
  }

  private async Task<CapabilityInvocationResult> EditAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, IdParam, YamlParam);
    int id = WorkflowActionArguments.RequireId(args, IdParam);
    string yaml = WorkflowActionArguments.RequireString(args, YamlParam);
    Result<WorkflowDefinition> loaded = await _store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Gutter(loaded.Error);
    }

    Result<WorkflowValidationReport> report = _validator.Validate(yaml);
    if (!report.IsSuccess)
    {
      return Gutter(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return RefuseDocument(report.Value);
    }

    Result<WorkflowDefinition> saved = await _store.UpdateAsync(
        loaded.Value.WithYaml(yaml, _clock()), loaded.Value.Version, ct).ConfigureAwait(false);
    return saved.IsSuccess
        ? CapabilityInvocationResult.Ok(string.Create(CultureInfo.InvariantCulture,
            $"[workflow] edited #{saved.Value.Id} to v{saved.Value.Version}"))
        : Gutter(saved.Error);
  }

  // ---- start, pause, resume, cancel ----------------------------------------

  /// <summary>Creates a run at the definition's current version and hands it to the runner.
  ///     <para>A DOCUMENT WITH NOTHING TO RUN IS REFUSED BEFORE A RUN EXISTS, so a start that
  ///     cannot do anything leaves no row behind. The refusal is an InvalidTransition because the
  ///     workflow is in a state that cannot be started, not because the caller's arguments were
  ///     wrong.</para>
  ///     <para>THE RUN IS CREATED BEFORE IT IS STARTED, because the runner addresses a run by
  ///     id. A start the runner refuses leaves the run Pending, which is inert and visible.
  ///     </para></summary>
  private async Task<CapabilityInvocationResult> StartAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, IdParam);
    int id = WorkflowActionArguments.RequireId(args, IdParam);
    Result<WorkflowDefinition> loaded = await _store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Gutter(loaded.Error);
    }

    WorkflowDefinition definition = loaded.Value;
    Result<WorkflowValidationReport> report = _validator.Validate(definition.Yaml);
    if (!report.IsSuccess)
    {
      return Gutter(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return Fail(InvalidTransitionCode,
          $"workflow #{id} cannot start: " + string.Join("; ", report.Value.Lines));
    }

    if (!report.Value.Shape.HasRunnableNode)
    {
      return Fail(InvalidTransitionCode,
          $"workflow #{id} cannot start: the document declares no runnable node, so a run would do nothing. Every action needs an id and a kind, and the document declares none.");
    }

    Result<IReadOnlyList<WorkflowRun>> runs = await _store.ListRunsAsync(id, ct).ConfigureAwait(false);
    if (!runs.IsSuccess)
    {
      return Gutter(runs.Error);
    }

    if (runs.Value.FirstOrDefault(run => run.Status == WorkflowRunStatus.Running) is { } running)
    {
      return Fail(InvalidTransitionCode,
          $"workflow #{id} is already running as run #{running.Id}; pause or cancel it before starting another. Running it twice would execute one document as two runs.");
    }

    Result<WorkflowRun> created = await _store.CreateRunAsync(
        WorkflowRun.New(id, definition.Version, _sessionId()), ct).ConfigureAwait(false);
    if (!created.IsSuccess)
    {
      return Gutter(created.Error);
    }

    Result<bool> started = await _runner.StartAsync(created.Value.Id, ct).ConfigureAwait(false);
    return started.IsSuccess
        ? CapabilityInvocationResult.Ok(string.Create(CultureInfo.InvariantCulture,
            $"[workflow] started run #{created.Value.Id} of #{id} v{definition.Version}"))
        : Gutter(started.Error);
  }

  /// <summary>Which run command a call is asking for.</summary>
  private enum RunAction
  {
    Pause,
    Resume,
    Cancel,
  }

  /// <summary>Pauses, resumes or cancels a run and reports the status it ended at.
  ///     <para>THE STATUS IS READ BACK RATHER THAN ASSUMED. A pause lands at the next node
  ///     boundary, so the status the run holds when the command returns is the runner's answer,
  ///     not the caller's request - and that is what the caller needs to know.</para></summary>
  private async Task<CapabilityInvocationResult> TransitionAsync(string json, RunAction action,
      CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, RunIdParam);
    int runId = WorkflowActionArguments.RequireId(args, RunIdParam);
    Result<bool> moved = action switch
    {
      RunAction.Pause => await _runner.PauseAsync(runId, ct).ConfigureAwait(false),
      RunAction.Resume => await _runner.ResumeAsync(runId, ct).ConfigureAwait(false),
      RunAction.Cancel => await _runner.CancelAsync(runId, ct).ConfigureAwait(false),
      _ => throw new ArgumentOutOfRangeException(nameof(action), action, "not a run action."),
    };
    if (!moved.IsSuccess)
    {
      return Gutter(moved.Error);
    }

    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    return loaded.IsSuccess
        ? CapabilityInvocationResult.Ok(string.Create(CultureInfo.InvariantCulture,
            $"[workflow] run #{runId} is {loaded.Value.Status}"))
        : Gutter(loaded.Error);
  }

  // ---- show, index, status -------------------------------------------------

  private async Task<CapabilityInvocationResult> ShowAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, IdParam);
    int id = WorkflowActionArguments.RequireId(args, IdParam);
    Result<WorkflowDefinition> loaded = await _store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Gutter(loaded.Error);
    }

    Result<IReadOnlyList<WorkflowRun>> runs = await _store.ListRunsAsync(id, ct).ConfigureAwait(false);
    return runs.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderWorkflow(loaded.Value, ShapeOf(loaded.Value), runs.Value))
        : Gutter(runs.Error);
  }

  private async Task<CapabilityInvocationResult> IndexAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, StatusParam);
    WorkflowRunStatus? filter = OptionalRunStatus(args);
    Result<WorkflowCatalog> listed = await _store.ListAsync(filter, ct).ConfigureAwait(false);
    if (!listed.IsSuccess)
    {
      return Gutter(listed.Error);
    }

    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[workflow] {listed.Value.Workflows.Count} workflow(s)");
    foreach (WorkflowDefinition workflow in listed.Value.Workflows)
    {
      Result<IReadOnlyList<WorkflowRun>> runs = await _store.ListRunsAsync(workflow.Id, ct)
          .ConfigureAwait(false);
      string newest = runs.IsSuccess && runs.Value.Count > 0
          ? runs.Value[0].Status.ToString()
          : "none";
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"\n#{workflow.Id} [ {newest} ] {workflow.Name} ({NodeCountOf(workflow)} node(s), v{workflow.Version}, {workflow.MaxConcurrency} at a time)");
    }

    foreach (CorruptWorkflowRow row in listed.Value.Corrupt)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"\n#{row.WorkflowId} [ CorruptWorkflowRow ] {row.Reason}");
    }

    return CapabilityInvocationResult.Ok(sb.ToString());
  }

  private async Task<CapabilityInvocationResult> StatusAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, RunIdParam);
    int runId = WorkflowActionArguments.RequireId(args, RunIdParam);
    Result<WorkflowRun> loaded = await _store.GetRunAsync(runId, ct).ConfigureAwait(false);
    return loaded.IsSuccess ? CapabilityInvocationResult.Ok(RenderRun(loaded.Value)) : Gutter(loaded.Error);
  }

  // ---- review and delete ---------------------------------------------------

  private async Task<CapabilityInvocationResult> ReviewAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, IdParam, VerdictParam,
        ScoresParam, FindingsParam, NotesParam);
    int id = WorkflowActionArguments.RequireId(args, IdParam);
    Result<WorkflowReviewVerdict> verdict = WorkflowActionArguments.Verdict(args, VerdictParam);
    if (!verdict.IsSuccess)
    {
      return Gutter(verdict.Error);
    }

    Result<WorkflowReviewScores> scores = WorkflowActionArguments.Scores(args);
    if (!scores.IsSuccess)
    {
      return Gutter(scores.Error);
    }

    Result<IReadOnlyList<WorkflowReviewFinding>> findings = WorkflowActionArguments.Findings(args);
    if (!findings.IsSuccess)
    {
      return Gutter(findings.Error);
    }

    string? notes = WorkflowActionArguments.OptionalString(args, NotesParam);
    if (_reviewStore is null)
    {
      return Fail(ReviewUnsupportedCode,
          "this host cannot record a workflow review; the verdict was NOT saved.");
    }

    Result<WorkflowDefinition> loaded = await _store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Gutter(loaded.Error);
    }

    WorkflowReview draft = WorkflowReview.New(new WorkflowReview(0, id, loaded.Value.Version,
        verdict.Value, _sessionId(), null, scores.Value, findings.Value, notes, _clock()));
    Result<WorkflowReview> validated = draft.Validate();
    if (!validated.IsSuccess)
    {
      return Gutter(validated.Error);
    }

    Result<WorkflowReview> recorded = await _reviewStore.CreateAsync(validated.Value, ct)
        .ConfigureAwait(false);
    return recorded.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderReview(recorded.Value))
        : Gutter(recorded.Error);
  }

  private async Task<CapabilityInvocationResult> DeleteAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, IdParam);
    int id = WorkflowActionArguments.RequireId(args, IdParam);
    Result<WorkflowDefinition> loaded = await _store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Gutter(loaded.Error);
    }

    Result<IReadOnlyList<WorkflowRun>> runs = await _store.ListRunsAsync(id, ct).ConfigureAwait(false);
    if (!runs.IsSuccess)
    {
      return Gutter(runs.Error);
    }

    if (runs.Value.FirstOrDefault(run => run.Status == WorkflowRunStatus.Running) is { } running)
    {
      return Fail(InvalidTransitionCode,
          $"workflow #{id} has run #{running.Id} Running; pause or cancel it before deleting the workflow, or the run would advance a document that no longer exists.");
    }

    Result<bool> deleted = await _store.DeleteAsync(id, ct).ConfigureAwait(false);
    return deleted.IsSuccess
        ? CapabilityInvocationResult.Ok(
            string.Create(CultureInfo.InvariantCulture, $"[workflow] deleted #{id}"))
        : Gutter(deleted.Error);
  }

  // ---- rendering -----------------------------------------------------------

  private static string RenderWorkflow(WorkflowDefinition workflow, WorkflowShape shape,
      IReadOnlyList<WorkflowRun> runs)
  {
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[workflow #{workflow.Id} v{workflow.Version} | {workflow.MaxConcurrency} session(s) at a time | updated {workflow.UpdatedAt:u}] {workflow.Name}\n");
    _ = sb.Append(workflow.Description ?? "no description").Append('\n');
    _ = sb.Append(CultureInfo.InvariantCulture, $"{shape.Nodes.Count} node(s):\n");
    foreach (WorkflowNode node in shape.Nodes)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"  {node.Position}. [ {node.Kind} ] {node.ActionId}\n");
    }

    _ = sb.Append(CultureInfo.InvariantCulture, $"{runs.Count} run(s):\n");
    foreach (WorkflowRun run in runs)
    {
      AppendRun(sb, run);
    }

    _ = sb.Append("yaml:\n").Append(workflow.Yaml);
    return sb.ToString();
  }

  private static void AppendRun(StringBuilder sb, WorkflowRun run)
  {
    string started = Moment(run.StartedAt, NotStarted);
    string ended = Moment(run.EndedAt, NotEnded);
    string checkpoint = run.CheckpointId ?? NoCheckpoint;
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"  run #{run.Id} [ {run.Status} ] v{run.DefinitionVersion} started {started} ended {ended} checkpoint {checkpoint}\n");
    foreach (WorkflowNodeState node in run.Nodes)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"    {node.ActionId} [ {node.Status} ]{DetailSuffix(node.Detail)}\n");
    }
  }

  private static string RenderRun(WorkflowRun run)
  {
    StringBuilder sb = new();
    string started = Moment(run.StartedAt, NotStarted);
    string ended = Moment(run.EndedAt, NotEnded);
    string checkpoint = run.CheckpointId ?? NoCheckpoint;
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[workflow run #{run.Id} of #{run.WorkflowId} | {run.Status} | v{run.DefinitionVersion} | checkpoint {checkpoint}]\n");
    _ = sb.Append(CultureInfo.InvariantCulture, $"started {started} ended {ended}\n");
    _ = sb.Append(CultureInfo.InvariantCulture, $"{run.Nodes.Count} node(s) reached:\n");
    foreach (WorkflowNodeState node in run.Nodes)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"  {node.ActionId} [ {node.Status} ]{DetailSuffix(node.Detail)}\n");
    }

    return sb.ToString();
  }

  private static string RenderReview(WorkflowReview review)
  {
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[workflow] recorded {WorkflowReviewVerdictCodec.Encode(review.Verdict)} review #{review.Id} of #{review.WorkflowId} v{review.WorkflowVersion}");
    foreach (WorkflowReviewFinding finding in review.Findings)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"\n  - {finding.Text} [cites: {finding.Citation}]");
    }

    return sb.ToString();
  }

  /// <summary>The document's shape, read through the validator so the render and the start agree
  ///     about what a document declares.</summary>
  /// <param name="workflow">The definition to read.</param>
  private WorkflowShape ShapeOf(WorkflowDefinition workflow)
  {
    Result<WorkflowValidationReport> report = _validator.Validate(workflow.Yaml);
    return report.IsSuccess ? report.Value.Shape : WorkflowShape.Empty;
  }

  private int NodeCountOf(WorkflowDefinition workflow) => ShapeOf(workflow).Nodes.Count;

  private static string Moment(DateTimeOffset? moment, string absent) =>
      moment is { } at ? at.ToString("u", CultureInfo.InvariantCulture) : absent;

  private static string DetailSuffix(string? detail) =>
      string.IsNullOrWhiteSpace(detail) ? string.Empty : " " + detail;

  // ---- refusals ------------------------------------------------------------

  private static CapabilityInvocationResult Gutter(DomainError error) =>
      CapabilityInvocationResult.Fail($"Error [{error.Code}]: {error.Message}");

  private static CapabilityInvocationResult Fail(string code, string message) =>
      CapabilityInvocationResult.Fail($"Error [{code}]: {message}");

  /// <summary>The optional run-status filter, refused by name when the token is not one of the
  ///     six.</summary>
  /// <param name="args">The parsed arguments.</param>
  private static WorkflowRunStatus? OptionalRunStatus(Dictionary<string, JsonElement> args)
  {
    string? token = WorkflowActionArguments.OptionalString(args, StatusParam);
    if (token is null)
    {
      return null;
    }

    foreach (WorkflowRunStatus status in WorkflowRunStatuses.All)
    {
      if (string.Equals(status.ToString(), token, StringComparison.Ordinal))
      {
        return status;
      }
    }

    throw new WorkflowInputException($"'status' must be exactly "
        + string.Join("|", Enum.GetNames<WorkflowRunStatus>()) + ".");
  }
}
