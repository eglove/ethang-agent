using eThangAgent.SharedKernel;

namespace eThangAgent.WorkflowDomain.Tests;

/// <summary>A YAML validator that answers from a script rather than parsing anything.
///     <para>IT RECORDS EVERY DOCUMENT IT WAS ASKED ABOUT, because the provider's central promise
///     is that validation happens BEFORE a save - and a promise about ordering is only observable
///     in the order the calls were made.</para></summary>
internal sealed class FakeWorkflowYamlValidator : IWorkflowYamlValidator
{
  private readonly List<string> _asked = [];

  /// <summary>The report every call answers with.</summary>
  public WorkflowValidationReport Report { get; set; } =
      WorkflowValidationReport.Valid(new WorkflowShape("probe",
          [new WorkflowNode("only", "SetVariable", 1, string.Empty, true)]));

  /// <summary>A fault in the call itself, or null when the call answers with a report.</summary>
  public DomainError? Error { get; set; }

  /// <summary>Every document the provider asked about, in order.</summary>
  public IReadOnlyList<string> Asked => _asked;

  public Result<WorkflowValidationReport> Validate(string yaml)
  {
    _asked.Add(yaml ?? string.Empty);
    return Error is not null
        ? Result.Failure<WorkflowValidationReport>(Error)
        : Result.Success(Report);
  }
}

/// <summary>A graph runner that records what it was asked to do and answers from a script.
///     <para>IT REFUSES NOTHING UNLESS TOLD TO, because the provider's subject is what it does
///     around the runner - create the run, read the status back, render it - not what the runner
///     itself decides.</para></summary>
internal sealed class FakeWorkflowGraphRunner : IWorkflowGraphRunner
{
  private readonly List<string> _calls = [];

  /// <summary>The refusal every command answers with, or null when they succeed.</summary>
  public DomainError? Error { get; set; }

  /// <summary>What each command was called with, as the command name and the run id.</summary>
  public IReadOnlyList<string> Calls => _calls;

  public Task<Result<bool>> StartAsync(int runId, CancellationToken ct = default) =>
      Record("start", runId, ct);

  public Task<Result<bool>> ResumeAsync(int runId, CancellationToken ct = default) =>
      Record("resume", runId, ct);

  public Task<Result<bool>> PauseAsync(int runId, CancellationToken ct = default) =>
      Record("pause", runId, ct);

  public Task<Result<bool>> CancelAsync(int runId, CancellationToken ct = default) =>
      Record("cancel", runId, ct);

  public async IAsyncEnumerable<WorkflowGraphEvent> EventsAsync(int runId,
      [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
  {
    _ = runId;
    _ = ct;
    await Task.CompletedTask.ConfigureAwait(false);
    yield break;
  }

  private Task<Result<bool>> Record(string command, int runId, CancellationToken ct)
  {
    _ = ct;
    _calls.Add($"{command} {runId}");
    return Task.FromResult(Error is not null ? Result.Failure<bool>(Error) : Result.Success(true));
  }
}

/// <summary>An in-memory review store: it assigns ids and refuses a review naming a workflow it
///     does not know, which is the whole of the port's contract.</summary>
internal sealed class FakeWorkflowReviewStore : IWorkflowReviewStore
{
  private readonly List<WorkflowReview> _reviews = [];
  private int _next = 1;

  /// <summary>The workflow ids this store believes exist.</summary>
  public HashSet<int> KnownWorkflows { get; } = [];

  /// <summary>Every review the store holds, in creation order.</summary>
  public IReadOnlyList<WorkflowReview> Reviews => _reviews;

  public Task<Result<WorkflowReview>> CreateAsync(WorkflowReview review, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(review);
    _ = ct;
    if (!KnownWorkflows.Contains(review.WorkflowId))
    {
      return Task.FromResult(Result.Failure<WorkflowReview>(new DomainError("WorkflowNotFound",
          $"no workflow #{review.WorkflowId} in this workspace.")));
    }

    WorkflowReview saved = review with { Id = _next++ };
    _reviews.Add(saved);
    return Task.FromResult(Result.Success(saved));
  }

  public Task<Result<IReadOnlyList<WorkflowReview>>> ListForWorkflowAsync(int workflowId,
      CancellationToken ct = default)
  {
    _ = ct;
    return Task.FromResult(Result.Success<IReadOnlyList<WorkflowReview>>(
        [.. _reviews.Where(review => review.WorkflowId == workflowId)]));
  }

  public Task<Result<WorkflowReview?>> LatestForWorkflowAsync(int workflowId,
      CancellationToken ct = default)
  {
    _ = ct;
    return Task.FromResult(Result.Success(
        _reviews.LastOrDefault(review => review.WorkflowId == workflowId)));
  }
}
