using eThangAgent.SharedKernel;
using eThangAgent.TestSupport;
using eThangAgent.WorkflowDomain;

namespace eThangAgent.Storage.ACL.Tests;

/// <summary>The workflow review store, against a real SQLite file.
///     <para>EVERY CASE ASSERTS A FACT A CALLER DEPENDS ON: the write-time gate refusing before
///     the database, the workspace boundary enforced by the join rather than a column, the
///     creation order a caller reads a current verdict from, and the append-only shape.</para>
///     </summary>
public sealed class SqliteWorkflowReviewStoreTests : IDisposable
{
  private const string Workspace = "C:\\ws\\alpha";
  private const string OtherWorkspace = "C:\\ws\\beta";
  private const string Yaml = "kind: Workflow\nname: probe\n";

  private readonly string _dbPath = TemplateDatabase.Copy();
  private readonly AppDatabase _database;
  private readonly SqliteWorkflowStore _workflows;
  private readonly SqliteWorkflowReviewStore _reviews;

  public SqliteWorkflowReviewStoreTests()
  {
    _database = new AppDatabase(_dbPath);
    _workflows = new SqliteWorkflowStore(_database, Workspace);
    _reviews = new SqliteWorkflowReviewStore(_database, Workspace);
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

  private static T Must<T>(Result<T> result)
  {
    Assert.True(result.IsSuccess, result.Error?.Message ?? "expected success");
    return result.Value;
  }

  private async Task<int> SeedWorkflowAsync()
  {
    WorkflowDefinition created = Must(await _workflows.CreateAsync(
        WorkflowDefinition.New("probe", Yaml, null, null, null, DateTimeOffset.UtcNow),
        TestContext.Current.CancellationToken).ConfigureAwait(true));
    return created.Id;
  }

  private static WorkflowReview Draft(int workflowId, WorkflowReviewVerdict verdict,
      IReadOnlyList<WorkflowReviewFinding>? findings = null) =>
      new(0, workflowId, 1, verdict, "session-1", "model-1", new WorkflowReviewScores(4, 3, 2, 5),
          findings ?? [], "notes", DateTimeOffset.UtcNow);

  private static WorkflowReviewFinding Cited(string text, string citation)
  {
    Result<WorkflowReviewFinding> finding = WorkflowReviewFinding.Create(text, citation);
    Assert.True(finding.IsSuccess, finding.Error?.Message ?? "expected a well-formed finding");
    return finding.Value;
  }

  [Fact]
  public async Task Create_AssignsAnId_AndRoundTripsEveryField()
  {
    int workflowId = await SeedWorkflowAsync();
    WorkflowReview draft = Draft(workflowId, WorkflowReviewVerdict.ApproveWithConditions,
        [Cited("the graph is unclear", "node_3")]);

    WorkflowReview saved = Must(await _reviews.CreateAsync(draft,
        TestContext.Current.CancellationToken));

    Assert.True(saved.Id > 0);
    WorkflowReview back = Assert.Single(Must(await _reviews.ListForWorkflowAsync(workflowId,
        TestContext.Current.CancellationToken)));
    Assert.Equal(saved.Id, back.Id);
    Assert.Equal(workflowId, back.WorkflowId);
    Assert.Equal(1, back.WorkflowVersion);
    Assert.Equal(WorkflowReviewVerdict.ApproveWithConditions, back.Verdict);
    Assert.Equal("session-1", back.ReviewerSessionId);
    Assert.Equal("model-1", back.ReviewerModel);
    Assert.Equal(4, back.Scores.RequirementCoverage);
    Assert.Equal(5, back.Scores.StepDesign);
    Assert.Equal("the graph is unclear", Assert.Single(back.Findings).Text);
    Assert.Equal("node_3", Assert.Single(back.Findings).Citation);
    Assert.Equal("notes", back.Notes);
  }

  /// <summary>The write-time gate runs BEFORE the database, so an uncited finding never becomes
  ///     a row a later reader would have to defend against.</summary>
  [Fact]
  public async Task Create_OfAnUncitedFinding_IsRefused_AndWritesNothing()
  {
    int workflowId = await SeedWorkflowAsync();
    WorkflowReview draft = Draft(workflowId, WorkflowReviewVerdict.Deny,
        [new WorkflowReviewFinding("the graph is unclear", " ")]);

    Result<WorkflowReview> refused = await _reviews.CreateAsync(draft,
        TestContext.Current.CancellationToken);

    Assert.False(refused.IsSuccess);
    Assert.Equal("UncitedFinding", refused.Error.Code);
    Assert.Empty(Must(await _reviews.ListForWorkflowAsync(workflowId,
        TestContext.Current.CancellationToken)));
  }

  [Fact]
  public async Task Create_OfAnUnknownWorkflow_FailsWorkflowNotFound()
  {
    Result<WorkflowReview> refused = await _reviews.CreateAsync(
        Draft(99, WorkflowReviewVerdict.Approve), TestContext.Current.CancellationToken);

    Assert.False(refused.IsSuccess);
    Assert.Equal("WorkflowNotFound", refused.Error.Code);
  }

  /// <summary>Workspace isolation is the join's, not a column's: another workspace's review is
  ///     invisible and uncreatable rather than leaked.</summary>
  [Fact]
  public async Task AnotherWorkspacesReview_IsInvisible_AndUncreatable()
  {
    int workflowId = await SeedWorkflowAsync();
    _ = Must(await _reviews.CreateAsync(Draft(workflowId, WorkflowReviewVerdict.Approve),
        TestContext.Current.CancellationToken));
    SqliteWorkflowReviewStore other = new(_database, OtherWorkspace);

    Assert.Empty(Must(await other.ListForWorkflowAsync(workflowId,
        TestContext.Current.CancellationToken)));
    Result<WorkflowReview> refused = await other.CreateAsync(
        Draft(workflowId, WorkflowReviewVerdict.Approve), TestContext.Current.CancellationToken);
    Assert.False(refused.IsSuccess);
    Assert.Equal("WorkflowNotFound", refused.Error.Code);
  }

  [Fact]
  public async Task ListForWorkflow_IsInCreationOrder_AndLatestIsTheNewest()
  {
    int workflowId = await SeedWorkflowAsync();
    _ = Must(await _reviews.CreateAsync(Draft(workflowId, WorkflowReviewVerdict.Deny),
        TestContext.Current.CancellationToken));
    _ = Must(await _reviews.CreateAsync(Draft(workflowId, WorkflowReviewVerdict.Approve),
        TestContext.Current.CancellationToken));

    IReadOnlyList<WorkflowReview> listed = Must(await _reviews.ListForWorkflowAsync(workflowId,
        TestContext.Current.CancellationToken));
    Assert.Equal([WorkflowReviewVerdict.Deny, WorkflowReviewVerdict.Approve],
        [.. listed.Select(review => review.Verdict)]);
    WorkflowReview? latest = Must(await _reviews.LatestForWorkflowAsync(workflowId,
        TestContext.Current.CancellationToken));
    Assert.NotNull(latest);
    Assert.Equal(WorkflowReviewVerdict.Approve, latest.Verdict);
  }

  [Fact]
  public async Task LatestForWorkflow_WithNoReviews_IsNull()
  {
    int workflowId = await SeedWorkflowAsync();

    Assert.Null(Must(await _reviews.LatestForWorkflowAsync(workflowId,
        TestContext.Current.CancellationToken)));
  }

  [Fact]
  public async Task ListForWorkflow_OfAnUnknownWorkflow_IsEmpty()
  {
    Assert.Empty(Must(await _reviews.ListForWorkflowAsync(404,
        TestContext.Current.CancellationToken)));
  }

  /// <summary>A review survives the workflow it judged being deleted only as long as the
  ///     workflow does: the row names its parent, so the delete takes the reviews with it.
  ///     </summary>
  [Fact]
  public async Task DeletingTheWorkflow_RemovesItsReviews()
  {
    int workflowId = await SeedWorkflowAsync();
    _ = Must(await _reviews.CreateAsync(Draft(workflowId, WorkflowReviewVerdict.Approve),
        TestContext.Current.CancellationToken));

    _ = Must(await _workflows.DeleteAsync(workflowId, TestContext.Current.CancellationToken));

    Assert.Empty(Must(await _reviews.ListForWorkflowAsync(workflowId,
        TestContext.Current.CancellationToken)));
  }
}
