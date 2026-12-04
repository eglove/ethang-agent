using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain.Tests;

/// <summary>The workflow capability provider: twelve actions, validation before every save, and an
///     output contract per action.
///     <para>EVERY SEAM IS A FAKE. The store, the validator, the runner and the review store are
///     all scripted, so a case observes what the provider DID - the order of its calls, the rows
///     it left behind, the text it rendered - rather than what a real runtime happened to do.
///     </para></summary>
public sealed class WorkflowCapabilityProviderTests
{
  private static readonly DateTimeOffset Clock = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

  private static WorkflowCapabilityProvider New(out FakeWorkflowStore store,
      out FakeWorkflowYamlValidator validator, out FakeWorkflowGraphRunner runner,
      out FakeWorkflowReviewStore reviews)
  {
    store = new FakeWorkflowStore();
    validator = new FakeWorkflowYamlValidator();
    runner = new FakeWorkflowGraphRunner();
    reviews = new FakeWorkflowReviewStore();
    return new WorkflowCapabilityProvider(store, validator, runner, reviews,
        () => "root-session-1", () => Clock);
  }

  private static WorkflowCapabilityProvider New(out FakeWorkflowStore store,
      out FakeWorkflowYamlValidator validator, out FakeWorkflowGraphRunner runner) =>
      New(out store, out validator, out runner, out _);

  private static Task<CapabilityInvocationResult> Call(WorkflowCapabilityProvider provider,
      string action, string json) =>
      provider.InvokeAsync(action, json, TestContext.Current.CancellationToken);

  private static async Task<int> SeedAsync(WorkflowCapabilityProvider provider)
  {
    CapabilityInvocationResult created = await Call(provider, "create",
        /*lang=json,strict*/"{ \"name\": \"probe\", \"yaml\": \"kind: Workflow\\n\" }")
        .ConfigureAwait(true);
    Assert.False(created.IsError, created.Content);
    return 1;
  }

  // ---- the action surface --------------------------------------------------

  /// <summary>Twelve actions, each carrying an explicit output contract and its error codes.
  ///     <para>A TERSE DESCRIPTION IS THE DEFECT THIS ASSERTS AGAINST: a model that has to guess
  ///     what an action returns guesses wrong, and the guess costs a turn.</para></summary>
  [Fact]
  public void EveryAction_DeclaresItsOutputContractAndItsErrorCodes()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    Assert.Equal("workflow", provider.Id);
    Assert.Equal(
        ["create", "validate", "show", "index", "edit-document", "start", "pause",
         "resume-run", "cancel-run", "run-status", "review", "remove"],
        [.. provider.Actions.Select(action => action.Name)]);
    Assert.All(provider.Actions, action =>
    {
      Assert.Contains("Output contract", action.Description, StringComparison.Ordinal);
      Assert.Contains("Errors:", action.Description, StringComparison.Ordinal);
    });
  }

  [Fact]
  public async Task AnUnknownAction_IsRefusedByName()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "frobnicate", "{}").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [UnknownAction]:", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MalformedArguments_AreRefusedAsInvalidActionInput()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "validate", "{ not json").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task AnUnknownParameter_IsRefusedNamingIt()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "validate",
        /*lang=json,strict*/"{ \"yaml\": \"kind: Workflow\", \"bogus\": 1 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.Contains("bogus", result.Content, StringComparison.Ordinal);
  }

  // ---- validate ------------------------------------------------------------

  [Fact]
  public async Task Validate_OfAValidDocument_ReportsTheNodeCount()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "validate",
        /*lang=json,strict*/"{ \"yaml\": \"kind: Workflow\" }").ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal("[workflow] valid: 1 node(s)", result.Content);
  }

  /// <summary>An invalid document is a SUCCESSFUL call carrying the report: the caller has to be
  ///     able to tell 'your document is wrong' from 'the tool broke'.</summary>
  [Fact]
  public async Task Validate_OfAnInvalidDocument_ReportsEachFaultOnItsOwnLine()
  {
    WorkflowCapabilityProvider provider = New(out _, out FakeWorkflowYamlValidator validator, out _);
    validator.Report = WorkflowValidationReport.Invalid(
        WorkflowValidationError.Node("whatever", WorkflowValidationErrorKind.UnknownActionKind,
            "the action 'whatever' names the kind 'NotAThing', which the runtime cannot resolve."));

    CapabilityInvocationResult result = await Call(provider, "validate",
        /*lang=json,strict*/"{ \"yaml\": \"kind: Workflow\" }").ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.StartsWith("[workflow] invalid: 1 error(s)", result.Content, StringComparison.Ordinal);
    Assert.Contains("whatever", result.Content, StringComparison.Ordinal);
    Assert.Contains("NotAThing", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Validate_SavesNothing()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out _);

    _ = await Call(provider, "validate",
        /*lang=json,strict*/"{ \"yaml\": \"kind: Workflow\" }").ConfigureAwait(true);

    Assert.Equal(0, store.WorkflowCount);
  }

  // ---- create --------------------------------------------------------------

  [Fact]
  public async Task Create_OfAValidDocument_OutputsTheCreatedLine()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "create",
        /*lang=json,strict*/"{ \"name\": \"probe\", \"yaml\": \"kind: Workflow\" }").ConfigureAwait(true);

    Assert.False(result.IsError, result.Content);
    Assert.Equal("[workflow] created #1", result.Content);
    Assert.Equal(1, store.WorkflowCount);
  }

  /// <summary>A REFUSED CREATE LEAVES NO ROW. Saving first and validating afterwards would leave
  ///     a definition the runtime cannot build in the catalog, and every later reader would have to
  ///     defend against it.</summary>
  [Fact]
  public async Task Create_OfAnInvalidDocument_IsRefused_AndLeavesNoRow()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store,
        out FakeWorkflowYamlValidator validator, out _);
    validator.Report = WorkflowValidationReport.Invalid(WorkflowValidationError.Document(
        WorkflowValidationErrorKind.WrongRootKind,
        "the document's root is 'Dialog', not a Workflow; a workflow document starts with 'kind: Workflow'."));

    CapabilityInvocationResult result = await Call(provider, "create",
        /*lang=json,strict*/"{ \"name\": \"probe\", \"yaml\": \"kind: Dialog\" }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidWorkflowYaml]:", result.Content, StringComparison.Ordinal);
    Assert.Contains("Dialog", result.Content, StringComparison.Ordinal);
    Assert.Equal(0, store.WorkflowCount);
  }

  [Fact]
  public async Task Create_ValidatesBeforeItSaves()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store,
        out FakeWorkflowYamlValidator validator, out _);

    _ = await Call(provider, "create",
        /*lang=json,strict*/"{ \"name\": \"probe\", \"yaml\": \"kind: Workflow\" }").ConfigureAwait(true);

    _ = Assert.Single(validator.Asked);
    Assert.Equal(1, store.WorkflowCount);
  }

  [Fact]
  public async Task Create_WithBlankName_IsRefused()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "create",
        /*lang=json,strict*/"{ \"name\": \"  \", \"yaml\": \"kind: Workflow\" }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", result.Content, StringComparison.Ordinal);
    Assert.Equal(0, store.WorkflowCount);
  }

  [Fact]
  public async Task Create_WithAConcurrencyBelowOne_IsRefused()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "create",
        /*lang=json,strict*/"{ \"name\": \"probe\", \"yaml\": \"kind: Workflow\", \"maxConcurrency\": 0 }")
        .ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", result.Content, StringComparison.Ordinal);
    Assert.Equal(0, store.WorkflowCount);
  }

  // ---- edit ----------------------------------------------------------------

  [Fact]
  public async Task Edit_OfAValidDocument_IncrementsTheVersion()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);
    int id = await SeedAsync(provider).ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, "edit-document",
        /*lang=json,strict*/"{ \"id\": 1, \"yaml\": \"kind: Workflow\\nname: renamed\" }")
        .ConfigureAwait(true);

    Assert.False(result.IsError, result.Content);
    Assert.Equal($"[workflow] edited #{id} to v2", result.Content);
  }

  /// <summary>A REFUSED EDIT LEAVES THE STORED VERSION UNCHANGED, so a bad document costs nothing
  ///     and a run that recorded the version it started from keeps that number.</summary>
  [Fact]
  public async Task Edit_OfAnInvalidDocument_IsRefused_AndLeavesTheVersionAlone()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store,
        out FakeWorkflowYamlValidator validator, out _);
    int id = await SeedAsync(provider).ConfigureAwait(true);
    validator.Report = WorkflowValidationReport.Invalid(WorkflowValidationError.Document(
        WorkflowValidationErrorKind.MalformedYaml, "line 2: mapping values are not allowed here."));

    CapabilityInvocationResult result = await Call(provider, "edit-document",
        /*lang=json,strict*/"{ \"id\": 1, \"yaml\": \"kind: Workflow\\n  bad\" }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidWorkflowYaml]:", result.Content, StringComparison.Ordinal);
    Result<WorkflowDefinition> stored = await store.GetAsync(id, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(stored.IsSuccess);
    Assert.Equal(WorkflowDefinition.FirstVersion, stored.Value.Version);
  }

  [Fact]
  public async Task Edit_OfAnUnknownWorkflow_FailsWorkflowNotFound()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "edit-document",
        /*lang=json,strict*/"{ \"id\": 99, \"yaml\": \"kind: Workflow\" }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [WorkflowNotFound]:", result.Content, StringComparison.Ordinal);
  }

  // ---- show and index ------------------------------------------------------

  [Fact]
  public async Task Show_RendersTheDefinition_ItsNodes_ItsRuns_AndTheYaml()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);
    _ = await SeedAsync(provider).ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, "show",
        /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    Assert.False(result.IsError, result.Content);
    Assert.Contains("[workflow #1 v1 | 1 session(s) at a time", result.Content, StringComparison.Ordinal);
    Assert.Contains("1 node(s):", result.Content, StringComparison.Ordinal);
    Assert.Contains("  1. [ SetVariable ] only", result.Content, StringComparison.Ordinal);
    Assert.Contains("0 run(s):", result.Content, StringComparison.Ordinal);
    Assert.Contains("yaml:\nkind: Workflow", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Show_OfAnUnknownWorkflow_FailsWorkflowNotFound()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "show",
        /*lang=json,strict*/"{ \"id\": 7 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [WorkflowNotFound]:", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Index_WithNothingStored_PrintsOnlyTheHeader()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "index", "{}").ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Equal("[workflow] 0 workflow(s)", result.Content);
  }

  [Fact]
  public async Task Index_ListsEachWorkflow_WithItsNewestRunStatus()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);
    _ = await SeedAsync(provider).ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, "index", "{}").ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Contains("#1 [ none ] probe (1 node(s), v1, 1 at a time)", result.Content,
        StringComparison.Ordinal);
  }

  /// <summary>One unreadable row is reported on its own line and never blanks the catalog.
  ///     </summary>
  [Fact]
  public async Task Index_ReportsACorruptRow_OnItsOwnLine()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out _);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    store.AddCorruptRow(4, "the yaml column is not text");

    CapabilityInvocationResult result = await Call(provider, "index", "{}").ConfigureAwait(true);

    Assert.False(result.IsError);
    Assert.Contains("#1 [ none ] probe", result.Content, StringComparison.Ordinal);
    Assert.Contains("#4 [ CorruptWorkflowRow ] the yaml column is not text", result.Content,
        StringComparison.Ordinal);
  }

  [Fact]
  public async Task Index_WithAnUnknownStatus_IsRefused()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "index",
        /*lang=json,strict*/"{ \"status\": \"Runnin\" }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidActionInput]:", result.Content, StringComparison.Ordinal);
  }

  // ---- start ---------------------------------------------------------------

  [Fact]
  public async Task Start_CreatesARun_AndHandsItToTheRunner()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out FakeWorkflowGraphRunner runner);
    _ = await SeedAsync(provider).ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, "start",
        /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    Assert.False(result.IsError, result.Content);
    Assert.Equal("[workflow] started run #1 of #1 v1", result.Content);
    Assert.Equal(1, store.RunCount);
    Assert.Equal(["start 1"], runner.Calls);
  }

  /// <summary>A DOCUMENT WITH NOTHING TO RUN IS REFUSED BEFORE A RUN EXISTS, so a start that
  ///     cannot do anything leaves no row behind.</summary>
  [Fact]
  public async Task Start_OfADocumentWithNoRunnableNode_IsRefused_AndCreatesNoRun()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store,
        out FakeWorkflowYamlValidator validator, out FakeWorkflowGraphRunner runner);
    int id = await SeedAsync(provider).ConfigureAwait(true);
    validator.Report = WorkflowValidationReport.Valid(new WorkflowShape("probe", []));

    CapabilityInvocationResult result = await Call(provider, "start",
        /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", result.Content, StringComparison.Ordinal);
    Assert.Contains("no runnable node", result.Content, StringComparison.Ordinal);
    Assert.Equal(0, store.RunCount);
    Assert.Empty(runner.Calls);
    _ = id;
  }

  /// <summary>A document that does not validate is refused as a transition rather than as a bad
  ///     document: the caller's arguments were fine, and the workflow is in a state that cannot be
  ///     started.</summary>
  [Fact]
  public async Task Start_OfADocumentThatDoesNotValidate_IsRefusedAsATransition()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store,
        out FakeWorkflowYamlValidator validator, out _);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    validator.Report = WorkflowValidationReport.Invalid(WorkflowValidationError.Document(
        WorkflowValidationErrorKind.InvalidStructure, "the document is blank."));

    CapabilityInvocationResult result = await Call(provider, "start",
        /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", result.Content, StringComparison.Ordinal);
    Assert.Contains("the document is blank.", result.Content, StringComparison.Ordinal);
    Assert.Equal(0, store.RunCount);
  }

  [Fact]
  public async Task Start_OfAWorkflowAlreadyRunning_IsRefused()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out FakeWorkflowGraphRunner runner);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = await Call(provider, "start", /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);
    Result<WorkflowRun> started = await store.GetRunAsync(1, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(started.IsSuccess);
    _ = await store.UpdateRunAsync(started.Value.Start(Clock), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    CapabilityInvocationResult again = await Call(provider, "start",
        /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    Assert.True(again.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", again.Content, StringComparison.Ordinal);
    Assert.Contains("already running", again.Content, StringComparison.Ordinal);
    Assert.Equal(1, store.RunCount);
    _ = Assert.Single(runner.Calls);
  }

  [Fact]
  public async Task Start_WhoseRunnerRefuses_RendersTheRunnersCode()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out FakeWorkflowGraphRunner runner);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    runner.Error = new DomainError("InvalidTransition", "run #1 is Completed; only a Pending run can start.");

    CapabilityInvocationResult result = await Call(provider, "start",
        /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", result.Content, StringComparison.Ordinal);
  }

  // ---- pause, resume, cancel, status ---------------------------------------

  [Theory]
  [InlineData("pause", "pause")]
  [InlineData("resume-run", "resume")]
  [InlineData("cancel-run", "cancel")]
  public async Task ARunCommand_NamesTheRunsStatusInItsOutput(string action, string command)
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out FakeWorkflowGraphRunner runner);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = await Call(provider, "start", /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);
    Result<WorkflowRun> run = await store.GetRunAsync(1, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(run.IsSuccess);
    _ = await store.UpdateRunAsync(run.Value.Start(Clock), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, action,
        /*lang=json,strict*/"{ \"runId\": 1 }").ConfigureAwait(true);

    Assert.False(result.IsError, result.Content);
    Assert.Equal("[workflow] run #1 is Running", result.Content);
    Assert.Contains($"{command} 1", runner.Calls);
  }

  [Fact]
  public async Task ARunCommand_WhoseRunnerRefuses_RendersTheRunnersCode()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out FakeWorkflowGraphRunner runner);
    runner.Error = new DomainError("RunNotFound", "no workflow run #9 in this workspace.");

    CapabilityInvocationResult result = await Call(provider, "pause",
        /*lang=json,strict*/"{ \"runId\": 9 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [RunNotFound]:", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Status_RendersTheRunsNodesInOrder()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out _);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = await Call(provider, "start", /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);
    Result<WorkflowRun> run = await store.GetRunAsync(1, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(run.IsSuccess);
    _ = await store.UpdateRunAsync(run.Value.Start(Clock), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    _ = await store.RecordNodeAsync(1,
        WorkflowNodeState.Checked("set_one", WorkflowNodeStatus.Succeeded, Clock, Clock, "hello"),
        TestContext.Current.CancellationToken).ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, "run-status",
        /*lang=json,strict*/"{ \"runId\": 1 }").ConfigureAwait(true);

    Assert.False(result.IsError, result.Content);
    Assert.Contains("[workflow run #1 of #1 | Running | v1 | checkpoint none]", result.Content,
        StringComparison.Ordinal);
    Assert.Contains("1 node(s) reached:", result.Content, StringComparison.Ordinal);
    Assert.Contains("  set_one [ Succeeded ] hello", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Status_OfAnUnknownRun_FailsRunNotFound()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "run-status",
        /*lang=json,strict*/"{ \"runId\": 3 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [RunNotFound]:", result.Content, StringComparison.Ordinal);
  }

  // ---- review --------------------------------------------------------------

  private const string GoodReview =
      /*lang=json,strict*/"{ \"id\": 1, \"verdict\": \"approve\", \"scores\": { \"requirementCoverage\": 4, \"testability\": 3, \"blastRadius\": 2, \"stepDesign\": 5 }, \"findings\": [] }";

  [Fact]
  public async Task Review_RecordsAVerdictAgainstTheCurrentVersion()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _, out FakeWorkflowReviewStore reviews);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = reviews.KnownWorkflows.Add(1);

    CapabilityInvocationResult result = await Call(provider, "review", GoodReview).ConfigureAwait(true);

    Assert.False(result.IsError, result.Content);
    Assert.Equal("[workflow] recorded approve review #1 of #1 v1", result.Content);
    Assert.Equal(1, Assert.Single(reviews.Reviews).WorkflowVersion);
  }

  /// <summary>A finding that cites nothing is refused, and the refusal names its index so a
  ///     reviewer with twelve findings is not told only that 'something' was uncited.</summary>
  [Fact]
  public async Task Review_WithAnUncitedFinding_IsRefused_NamingItsIndex()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _, out FakeWorkflowReviewStore reviews);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = reviews.KnownWorkflows.Add(1);

    CapabilityInvocationResult result = await Call(provider, "review",
        /*lang=json,strict*/"{ \"id\": 1, \"verdict\": \"deny\", \"scores\": { \"requirementCoverage\": 4, \"testability\": 3, \"blastRadius\": 2, \"stepDesign\": 5 }, \"findings\": [ { \"text\": \"the graph is unclear\", \"citation\": \"\" } ] }")
        .ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [UncitedFinding]:", result.Content, StringComparison.Ordinal);
    Assert.Contains("finding 0", result.Content, StringComparison.Ordinal);
    Assert.Empty(reviews.Reviews);
  }

  [Fact]
  public async Task Review_WithANegativeScore_IsRefused_NamingTheDimension()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _, out FakeWorkflowReviewStore reviews);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = reviews.KnownWorkflows.Add(1);

    CapabilityInvocationResult result = await Call(provider, "review",
        /*lang=json,strict*/"{ \"id\": 1, \"verdict\": \"approve\", \"scores\": { \"requirementCoverage\": 4, \"testability\": -1, \"blastRadius\": 2, \"stepDesign\": 5 }, \"findings\": [] }")
        .ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidRubricScore]:", result.Content, StringComparison.Ordinal);
    Assert.Contains("testability", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Review_WithAnUnknownVerdict_IsRefused()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _, out FakeWorkflowReviewStore reviews);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = reviews.KnownWorkflows.Add(1);

    CapabilityInvocationResult result = await Call(provider, "review",
        /*lang=json,strict*/"{ \"id\": 1, \"verdict\": \"maybe\", \"scores\": { \"requirementCoverage\": 4, \"testability\": 3, \"blastRadius\": 2, \"stepDesign\": 5 }, \"findings\": [] }")
        .ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [UnknownVerdict]:", result.Content, StringComparison.Ordinal);
  }

  /// <summary>An action that reported 'recorded' while writing nothing would be a silent discard
  ///     wearing a receipt, so a host with no review store refuses instead.</summary>
  [Fact]
  public async Task Review_OnAHostWithNoReviewStore_IsRefused()
  {
    FakeWorkflowStore store = new();
    WorkflowCapabilityProvider provider = new(store, new FakeWorkflowYamlValidator(),
        new FakeWorkflowGraphRunner(), reviewStore: null, () => "root-session-1", () => Clock);
    _ = await Call(provider, "create",
        /*lang=json,strict*/"{ \"name\": \"probe\", \"yaml\": \"kind: Workflow\" }").ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, "review", GoodReview).ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [ReviewUnsupported]:", result.Content, StringComparison.Ordinal);
  }

  // ---- delete --------------------------------------------------------------

  [Fact]
  public async Task Delete_RemovesTheWorkflowAndItsRuns()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out _);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = await Call(provider, "start", /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, "remove",
        /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    Assert.False(result.IsError, result.Content);
    Assert.Equal("[workflow] deleted #1", result.Content);
    Assert.Equal(0, store.WorkflowCount);
    Assert.Equal(0, store.RunCount);
  }

  /// <summary>Deleting a workflow with a run in flight would leave that run advancing a document
  ///     that no longer exists.</summary>
  [Fact]
  public async Task Delete_WhileARunIsRunning_IsRefused()
  {
    WorkflowCapabilityProvider provider = New(out FakeWorkflowStore store, out _, out _);
    _ = await SeedAsync(provider).ConfigureAwait(true);
    _ = await Call(provider, "start", /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);
    Result<WorkflowRun> run = await store.GetRunAsync(1, TestContext.Current.CancellationToken)
        .ConfigureAwait(true);
    Assert.True(run.IsSuccess);
    _ = await store.UpdateRunAsync(run.Value.Start(Clock), TestContext.Current.CancellationToken)
        .ConfigureAwait(true);

    CapabilityInvocationResult result = await Call(provider, "remove",
        /*lang=json,strict*/"{ \"id\": 1 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [InvalidTransition]:", result.Content, StringComparison.Ordinal);
    Assert.Equal(1, store.WorkflowCount);
  }

  [Fact]
  public async Task Delete_OfAnUnknownWorkflow_FailsWorkflowNotFound()
  {
    WorkflowCapabilityProvider provider = New(out _, out _, out _);

    CapabilityInvocationResult result = await Call(provider, "remove",
        /*lang=json,strict*/"{ \"id\": 5 }").ConfigureAwait(true);

    Assert.True(result.IsError);
    Assert.StartsWith("Error [WorkflowNotFound]:", result.Content, StringComparison.Ordinal);
  }
}
