using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.Storage.ACL.Ef;
using eThangAgent.ToolDomain;
using eThangAgent.WorkflowDomain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace eThangAgent.Storage.ACL;

/// <summary>Workflow review persistence: one <c>workflow_reviews</c> row per review, bound to the
///     workspace given at construction.
///     <para>WORKSPACE ISOLATION IS BY OWNERSHIP, NOT BY A COLUMN. The table carries no
///     <c>workspace_id</c>: a review is a child of a workflow, and the workflow already carries
///     the workspace, so every read joins through <c>workflows</c> and a review of another
///     workspace's workflow is invisible - a create on one fails <c>WorkflowNotFound</c> rather
///     than leaking. A duplicated column would be a second copy of one fact that could disagree
///     with the first.</para>
///     <para>EXPECTED FAILURES FLOW AS <see cref="DomainError"/>S through <see cref="Result{T}"/>;
///     nothing here throws for an expected failure.</para>
///     <para>APPEND-ONLY: no update, no delete. A review is a historical fact about a version,
///     and revising one would rewrite history rather than record it.</para></summary>
public sealed class SqliteWorkflowReviewStore(AppDatabase database, string workspaceId)
    : IWorkflowReviewStore
{
  private readonly AppDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
  private readonly string _workspaceId = WorkspaceIdentity.Require(workspaceId);

  public async Task<Result<WorkflowReview>> CreateAsync(WorkflowReview review,
      CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(review);
    // The write-time gate: a record a caller assembled by hand is checked exactly as one built
    // through a factory is, and a refusal never reaches the database.
    Result<WorkflowReview> valid = review.Validate();
    if (!valid.IsSuccess)
    {
      return Result.Failure<WorkflowReview>(valid.Error);
    }

    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
      await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(ct);
#pragma warning restore CA2007
      if (!await WorkflowExistsAsync(context, review.WorkflowId, ct).ConfigureAwait(false))
      {
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return Result.Failure<WorkflowReview>(NotFound(review.WorkflowId));
      }

      WorkflowReviewRow row = new()
      {
        WorkflowId = review.WorkflowId,
        WorkflowVersion = review.WorkflowVersion,
        Verdict = WorkflowReviewVerdictCodec.Encode(review.Verdict),
        // Validate() refuses a review with no provenance, so the session id is present here.
        ReviewerSessionId = review.ReviewerSessionId!,
        ReviewerModel = review.ReviewerModel,
        RequirementCoverage = review.Scores.RequirementCoverage,
        Testability = review.Scores.Testability,
        BlastRadius = review.Scores.BlastRadius,
        StepDesign = review.Scores.StepDesign,
        FindingsJson = SerializeFindings(review.Findings),
        Notes = review.Notes,
        CreatedAt = review.CreatedAt,
      };
      _ = context.WorkflowReviews.Add(row);
      _ = await context.SaveChangesAsync(ct).ConfigureAwait(false);
      await transaction.CommitAsync(ct).ConfigureAwait(false);
      return Result.Success(valid.Value with { Id = row.Id });
    }
    catch (SqliteException ex)
    {
      return Result.Failure<WorkflowReview>(Unavailable(ex));
    }
    catch (DbUpdateException ex)
    {
      return Result.Failure<WorkflowReview>(Unavailable(ex));
    }
  }

  public async Task<Result<IReadOnlyList<WorkflowReview>>> ListForWorkflowAsync(int workflowId,
      CancellationToken ct = default)
  {
    try
    {
      // Named decision (CA2007): 'await using' cannot carry ConfigureAwait.
#pragma warning disable CA2007
      await using AppDbContext context = _database.CreateDbContext();
#pragma warning restore CA2007
      // The join is what enforces workspace isolation: a review is visible only through a
      // workflow this workspace owns, because the table carries no workspace column of its own.
      string workspace = _workspaceId;
      List<WorkflowReviewRow> rows = await context.WorkflowReviews
          .AsNoTracking()
          .Where(row => row.WorkflowId == workflowId && row.Workflow.WorkspaceId == workspace)
          .OrderBy(row => row.Id)
          .ToListAsync(ct).ConfigureAwait(false);
      List<WorkflowReview> reviews = [];
      foreach (WorkflowReviewRow row in rows)
      {
        if (!TryMap(row, out WorkflowReview? review, out string? reason))
        {
          return Result.Failure<IReadOnlyList<WorkflowReview>>(Corrupt(workflowId, reason));
        }

        reviews.Add(review);
      }

      return Result.Success<IReadOnlyList<WorkflowReview>>(reviews);
    }
    catch (SqliteException ex)
    {
      return Result.Failure<IReadOnlyList<WorkflowReview>>(Unavailable(ex));
    }
  }

  public async Task<Result<WorkflowReview?>> LatestForWorkflowAsync(int workflowId,
      CancellationToken ct = default)
  {
    Result<IReadOnlyList<WorkflowReview>> listed = await ListForWorkflowAsync(workflowId, ct)
        .ConfigureAwait(false);
    return listed.IsSuccess
        ? Result.Success(LastOrNull(listed.Value))
        : Result.Failure<WorkflowReview?>(listed.Error);
  }

  /// <summary>The newest review in a creation-ordered list, or null when there is none.</summary>
  private static WorkflowReview? LastOrNull(IReadOnlyList<WorkflowReview> reviews) =>
      reviews.Count == 0 ? null : reviews[^1];

  /// <summary>Materializes one row.
  ///     <para>A ROW THAT CANNOT BE MATERIALIZED IS REPORTED BY ITS REASON rather than silently
  ///     skipped: a review the caller cannot see is a verdict it would then guess about, and
  ///     guessing is what the record exists to end.</para></summary>
  private static bool TryMap(WorkflowReviewRow row,
      [NotNullWhen(true)] out WorkflowReview? review, [NotNullWhen(false)] out string? reason)
  {
    Result<WorkflowReviewVerdict> decoded = WorkflowReviewVerdictCodec.Decode(row.Verdict);
    if (!decoded.IsSuccess)
    {
      review = null;
      reason = $"review #{row.Id}: {decoded.Error.Message}";
      return false;
    }

    if (!TryReadFindings(row.FindingsJson, out List<WorkflowReviewFinding>? findings,
        out string? findingReason))
    {
      review = null;
      reason = $"review #{row.Id}: {findingReason}";
      return false;
    }

    review = new WorkflowReview(
        row.Id,
        row.WorkflowId,
        row.WorkflowVersion,
        decoded.Value,
        row.ReviewerSessionId,
        row.ReviewerModel,
        new WorkflowReviewScores(row.RequirementCoverage, row.Testability, row.BlastRadius,
            row.StepDesign),
        findings,
        row.Notes,
        row.CreatedAt);
    reason = null;
    return true;
  }

  /// <summary>Reads the findings array. A payload that is not a JSON array of finding objects is
  ///     a NAMED reason, never an empty list: an unreadable findings array is exactly the case
  ///     where a fix session would be told 'the reviewer denied' with no notes.</summary>
  private static bool TryReadFindings(string payload,
      [NotNullWhen(true)] out List<WorkflowReviewFinding>? findings,
      [NotNullWhen(false)] out string? reason)
  {
    findings = null;
    try
    {
      List<WorkflowReviewFinding>? parsed = JsonSerializer.Deserialize<List<WorkflowReviewFinding>>(payload);
      if (parsed is null)
      {
        reason = "the findings payload deserialized to null.";
        return false;
      }

      findings = parsed;
      reason = null;
      return true;
    }
    catch (JsonException ex)
    {
      reason = $"the findings payload is not readable JSON: {ex.Message}";
      return false;
    }
  }

  private static string SerializeFindings(IReadOnlyList<WorkflowReviewFinding> findings) =>
      JsonSerializer.Serialize(findings);

  private async Task<bool> WorkflowExistsAsync(AppDbContext context, int workflowId, CancellationToken ct)
  {
    string workspace = _workspaceId;
    return await context.Workflows
        .AsNoTracking()
        .AnyAsync(row => row.Id == workflowId && row.WorkspaceId == workspace, ct).ConfigureAwait(false);
  }

  private static DomainError NotFound(int workflowId) => new("WorkflowNotFound",
      $"workflow #{workflowId} was not found in this workspace, so it cannot be reviewed.");

  private static DomainError Corrupt(int workflowId, string reason) => new("CorruptReviewRow",
      $"a review of workflow #{workflowId} could not be read: {reason}");

  private static DomainError Unavailable(Exception ex) => new("StorageUnavailable",
      $"the workflow review store could not complete the operation: {ex.Message}");
}
