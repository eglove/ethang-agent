using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain;

/// <summary>Persistence port for workflow reviews.
///     <para>THE SAME PORT/ADAPTER SPLIT AND ERROR DISCIPLINE AS <see cref="IWorkflowStore"/>:
///     implementations bind to a workspace at construction, never workspace-parameterized per
///     call, and expected failures flow as <see cref="DomainError"/>s through
///     <see cref="Result{T}"/> - never exceptions. An unknown workflow is
///     <c>WorkflowNotFound</c>.</para>
///     <para>APPEND-ONLY BY CONSTRUCTION: there is no update and no delete. A review is a
///     historical fact about a version of a workflow, and revising one would rewrite history
///     rather than record it.</para></summary>
public interface IWorkflowReviewStore
{
  /// <summary>Persists <paramref name="review"/> and returns it with the store-assigned id.
  ///     <para>REFUSED when the workflow does not exist in this workspace
  ///     (<c>WorkflowNotFound</c>): a typed refusal names the real problem instead of surfacing
  ///     a constraint violation as a storage fault.</para></summary>
  /// <param name="review">The review to save.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowReview>> CreateAsync(WorkflowReview review, CancellationToken ct = default);

  /// <summary>Lists a workflow's reviews in CREATION ORDER, each carrying the version it judged
  ///     so a caller can tell a current verdict from a stale one.
  ///     <para>An unknown workflow id is NOT a failure here: 'this workflow has no reviews' and
  ///     'this workflow does not exist' are the same answer to the question asked, and a listing
  ///     that failed would make a caller distinguish them for no reason.</para></summary>
  /// <param name="workflowId">The workflow id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<IReadOnlyList<WorkflowReview>>> ListForWorkflowAsync(int workflowId,
      CancellationToken ct = default);

  /// <summary>The newest review of a workflow, or null when it has none.</summary>
  /// <param name="workflowId">The workflow id.</param>
  /// <param name="ct">Cancellation.</param>
  Task<Result<WorkflowReview?>> LatestForWorkflowAsync(int workflowId, CancellationToken ct = default);
}
