using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Workflow.ACL.Tests;

/// <summary>The workflow capability provider against the REAL validator and the REAL store.
///     <para>THE PROVIDER'S CENTRAL PROMISE IS AN ORDERING, and an ordering is only observable
///     end to end: a document the runtime cannot build is refused BEFORE a row exists, so the
///     catalog never holds a definition that cannot run. A fake validator would let a case pass
///     while proving nothing about the document the model actually writes.</para>
///     <para>THE DOCUMENTS HERE ARE THE SHAPES THE RUNTIME MEASURABLY TREATS DIFFERENTLY: one
///     that declares its actions under beginDialog and executes, and one that lists them at the
///     root and executes nothing.</para></summary>
public sealed class WorkflowCapabilityProviderEndToEndTests : IDisposable
{
  private const string Workspace = "C:\\ws\\alpha";

  private const string Runnable = """
      kind: Workflow
      name: probe
      beginDialog:
        kind: OnConversationStart
        id: main
        actions:
          - kind: SetVariable
            id: set_one
            variable: Topic.greeting
            value: hello
          - kind: SendActivity
            id: say_it
            activity: "{Topic.greeting}"
      """;

  private const string Orphaned = """
      kind: Workflow
      name: probe
      actions:
        - kind: SetVariable
          id: set_one
          variable: Topic.greeting
          value: hello
      """;

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteWorkflowStore _store;
  private readonly WorkflowCapabilityProvider _provider;

  public WorkflowCapabilityProviderEndToEndTests()
  {
    _database = new AppDatabase(_dbPath);
    _store = new SqliteWorkflowStore(_database, Workspace);
    _provider = new WorkflowCapabilityProvider(_store, new DeclarativeWorkflowYamlValidator(),
        new RefusingGraphRunner(), new SqliteWorkflowReviewStore(_database, Workspace),
        () => "root-session-1");
  }

  public void Dispose()
  {
    GC.SuppressFinalize(this);
    // Named decision (CA1031): temp-db cleanup is best effort.
#pragma warning disable CA1031, S108 // Do not catch general exception types
    try
    {
      File.Delete(_dbPath);
    }
    catch
    {
    }
#pragma warning restore CA1031, S108
  }

  /// <summary>A runner that refuses every command, so a case that reached one fails loudly
  ///     rather than quietly starting a run this project's subject is not about.</summary>
  private sealed class RefusingGraphRunner : IWorkflowGraphRunner
  {
    public Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default) =>
        Refuse();

    public Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default) =>
        Refuse();

    public Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
        Refuse();

    public Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
        Refuse();

    public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
      _ = runId;
      _ = ct;
      await Task.CompletedTask.ConfigureAwait(false);
      yield break;
    }

    private static Task<Result<bool>> Refuse() =>
        Task.FromResult(Result.Failure<bool>(new DomainError("InvalidTransition",
            "this case must not start a run.")));
  }

  /// <summary>The arguments a validate call takes: the document and nothing else.</summary>
  private static string Json(string yaml) =>
      System.Text.Json.JsonSerializer.Serialize(new { yaml });

  /// <summary>The arguments a create call takes: a catalog name and the document.</summary>
  private static string CreateJson(string yaml) =>
      System.Text.Json.JsonSerializer.Serialize(new { name = "probe", yaml });

  /// <summary>The arguments a show call takes: the workflow id.</summary>
  private static string ShowJson(int id) =>
      System.Text.Json.JsonSerializer.Serialize(new { id });

  /// <summary>The arguments a review call takes: a verdict, the four rubric scores, and one cited
  ///     finding.</summary>
  private static string ReviewJson() =>
      System.Text.Json.JsonSerializer.Serialize(new
      {
        id = 1,
        verdict = "approve-with-conditions",
        scores = new
        {
          requirementCoverage = 4,
          testability = 3,
          blastRadius = 2,
          stepDesign = 5,
        },
        findings = new[] { new { text = "node 2 has no acceptance criterion", citation = "say_it" } },
      });

  private Task<CapabilityInvocationResult> Call(string action, string json) =>
      _provider.InvokeAsync(action, json, TestContext.Current.CancellationToken);

  private async Task<long> StoredCountAsync()
  {
    Result<WorkflowCatalog> listed = await _store.ListAsync(null,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(listed.IsSuccess, listed.Error?.Message ?? "expected a catalog");
    return listed.Value.Workflows.Count;
  }

  /// <summary>A root of the wrong kind is refused, and the catalog stays empty: the row count is
  ///     the assertion, because a create that saved first would leave one behind.</summary>
  [Fact]
  public async Task Create_WithADialogRoot_IsRefused_AndLeavesTheCatalogEmpty()
  {
    CapabilityInvocationResult refused = await Call("create", CreateJson("kind: Dialog\nname: nope\n"))
        .ConfigureAwait(true);

    Assert.True(refused.IsError);
    Assert.StartsWith("Error [InvalidWorkflowYaml]:", refused.Content, StringComparison.Ordinal);
    Assert.Contains("Dialog", refused.Content, StringComparison.Ordinal);
    Assert.Equal(0, await StoredCountAsync().ConfigureAwait(true));
    CapabilityInvocationResult index = await Call("index", "{}").ConfigureAwait(true);
    Assert.Equal("[workflow] 0 workflow(s)", index.Content);
  }

  /// <summary>A document whose actions sit at its root declares work the runtime never executes.
  ///     Measured: it builds, runs nothing, and reports no error - so it is refused with the scope
  ///     named rather than certified as runnable.</summary>
  [Fact]
  public async Task Create_WithActionsAtTheDocumentsRoot_IsRefused_NamingTheScope()
  {
    CapabilityInvocationResult refused = await Call("create", CreateJson(Orphaned)).ConfigureAwait(true);

    Assert.True(refused.IsError);
    Assert.StartsWith("Error [InvalidWorkflowYaml]:", refused.Content, StringComparison.Ordinal);
    Assert.Contains("beginDialog", refused.Content, StringComparison.Ordinal);
    Assert.Equal(0, await StoredCountAsync().ConfigureAwait(true));
  }

  [Fact]
  public async Task Create_OfARunnableDocument_Saves_AndValidateReportsItsNodes()
  {
    CapabilityInvocationResult created = await Call("create", CreateJson(Runnable)).ConfigureAwait(true);

    Assert.False(created.IsError, created.Content);
    Assert.Equal("[workflow] created #1", created.Content);
    CapabilityInvocationResult validated = await Call("validate", Json(Runnable)).ConfigureAwait(true);
    Assert.False(validated.IsError, validated.Content);
    Assert.Equal("[workflow] valid: 2 node(s)", validated.Content);
  }

  /// <summary>The brief's own example: an unknown kind is refused, and the line names both the
  ///     action and the kind it could not resolve.</summary>
  [Fact]
  public async Task Validate_OfAnUnknownActionKind_NamesTheActionAndTheKind()
  {
    const string Unknown = """
        kind: Workflow
        name: probe
        beginDialog:
          kind: OnConversationStart
          id: main
          actions:
            - kind: NotAThing
              id: whatever
        """;

    CapabilityInvocationResult validated = await Call("validate", Json(Unknown)).ConfigureAwait(true);

    Assert.False(validated.IsError);
    Assert.StartsWith("[workflow] invalid: 1 error(s)", validated.Content, StringComparison.Ordinal);
    Assert.Contains("whatever", validated.Content, StringComparison.Ordinal);
    Assert.Contains("NotAThing", validated.Content, StringComparison.Ordinal);
  }

  /// <summary>A refused edit leaves the stored version where it was, so a bad document costs
  ///     nothing and a run that recorded its version keeps that number.</summary>
  [Fact]
  public async Task Edit_OfADocumentThatDoesNotRun_IsRefused_AndLeavesTheVersionAlone()
  {
    _ = await Call("create", CreateJson(Runnable)).ConfigureAwait(true);

    CapabilityInvocationResult refused = await Call("edit-document",
        System.Text.Json.JsonSerializer.Serialize(new { id = 1, yaml = Orphaned }))
        .ConfigureAwait(true);

    Assert.True(refused.IsError);
    Assert.StartsWith("Error [InvalidWorkflowYaml]:", refused.Content, StringComparison.Ordinal);
    Result<WorkflowDefinition> stored = await _store.GetAsync(1,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(stored.IsSuccess);
    Assert.Equal(WorkflowDefinition.FirstVersion, stored.Value.Version);
    Assert.Equal(Runnable, stored.Value.Yaml);
  }

  /// <summary>show renders the document's own nodes, read from the validator the provider already
  ///     consulted - so the render and the start cannot disagree about what a document declares.
  ///     </summary>
  [Fact]
  public async Task Show_RendersTheDocumentsNodes()
  {
    _ = await Call("create", CreateJson(Runnable)).ConfigureAwait(true);

    CapabilityInvocationResult shown = await Call("show", ShowJson(1)).ConfigureAwait(true);

    Assert.False(shown.IsError, shown.Content);
    Assert.Contains("2 node(s):", shown.Content, StringComparison.Ordinal);
    Assert.Contains("  1. [ SetVariable ] set_one", shown.Content, StringComparison.Ordinal);
    Assert.Contains("  2. [ SendActivity ] say_it", shown.Content, StringComparison.Ordinal);
  }

  /// <summary>A review recorded through the provider reaches the store, carrying the version the
  ///     harness resolved rather than one the reviewer named.</summary>
  [Fact]
  public async Task Review_RecordsAgainstTheStoredVersion()
  {
    _ = await Call("create", CreateJson(Runnable)).ConfigureAwait(true);
    CapabilityInvocationResult recorded = await Call("review", ReviewJson()).ConfigureAwait(true);

    Assert.False(recorded.IsError, recorded.Content);
    Assert.StartsWith("[workflow] recorded approve-with-conditions review #1 of #1 v1",
        recorded.Content, StringComparison.Ordinal);
    Assert.Contains("[cites: say_it]", recorded.Content, StringComparison.Ordinal);
    SqliteWorkflowReviewStore reviews = new(_database, Workspace);
    Result<WorkflowReview?> latest = await reviews.LatestForWorkflowAsync(1,
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(latest.IsSuccess);
    Assert.NotNull(latest.ValueOrNull);
    Assert.Equal(WorkflowDefinition.FirstVersion, latest.ValueOrNull.WorkflowVersion);
    Assert.Equal("root-session-1", latest.ValueOrNull.ReviewerSessionId);
  }
}
