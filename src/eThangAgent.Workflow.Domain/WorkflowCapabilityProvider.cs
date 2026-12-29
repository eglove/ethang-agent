using System.Globalization;
using System.Text;
using System.Text.Json;
using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>The model-facing capability door over workflows: thirteen actions with strict JSON
///     argument parsing, validation before every save, and verbatim output contracts.
///     <para>A WORKFLOW IS A C# SCRIPT. <c>create</c> and <c>edit-script</c> take source text,
///     <c>validate</c> compiles it, and a run's record is its journal - the ordered list of
///     calls it settled - rather than a list of declared nodes.</para>
///     <para>VALIDATION PRECEDES PERSISTENCE, ALWAYS. A create or an edit that saved first and
///     validated afterwards would leave a row behind for a script that does not compile, and the
///     row would then be the thing every later reader has to defend against. The refusal happens
///     before the write, so a refused call changes nothing.</para>
///     <para>PARSE FAILURES RENDER 'Error [InvalidActionInput]'; an unknown action renders
///     'Error [UnknownAction]'; every other refusal renders its own code verbatim so a caller can
///     branch on the name rather than on the sentence.</para></summary>
/// <param name="store">The definitions, runs and journals.</param>
/// <param name="validator">The script validator, consulted before every save and before every
///     start.</param>
/// <param name="runner">The runner that starts, pauses, resumes and cancels a run.</param>
/// <param name="reviewStore">The review record, or null on a host that cannot record one.</param>
/// <param name="sessionId">The session authoring the call, or null when the host has none.
///     </param>
/// <param name="clock">The clock.</param>
/// <param name="scripts">The workspace's scripts: what the configured directories hold, and
///     where a script path is trusted from. A host that wires none can still create and start
///     inline scripts; it lists no files and trusts no path.</param>
/// <param name="liveness">Whether a run is actually advancing, or null when this host drives
///     nothing. A run left Running by a process that is gone must not block a start or a
///     delete, and a status column cannot tell that row from a live one.</param>
// Named decision (S107): the provider's seams are positional and each is independently
// optional, so grouping them into a record would only move the same list one type away.
#pragma warning disable S107 // Constructor has too many parameters
public sealed class WorkflowCapabilityProvider(
    IWorkflowStore store,
    IWorkflowScriptValidator validator,
    IWorkflowGraphRunner runner,
    IWorkflowReviewStore? reviewStore = null,
    Func<string?>? sessionId = null,
    Func<DateTimeOffset>? clock = null,
    WorkflowScriptLocator? scripts = null,
    IWorkflowRunLiveness? liveness = null)
    : ICapabilityProvider
#pragma warning restore S107
{
  /// <summary>The provider's id: the prefix every action is addressed by.</summary>
  public const string ProviderId = "workflow";

  private const string IdParam = "id";
  private const string RunIdParam = "runId";
  private const string NameParam = "name";
  private const string ScriptParam = "script";
  private const string PathParam = "path";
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
  private const string InvalidWorkflowScriptCode = "InvalidWorkflowScript";
  private const string InvalidWorkflowScriptPathCode = "InvalidWorkflowScriptPath";
  private const string ReviewUnsupportedCode = "ReviewUnsupported";
  private const string NotStarted = "not started";
  private const string NotEnded = "not ended";
  private const string NoExitValue = "none";
  private const string Unfingerprinted = "unfingerprinted";

  private static readonly string[] CreateParameters =
      [NameParam, ScriptParam, PathParam, DescriptionParam, MaxConcurrencyParam, EvidenceParam];

  private readonly IWorkflowStore _store = store ?? throw new ArgumentNullException(nameof(store));
  private readonly IWorkflowScriptValidator _validator =
      validator ?? throw new ArgumentNullException(nameof(validator));
  private readonly IWorkflowGraphRunner _runner = runner ?? throw new ArgumentNullException(nameof(runner));
  private readonly IWorkflowReviewStore? _reviewStore = reviewStore;
  private readonly Func<string?> _sessionId = sessionId ?? (() => null);
  private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
  private readonly WorkflowScriptLocator _scripts = scripts ?? new WorkflowScriptLocator(null, null);
  private readonly IWorkflowRunLiveness? _liveness = liveness;

  public string Id => ProviderId;

  public IReadOnlyList<ActionDescriptor> Actions { get; } =
  [
      new("create", "Create a workflow from a C# script, compiling it first.",
          "VALIDATION PRECEDES THE SAVE: a script that does not compile is refused and NO ROW IS CREATED, so the catalog never holds a definition that cannot run. The script is C# executed by the harness's own exec engine: it sees Workspace, Tools, Shell, Output, State and Workflow, and every Workflow.Step, Workflow.Agent and Workflow.Parallel call is a checkpoint a resume replays. Output contract: '[workflow] created #<id>' and nothing else - show renders the definition, its journal and its runs. Errors: InvalidActionInput (bad params), InvalidWorkflowScript (the script did not compile; the message names line and column).",
          [
            new ActionParameter(NameParam, ActionParameterTypes.StringType, "Required. Non-empty catalog name."),
            new ActionParameter(ScriptParam, ActionParameterTypes.StringType, "Required. The whole C# script, non-empty."),
            new ActionParameter(DescriptionParam, ActionParameterTypes.StringType, "Optional. Prose for the catalog."),
            new ActionParameter(MaxConcurrencyParam, ActionParameterTypes.IntegerType, "Optional. The ceiling on how many sessions this workflow may run at once; at least 1. Omit to declare no ceiling, which leaves each fan-out's own maxConcurrency as the only limit in force."),
            new ActionParameter(EvidenceParam, ActionParameterTypes.StringType, "Optional. JSON declaring the evidence a session step must produce before it counts as done."),
          ],
          [NameParam, ScriptParam],
          Keywords: ["new workflow", "define workflow", "workflow script", "save workflow"]),
      new("validate", "Compile a C# script and report what is wrong with it, saving nothing.",
          "VALIDATE WITHOUT SAVING is the call to make while a script is still being written: nothing is stored, no row is touched, and the answer is the same report create and edit-script apply. Output contract: '[workflow] valid: compiles' when the script compiles; otherwise '[workflow] invalid: <n> error(s)' followed by one line per fault, two-space indented, each naming its line and column. Errors: InvalidActionInput (bad params). A script that does not compile is NOT an error: it is a successful call carrying the report.",
          [new ActionParameter(ScriptParam, ActionParameterTypes.StringType, "Required. The whole C# script to compile.")],
          [ScriptParam],
          Keywords: ["check workflow script", "compile workflow", "lint script"]),
      new("show", "Display one workflow: its definition, its runs, and each run's journal.",
          "Output contract:\n[workflow #<id> v<version> | <maxConcurrency> session(s) at a time | updated <timestamp>] <name>\n<description, or 'no description'>\n<r> run(s):\n  run #<runId> [ <status> ] v<definitionVersion> started <timestamp|'not started'> ended <timestamp|'not ended'> script <fingerprint|'unfingerprinted'> exit <value|'none'>\n    <stepId> [ <stepKind>/<stepStatus> ] <detail>\nscript:\n<the script, verbatim>\nA workflow with no runs prints '0 run(s):'. A run's step lines are four-space indented under it and appear in the order the script reached them. Errors: InvalidActionInput (bad params), WorkflowNotFound.",
          [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1.")],
          [IdParam],
          Keywords: ["inspect workflow", "workflow details", "journal", "workflow definition"]),
      new("scripts", "List the workflow scripts the configured directories hold.",
          "A WORKFLOW DIRECTORY IS A CONFIGURED PLACE, and this lists what it holds: one line per script, marked by origin, with what it calls itself, whether it compiles, and what its last run did. A script that does not compile is LISTED with its first error rather than omitted, because the file that cannot run is the one its author needs to find. A name two directories both hold appears once - the workspace entry shadows the global one - and the shadowed copy is named as a collision. Output contract:\n[workflow] <n> script(s)\n<name> [ <origin> | <runState> ] <path>\n  <description>\n  <first compiler error, when it does not compile>\n<diagnostic lines>\nAn empty list prints only the header. Errors: InvalidActionInput (bad params).",
          [],
          Keywords: ["workflow scripts", "workflow script files", "list workflow scripts"]),
      new("index", "List workflows, optionally filtered by the status of their newest run.",
          "Output contract: header '[workflow] <n> workflow(s)' then one line per workflow:\n#<id> [ <newest-run-status|none> ] <name> (v<version>, <maxConcurrency> at a time)\nAn empty list prints only the header. A row that cannot be read is NOT fatal: it is skipped and reported on its own line '#<id> [ CorruptWorkflowRow ] <reason>' after the healthy workflows, so one bad row never blanks the catalog. status, when present, must be exactly Pending|Running|Paused|Completed|Failed|Cancelled and filters on each workflow's newest run. Errors: InvalidActionInput (bad params).",
          [new ActionParameter(StatusParam, ActionParameterTypes.StringType, "Optional. Exactly Pending|Running|Paused|Completed|Failed|Cancelled; omit for every workflow.")],
          Keywords: ["list workflows", "workflow catalog", "enumerate workflows"]),
      new("edit-script", "Replace a workflow's C# script, compiling it first.",
          "VALIDATION PRECEDES THE SAVE: a script that does not compile leaves the stored version, name and description exactly as they were, so a bad edit costs nothing. A successful edit increments the definition's version, which is what makes a run started before the edit keep reporting the script it actually executed. Output contract: '[workflow] edited #<id> to v<version>'. Errors: InvalidActionInput (bad params), InvalidWorkflowScript (the script did not compile), WorkflowNotFound, VersionConflict (re-get with show, reconcile, retry).",
          [
            new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1."),
            new ActionParameter(ScriptParam, ActionParameterTypes.StringType, "Required. The whole replacement C# script, non-empty."),
          ],
          [IdParam, ScriptParam],
          Keywords: ["change workflow script", "update workflow", "workflow edit"]),
      new("start", "Create a run of a workflow and hand it to the runner.",
          "STARTING IS WHAT MAKES A WORKFLOW EXECUTE: it creates a run at the definition's current version and hands it to the runner, which compiles the script and executes it. Every Workflow.Agent call in the script launches a harness session. A RUN SOMETHING IS DRIVING IS THE ONLY ONE: a workflow already advancing is refused rather than run twice, while a run left Running by a process that is gone is settled Failed and the new run proceeds. Output contract: '[workflow] started run #<runId> of #<id> v<version>'. Errors: InvalidActionInput (bad params), WorkflowNotFound, InvalidTransition (the script does not compile, or the workflow is already running - the message names which).",
          [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1.")],
          [IdParam],
          Keywords: ["run workflow", "execute workflow", "launch workflow", "start run"]),
      new("pause", "Pause a running run at its next step boundary.",
          "The run finishes the step it is in and stops with its journal intact, so resume continues from there rather than from the beginning. Output contract: '[workflow] run #<runId> is <status>'. Errors: InvalidActionInput (bad params), RunNotFound, InvalidTransition (only a Running run can pause).",
          [new ActionParameter(RunIdParam, ActionParameterTypes.IntegerType, "Required. Run id, >= 1.")],
          [RunIdParam],
          Keywords: ["pause workflow run", "hold run"]),
      new("resume-run", "Resume a run by replaying its script against its journal.",
          "NOTHING RESUMES ON ITS OWN. Opening a workspace performs no run and continues none, so a run a closed app left behind is advanced only by this call. ANY RUN THAT IS NOT BEING DRIVEN RESUMES, whatever status it holds: a paused run, a failed run whose cause was repaired, a run a closed app left Running, and a run that completed and whose script has since grown a further step. RESUMING DOES NOT RE-RUN THE STEPS THE JOURNAL COVERS: the script re-executes from the top and every call already recorded as succeeded answers from its row without running its body, while a call recorded as failed runs again and a call the journal has never seen runs for the first time. Output contract: '[workflow] run #<runId> is <status>'. Errors: InvalidActionInput (bad params), RunNotFound, InvalidTransition (a run something is already advancing, or a script that does not compile).",
          [new ActionParameter(RunIdParam, ActionParameterTypes.IntegerType, "Required. Run id, >= 1.")],
          [RunIdParam],
          Keywords: ["resume workflow", "continue run", "unpause"]),
      new("cancel-run", "Cancel a run and its in-flight sessions.",
          "CANCELLING STOPS THE RUN: its sessions are cancelled and it settles Cancelled. It is not locked afterwards - resume-run continues it from the journal it recorded - so a cancel is a stop, not a deletion. Output contract: '[workflow] run #<runId> is <status>'. Errors: InvalidActionInput (bad params), RunNotFound, InvalidTransition (a run that has already ended cannot be cancelled).",
          [new ActionParameter(RunIdParam, ActionParameterTypes.IntegerType, "Required. Run id, >= 1.")],
          [RunIdParam],
          Keywords: ["stop workflow run", "abort run", "cancel workflow"]),
      new("run-status", "Render one run's journal in the order the script reached its steps.",
          "Output contract:\n[workflow run #<runId> of #<workflowId> | <status> | v<definitionVersion> | script <fingerprint|'unfingerprinted'>]\nstarted <timestamp|'not started'> ended <timestamp|'not ended'>\nexit <the script's output|'none'>\n<n> step(s) recorded:\n  <stepId> [ <stepKind>/<stepStatus> ] <detail>\nA run that has recorded no step prints '0 step(s) recorded:' and no step lines. Step lines appear in the order the script reached them, which is the order a re-run step keeps. Errors: InvalidActionInput (bad params), RunNotFound.",
          [new ActionParameter(RunIdParam, ActionParameterTypes.IntegerType, "Required. Run id, >= 1.")],
          [RunIdParam],
          Keywords: ["workflow run status", "check run", "run progress"]),
      new("review", "Record a review of a workflow version: a verdict, four rubric scores, and cited findings.",
          "Records a review of the workflow's CURRENT version, and nothing else: the version is resolved by the harness, so a reviewer cannot record a verdict against content nobody reviewed. This judges the workflow before it runs - the stakeholder's gate on whether it is worth executing - and it starts no work. Output contract: '[workflow] recorded <verdict> review #<id> of #<workflowId> v<version>' followed by one line per finding, each carrying its citation. verdict must be exactly approve|deny|approve-with-conditions; scores are non-negative integers for requirementCoverage, testability, blastRadius and stepDesign; every finding needs both text and a citation, and a finding that cites nothing is refused with the refusal naming its index. Errors: InvalidActionInput (bad params), UnknownVerdict, UncitedFinding, InvalidRubricScore, WorkflowNotFound, ReviewUnsupported (this host cannot record a review).",
          [
            new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1."),
            new ActionParameter(VerdictParam, ActionParameterTypes.StringType, "Required. Exactly approve|deny|approve-with-conditions."),
            new ActionParameter(ScoresParam, "Object", "Required. { 'requirementCoverage', 'testability', 'blastRadius', 'stepDesign' } - non-negative integers."),
            new ActionParameter(FindingsParam, "Array", "Required. Findings: [{ 'text' (non-empty), 'citation' (non-empty: a requirement id or a step id) }]. An empty array is legal for a clean approve."),
            new ActionParameter(NotesParam, ActionParameterTypes.StringType, "Optional. Free-text context from the reviewer."),
          ],
          [IdParam, VerdictParam, ScoresParam, FindingsParam],
          Keywords: ["workflow review", "quality score", "verdict"]),
      new("remove", "Remove a workflow and every run recorded against it.",
          "A WORKFLOW WITH A RUN SOMETHING IS DRIVING IS REFUSED: deleting it would leave a run advancing a script that no longer exists. Pause or cancel the run first; a run left Running by a process that is gone does not block the delete. Output contract: '[workflow] deleted #<id>'. Errors: InvalidActionInput (bad params), WorkflowNotFound, InvalidTransition (a run is Running).",
          [new ActionParameter(IdParam, ActionParameterTypes.IntegerType, "Required. Workflow id, >= 1.")],
          [IdParam],
          Keywords: ["delete workflow", "drop workflow", "uninstall workflow"]),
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
        "scripts" => ScriptsAsync(ct),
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
        "edit-script" => EditAsync(json, ct),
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

  /// <summary>Compiles a script and renders the report. Nothing is saved.</summary>
  /// <param name="json">The raw arguments.</param>
  private CapabilityInvocationResult Validate(string json)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, ScriptParam);
    string script = WorkflowActionArguments.RequireString(args, ScriptParam);
    Result<WorkflowScriptReport> report = _validator.Validate(script);
    return report.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderReport(report.Value))
        : Gutter(report.Error);
  }

  /// <summary>The report as a caller reads it: one line when valid, a header and one line per
  ///     fault when not.
  ///     <para>A SCRIPT THAT DOES NOT COMPILE IS A SUCCESSFUL CALL. Validation always answers with
  ///     a report; making it an error would leave a caller unable to tell 'your script is wrong'
  ///     from 'the tool broke'.</para></summary>
  /// <param name="report">The report to render.</param>
  private static string RenderReport(WorkflowScriptReport report)
  {
    if (report.IsValid)
    {
      return "[workflow] valid: compiles";
    }

    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[workflow] invalid: {report.Errors.Count} error(s)");
    foreach (string line in report.Lines())
    {
      _ = sb.Append(CultureInfo.InvariantCulture, $"\n  - {line}");
    }

    return sb.ToString();
  }

  /// <summary>The refusal a script earns when it cannot be saved: the report's own lines, so the
  ///     message names the line and column of every fault.</summary>
  /// <param name="report">The report that refused the script.</param>
  private static CapabilityInvocationResult RefuseScript(WorkflowScriptReport report) =>
      Fail(InvalidWorkflowScriptCode, string.Join("; ", report.Lines()));

  // ---- create and edit -----------------------------------------------------

  /// <summary>Creates a definition from a script path or from inline source.
  ///     <para>A PATH IS THE FILE'S OWN DEFINITION. A definition created from a path records the
  ///     path, and every later start re-reads the file - so editing the file is editing the
  ///     workflow, and no second copy of the text can drift from it.</para>
  ///     <para>INLINE SOURCE IS ITS OWN COPY. A definition created from text has no file, so its
  ///     stored text is what runs; it is the form a caller uses when there is nothing on disk to
  ///     point at.</para>
  ///     <para>EXACTLY ONE OF THE TWO IS REQUIRED, and sending both is refused rather than
  ///     silently preferring one: a caller that sent both meant something by one of them, and
  ///     guessing which is how a definition ends up describing a file it does not run.</para>
  ///     </summary>
  /// <param name="json">The raw arguments.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<CapabilityInvocationResult> CreateAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, CreateParameters);
    string? path = WorkflowActionArguments.OptionalString(args, PathParam);
    string? inline = WorkflowActionArguments.OptionalString(args, ScriptParam);
    if ((path is null) == (inline is null))
    {
      throw new WorkflowInputException(
          "exactly one of 'path' or 'script' is required: 'path' names a script file, 'script'\n"
          + "carries the source.");
    }

    Result<WorkflowDefinition> draft = path is { } scriptPath
        ? DraftFromFile(scriptPath, args)
        : Result.Success(WorkflowDefinition.New(
            WorkflowActionArguments.RequireString(args, NameParam), inline,
            WorkflowActionArguments.OptionalString(args, DescriptionParam),
            WorkflowActionArguments.OptionalInt(args, MaxConcurrencyParam),
            WorkflowActionArguments.OptionalString(args, EvidenceParam), _clock(),
            WorkflowDefinition.NoConcurrencyLimit));
    if (!draft.IsSuccess)
    {
      return Gutter(draft.Error);
    }

    Result<WorkflowScriptReport> report = _validator.Validate(draft.Value.Script);
    if (!report.IsSuccess)
    {
      return Gutter(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return RefuseScript(report.Value);
    }

    Result<WorkflowDefinition> created = await _store.CreateAsync(draft.Value, ct)
        .ConfigureAwait(false);
    return created.IsSuccess
        ? CapabilityInvocationResult.Ok(
            string.Create(CultureInfo.InvariantCulture, $"[workflow] created #{created.Value.Id}"))
        : Gutter(created.Error);
  }

  /// <summary>The draft a script file produces: its text, the header it declares, and the path it
  ///     came from.
  ///     <para>AN EXPLICIT NAME OR DESCRIPTION WINS OVER THE HEADER, because a caller that sent
  ///     one is overriding what the file says - and a caller that sent neither gets the file's own
  ///     words rather than a name derived from its file name.</para></summary>
  /// <param name="path">The script file.</param>
  /// <param name="args">The parsed arguments.</param>
  private Result<WorkflowDefinition> DraftFromFile(string path, Dictionary<string, JsonElement> args)
  {
    if (_scripts.Refusal(path) is { } refused)
    {
      return Result.Failure<WorkflowDefinition>(refused);
    }

    Result<string> read = Read(path);
    if (!read.IsSuccess)
    {
      return Result.Failure<WorkflowDefinition>(read.Error);
    }

    WorkflowScriptHeader header = WorkflowScriptHeader.Read(read.Value,
        Path.GetFileNameWithoutExtension(path));
    // A FILE'S DEFINITION CARRIES NO CEILING UNLESS ONE IS STATED. The script is the author's
    // own statement of what it wants, and a harness default of one would serialize every fan-out
    // the file writes - which is exactly the silent queue this route used to produce.
    return Result.Success(WorkflowDefinition.New(
        WorkflowActionArguments.OptionalString(args, NameParam) ?? header.Name, read.Value,
        WorkflowActionArguments.OptionalString(args, DescriptionParam) ?? header.Description,
        WorkflowActionArguments.OptionalInt(args, MaxConcurrencyParam),
        WorkflowActionArguments.OptionalString(args, EvidenceParam), _clock(),
        WorkflowDefinition.NoConcurrencyLimit)
        .WithScriptPath(path, _clock()));
  }

  /// <summary>The script file's text, or the named refusal for one that cannot be read.
  ///     </summary>
  /// <param name="path">The file to read.</param>
  private static Result<string> Read(string path)
  {
    try
    {
      return Result.Success(File.ReadAllText(Path.GetFullPath(path)));
    }
    catch (IOException ex)
    {
      return Result.Failure<string>(new DomainError(InvalidWorkflowScriptPathCode,
          $"the workflow script '{path}' could not be read: {ex.Message}"));
    }
    catch (UnauthorizedAccessException ex)
    {
      return Result.Failure<string>(new DomainError(InvalidWorkflowScriptPathCode,
          $"the workflow script '{path}' could not be read: {ex.Message}"));
    }
  }

  private async Task<CapabilityInvocationResult> EditAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, IdParam, ScriptParam);
    int id = WorkflowActionArguments.RequireId(args, IdParam);
    string script = WorkflowActionArguments.RequireString(args, ScriptParam);
    Result<WorkflowDefinition> loaded = await _store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Gutter(loaded.Error);
    }

    Result<WorkflowScriptReport> report = _validator.Validate(script);
    if (!report.IsSuccess)
    {
      return Gutter(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return RefuseScript(report.Value);
    }

    Result<WorkflowDefinition> saved = await _store.UpdateAsync(
        loaded.Value.WithScript(script, _clock()), loaded.Value.Version, ct).ConfigureAwait(false);
    return saved.IsSuccess
        ? CapabilityInvocationResult.Ok(string.Create(CultureInfo.InvariantCulture,
            $"[workflow] edited #{saved.Value.Id} to v{saved.Value.Version}"))
        : Gutter(saved.Error);
  }

  // ---- start, pause, resume, cancel ----------------------------------------

  /// <summary>Creates a run at the definition's current version and hands it to the runner.
  ///     <para>A SCRIPT THAT DOES NOT COMPILE IS REFUSED BEFORE A RUN EXISTS, so a start that
  ///     cannot do anything leaves no row behind. The refusal is an InvalidTransition because the
  ///     workflow is in a state that cannot be started, not because the caller's arguments were
  ///     wrong.</para>
  ///     <para>THE RUN IS CREATED BEFORE IT IS STARTED, because the runner addresses a run by
  ///     id. A start the runner refuses leaves the run Pending, which is inert and visible.
  ///     </para></summary>
  /// <summary>Creates a run of a workflow and hands it to the runner, addressed by id or by
  ///     script path.
  ///     <para>A PATH IS A START FROM A FILE, and it resolves to the definition that records that
  ///     file's runs - creating one on the first start. That is what makes a workflow directory
  ///     usable: a user points at a script they wrote and it runs, without a separate create call
  ///     first.</para>
  ///     <para>A PATH OUTSIDE THE WORKSPACE AND OUTSIDE EVERY CONFIGURED DIRECTORY IS REFUSED BY
  ///     NAME. A script is code, and the set of places code may come from is the set the user
  ///     approved.</para></summary>
  /// <param name="json">The raw arguments.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<CapabilityInvocationResult> StartAsync(string json, CancellationToken ct)
  {
    Dictionary<string, JsonElement> args = WorkflowActionArguments.Parse(json, IdParam, PathParam);
    string? path = WorkflowActionArguments.OptionalString(args, PathParam);
    if (path is not null)
    {
      return await StartPathAsync(path, args, ct).ConfigureAwait(false);
    }

    int id = WorkflowActionArguments.RequireId(args, IdParam);
    Result<WorkflowDefinition> loaded = await _store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return Gutter(loaded.Error);
    }

    WorkflowDefinition definition = loaded.Value;
    Result<string> current = CurrentScript(definition);
    if (!current.IsSuccess)
    {
      return Gutter(current.Error);
    }

    Result<WorkflowScriptReport> report = _validator.Validate(current.Value);
    if (!report.IsSuccess)
    {
      return Gutter(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return Fail(InvalidTransitionCode,
          $"workflow #{id} cannot start: " + string.Join("; ", report.Value.Lines()));
    }

    // WHETHER A RUN IS ADVANCING IS THE RUNNER'S ANSWER, NOT A STATUS COLUMN'S. A row left
    // Running by a process that is gone must not block a start, and only the runner can tell
    // that row from a live one - so the refusal lives there and this action asks it.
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

  /// <summary>Starts the script at <paramref name="path"/>, resolving - or creating - the
  ///     definition that records that file's runs.
  ///     <para>THE DEFINITION IS REUSED WHEN THE FILE'S TEXT IS UNCHANGED, and edited when it is
  ///     not. A start from a file is a start of what the file says now, so an edited file
  ///     produces a new definition version and the run records the version it executed - which
  ///     is the same contract an edit through `edit-script` follows.</para></summary>
  /// <param name="path">The script path.</param>
  /// <param name="args">The parsed arguments.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<CapabilityInvocationResult> StartPathAsync(string path,
      Dictionary<string, JsonElement> args, CancellationToken ct)
  {
    if (_scripts.Refusal(path) is { } refused)
    {
      return Gutter(refused);
    }

    Result<string> read = Read(path);
    if (!read.IsSuccess)
    {
      return Gutter(read.Error);
    }

    string script = read.Value;
    WorkflowScriptHeader header = WorkflowScriptHeader.Read(script,
        Path.GetFileNameWithoutExtension(path));
    WorkflowDefinition definition = await ResolveAsync(path, script, header, args, ct)
        .ConfigureAwait(false);
    Result<WorkflowScriptReport> report = _validator.Validate(script);
    if (!report.IsSuccess)
    {
      return Gutter(report.Error);
    }

    if (!report.Value.IsValid)
    {
      return Fail(InvalidTransitionCode,
          $"the script '{path}' cannot start: " + string.Join("; ", report.Value.Lines()));
    }

    Result<WorkflowRun> created = await _store.CreateRunAsync(
        WorkflowRun.New(definition.Id, definition.Version, _sessionId()), ct).ConfigureAwait(false);
    if (!created.IsSuccess)
    {
      return Gutter(created.Error);
    }

    Result<bool> started = await _runner.StartAsync(created.Value.Id, ct).ConfigureAwait(false);
    return started.IsSuccess
        ? CapabilityInvocationResult.Ok(string.Create(CultureInfo.InvariantCulture,
            $"[workflow] started run #{created.Value.Id} of #{definition.Id} v{definition.Version} from {path}"))
        : Gutter(started.Error);
  }

  /// <summary>The definition that records <paramref name="path"/>'s runs: the existing one when
  ///     the file's text is unchanged, an edited one when it is not, and a new one when the file
  ///     has never run.
  ///     <para>THE PATH IS THE IDENTITY, NOT THE NAME. Two files may declare the same header name
  ///     and are still two scripts, so a start from a path looks up the path - and a definition
  ///     created from inline source is never matched by a path it does not carry.</para></summary>
  /// <param name="path">The script path.</param>
  /// <param name="script">The script's current text.</param>
  /// <param name="header">The header the script declares.</param>
  /// <param name="args">The parsed arguments, for an explicit name or limit.</param>
  /// <param name="ct">Cancellation.</param>
  private async Task<WorkflowDefinition> ResolveAsync(string path, string script,
      WorkflowScriptHeader header, Dictionary<string, JsonElement> args, CancellationToken ct)
  {
    Result<WorkflowCatalog> listed = await _store.ListAsync(null, ct).ConfigureAwait(false);
    WorkflowDefinition? existing = listed.IsSuccess
        ? listed.Value.Workflows.FirstOrDefault(workflow => SamePath(workflow.ScriptPath, path))
        : null;
    string name = WorkflowActionArguments.OptionalString(args, NameParam) ?? header.Name;
    if (existing is null)
    {
      Result<WorkflowDefinition> created = await _store.CreateAsync(
          WorkflowDefinition.New(name, script, header.Description,
              WorkflowActionArguments.OptionalInt(args, MaxConcurrencyParam), null, _clock(),
              WorkflowDefinition.NoConcurrencyLimit)
              .WithScriptPath(path, _clock()), ct).ConfigureAwait(false);
      return created.IsSuccess ? created.Value : throw new WorkflowInputException(created.Error.Message);
    }

    if (string.Equals(existing.Script, script, StringComparison.Ordinal))
    {
      return existing;
    }

    Result<WorkflowDefinition> edited = await _store.UpdateAsync(
        existing.WithScript(script, _clock()), existing.Version, ct).ConfigureAwait(false);
    return edited.IsSuccess ? edited.Value : throw new WorkflowInputException(edited.Error.Message);
  }

  /// <summary>The script a definition executes now: the file it names, or its stored text.
  ///     </summary>
  /// <param name="definition">The definition to resolve.</param>
  private static Result<string> CurrentScript(WorkflowDefinition definition) =>
      definition.ScriptPath is { } path ? Read(path) : Result.Success(definition.Script);

  /// <summary>True when <paramref name="left"/> and <paramref name="right"/> name one file.
  ///     </summary>
  /// <param name="left">One path, or null.</param>
  /// <param name="right">The other path.</param>
  private static bool SamePath(string? left, string right) =>
      left is not null
      && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
          StringComparison.OrdinalIgnoreCase);

  /// <summary>Which run command a call is asking for.</summary>
  private enum RunAction
  {
    Pause,
    Resume,
    Cancel,
  }

  /// <summary>Pauses, resumes or cancels a run and reports the status it ended at.
  ///     <para>THE STATUS IS READ BACK RATHER THAN ASSUMED. A pause lands at the next step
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
        ? CapabilityInvocationResult.Ok(RenderWorkflow(loaded.Value, runs.Value))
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
          $"\n#{workflow.Id} [ {newest} ] {workflow.Name} (v{workflow.Version}, {LimitText(workflow)})");
    }

    foreach (CorruptWorkflowRow row in listed.Value.Corrupt)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"\n#{row.WorkflowId} [ CorruptWorkflowRow ] {row.Reason}");
    }

    return CapabilityInvocationResult.Ok(sb.ToString());
  }

  /// <summary>Renders the scripts the configured directories hold.
  ///     <para>IT LISTS FILES, NOT DEFINITIONS. A definition is the record of a file's runs; the
  ///     catalog is what a reader consults to find a script it has never started, so this action
  ///     reads the directories rather than the store.</para>
  ///     <para>A HOST WITH NO CATALOG SAYS SO rather than answering an empty list: 'no scripts'
  ///     and 'this host cannot read directories' are different facts and a reader acts on them
  ///     differently.</para></summary>
  /// <param name="ct">Cancellation.</param>
  private async Task<CapabilityInvocationResult> ScriptsAsync(CancellationToken ct)
  {
    if (_scripts.Catalog is null)
    {
      return Fail("ScriptCatalogUnavailable",
          "this host reads no workflow directory, so it has no scripts to list.");
    }

    Result<WorkflowScriptCatalog> listed = await _scripts.ListAsync(ct).ConfigureAwait(false);
    return listed.IsSuccess
        ? CapabilityInvocationResult.Ok(RenderScripts(listed.Value))
        : Gutter(listed.Error);
  }

  /// <summary>The catalog as a caller reads it: a header, one block per script, then the
  ///     diagnostics.</summary>
  /// <param name="catalog">The catalog to render.</param>
  private static string RenderScripts(WorkflowScriptCatalog catalog)
  {
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture, $"[workflow] {catalog.Scripts.Count} script(s)");
    foreach (WorkflowScriptEntry script in catalog.Scripts)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"\n{script.Name} [ {Origin(script.Scope)} | {script.RunState} ] {script.Path}");
      if (script.Description is { } description)
      {
        _ = sb.Append(CultureInfo.InvariantCulture, $"\n  {description}");
      }

      if (script.CompileError is { } error)
      {
        _ = sb.Append(CultureInfo.InvariantCulture, $"\n  {error}");
      }
    }

    foreach (string diagnostic in catalog.Diagnostics)
    {
      _ = sb.Append(CultureInfo.InvariantCulture, $"\n{diagnostic}");
    }

    return sb.ToString();
  }

  /// <summary>The word a directory scope is announced by.</summary>
  /// <param name="scope">The scope to name.</param>
  private static string Origin(WorkflowDirectoryScope scope) =>
      scope == WorkflowDirectoryScope.Global ? "global" : "workspace";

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

    // ONLY A RUN SOMETHING IS DRIVING BLOCKS A DELETE. A row left Running by a process that is
    // gone is not advancing a script, and refusing over it would make the workflow undeletable
    // for ever - the same defect the start path had.
    if (runs.Value.FirstOrDefault(run => run.Status == WorkflowRunStatus.Running
        && _liveness?.IsBeingDriven(run.Id) == true) is { } running)
    {
      return Fail(InvalidTransitionCode,
          $"workflow #{id} has run #{running.Id} Running; pause or cancel it before deleting the workflow, or the run would advance a script that no longer exists.");
    }

    Result<bool> deleted = await _store.DeleteAsync(id, ct).ConfigureAwait(false);
    return deleted.IsSuccess
        ? CapabilityInvocationResult.Ok(
            string.Create(CultureInfo.InvariantCulture, $"[workflow] deleted #{id}"))
        : Gutter(deleted.Error);
  }

  // ---- rendering -----------------------------------------------------------

  /// <summary>The concurrency limit as a reader reads it: the number of sessions at a time, or
  ///     the fact that the definition states none.
  ///     <para>NO CEILING IS STATED, NOT OMITTED. A definition that declares no limit is a
  ///     different fact from one that declares a limit of one, and a reader comparing two
  ///     workflows needs to see which they are looking at.</para></summary>
  /// <param name="workflow">The definition.</param>
  private static string LimitText(WorkflowDefinition workflow) =>
      workflow.HasConcurrencyLimit
          ? string.Create(CultureInfo.InvariantCulture, $"{workflow.MaxConcurrency} at a time")
          : "no concurrency limit";

  private static string RenderWorkflow(WorkflowDefinition workflow, IReadOnlyList<WorkflowRun> runs)
  {
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[workflow #{workflow.Id} v{workflow.Version} | {LimitText(workflow)} | updated {workflow.UpdatedAt:u}] {workflow.Name}\n");
    _ = sb.Append(workflow.Description ?? "no description").Append('\n');
    _ = sb.Append(CultureInfo.InvariantCulture, $"{runs.Count} run(s):\n");
    foreach (WorkflowRun run in runs)
    {
      AppendRun(sb, run);
    }

    _ = sb.Append("script:\n").Append(workflow.Script);
    return sb.ToString();
  }

  private static void AppendRun(StringBuilder sb, WorkflowRun run)
  {
    string started = Moment(run.StartedAt, NotStarted);
    string ended = Moment(run.EndedAt, NotEnded);
    string fingerprint = run.ScriptFingerprint ?? Unfingerprinted;
    string exit = run.ExitValue ?? NoExitValue;
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"  run #{run.Id} [ {run.Status} ] v{run.DefinitionVersion} started {started} ended {ended} script {fingerprint} exit {exit}\n");
    foreach (WorkflowStepState step in run.Journal.Steps)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"    {step.StepId} [ {step.Kind}/{step.Status} ]{DetailSuffix(step.Detail)}\n");
    }
  }

  private static string RenderRun(WorkflowRun run)
  {
    StringBuilder sb = new();
    string started = Moment(run.StartedAt, NotStarted);
    string ended = Moment(run.EndedAt, NotEnded);
    string fingerprint = run.ScriptFingerprint ?? Unfingerprinted;
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[workflow run #{run.Id} of #{run.WorkflowId} | {run.Status} | v{run.DefinitionVersion} | script {fingerprint}]\n");
    _ = sb.Append(CultureInfo.InvariantCulture, $"started {started} ended {ended}\n");
    _ = sb.Append(CultureInfo.InvariantCulture, $"exit {run.ExitValue ?? NoExitValue}\n");
    _ = sb.Append(CultureInfo.InvariantCulture, $"{run.Journal.Steps.Count} step(s) recorded:\n");
    foreach (WorkflowStepState step in run.Journal.Steps)
    {
      _ = sb.Append(CultureInfo.InvariantCulture,
          $"  {step.StepId} [ {step.Kind}/{step.Status} ]{DetailSuffix(step.Detail)}\n");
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
