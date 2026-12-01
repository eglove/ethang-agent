using eThangAgent.SharedKernel;

namespace eThangAgent.PlanDomain;

/// <summary>
/// Application service over <see cref="IPlanStore"/>: builds plans, applies aggregate
/// mutations, stamps <c>UpdatedAt</c>, and CAS-saves with the caller's expectedVersion.
/// Aggregate <see cref="PlanInputException"/>s map to the InvalidTransition DomainError;
/// store failures (PlanNotFound, VersionConflict) pass through verbatim. Events are raised
/// in-process on success and never persisted.
/// </summary>
public sealed class PlanService(IPlanStore store)
{
  // Action<T> events are mandated by the plan's public contract; CA1003's
  // EventHandler<TEventArgs> preference would change the advertised API shape.
#pragma warning disable CA1003
  public event Action<PlanCreated>? Created;
  public event Action<PlanStepChanged>? StepChanged;
  public event Action<PlanStatusChanged>? StatusChanged;
  public event Action<PlanStarted>? Started;
#pragma warning restore CA1003

  public async Task<Result<Plan>> CreateAsync(string title, string goal, string sessionId,
    IReadOnlyList<(string Title, string? Detail)>? steps, DateTimeOffset now,
    CancellationToken ct = default)
  {
    Plan plan;
    try
    {
      plan = Plan.New(title, goal, sessionId, now);
      foreach ((string stepTitle, string? stepDetail) in steps ?? [])
      {
        plan = plan.AddStep(stepTitle, stepDetail);
      }
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> created = await store.CreateAsync(plan, ct).ConfigureAwait(false);
    if (created.IsSuccess)
    {
      Created?.Invoke(new PlanCreated(created.Value.Id, created.Value.SessionId, now));
    }

    return created;
  }

  public Task<Result<Plan>> GetAsync(int id, CancellationToken ct = default) => store.GetAsync(id, ct);

  public Task<Result<PlanCatalog>> ListAsync(PlanStatus? status, CancellationToken ct = default) =>
    store.ListAsync(status, ct);

  public async Task<Result<Plan>> AddStepAsync(int id, string title, string? detail,
    int expectedVersion, DateTimeOffset now, CancellationToken ct = default)
  {
    Result<Plan> loaded = await store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return loaded;
    }

    Plan mutated;
    try
    {
      mutated = loaded.Value.AddStep(title, detail);
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> saved = await store.SaveAsync(mutated with { UpdatedAt = now }, expectedVersion, ct).ConfigureAwait(false);
    if (saved.IsSuccess)
    {
      StepChanged?.Invoke(new PlanStepChanged(id, saved.Value.Steps.Count, "added", now));
    }

    return saved;
  }

  /// <summary>Inserts a step at <paramref name="position"/>, renumbering the tail. The
  ///     step-change event names the inserted position, so a reader sees where it landed.</summary>
  public async Task<Result<Plan>> InsertStepAsync(int id, int position, string title, string? detail,
    int expectedVersion, DateTimeOffset now, CancellationToken ct = default)
  {
    Result<Plan> loaded = await store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return loaded;
    }

    Plan mutated;
    try
    {
      mutated = loaded.Value.InsertStep(position, title, detail);
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> saved = await store.SaveAsync(mutated with { UpdatedAt = now }, expectedVersion, ct).ConfigureAwait(false);
    if (saved.IsSuccess)
    {
      StepChanged?.Invoke(new PlanStepChanged(id, position, "added", now));
    }

    return saved;
  }

  /// <summary>Moves the step at <paramref name="from"/> to <paramref name="to"/>, renumbering
  ///     everything between them. The step-change event names the ORIGIN, because that is the
  ///     position whose content moved.</summary>
  public async Task<Result<Plan>> MoveStepAsync(int id, int from, int to, int expectedVersion,
    DateTimeOffset now, CancellationToken ct = default)
  {
    Result<Plan> loaded = await store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return loaded;
    }

    Plan mutated;
    try
    {
      mutated = loaded.Value.MoveStep(from, to);
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> saved = await store.SaveAsync(mutated with { UpdatedAt = now }, expectedVersion, ct).ConfigureAwait(false);
    if (saved.IsSuccess)
    {
      StepChanged?.Invoke(new PlanStepChanged(id, from, "moved", now));
    }

    return saved;
  }

  public async Task<Result<Plan>> UpdateStepAsync(int id, int position, Func<PlanStep, PlanStep> mutate,
    int expectedVersion, DateTimeOffset now, CancellationToken ct = default)
  {
    Result<Plan> loaded = await store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return loaded;
    }

    Plan mutated;
    try
    {
      mutated = loaded.Value.UpdateStep(position, mutate);
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> saved = await store.SaveAsync(mutated with { UpdatedAt = now }, expectedVersion, ct).ConfigureAwait(false);
    if (saved.IsSuccess)
    {
      StepChanged?.Invoke(new PlanStepChanged(id, position, "updated", now));
    }

    return saved;
  }

  /// <summary>Records the session launched to work one step, under the same compare-and-swap
  ///     every other mutation uses. The caller re-reads and retries on a conflict: two launches
  ///     landing at once is the ordinary case when a plan's steps are independent.</summary>
  /// <param name="id">The plan id.</param>
  /// <param name="position">The 1-based step position.</param>
  /// <param name="sessionId">The session the harness launched.</param>
  /// <param name="expectedVersion">The version the caller loaded.</param>
  /// <param name="now">The clock.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<Plan>> ClaimStepAsync(int id, int position, string sessionId,
    int expectedVersion, DateTimeOffset now, CancellationToken ct = default)
  {
    Result<Plan> loaded = await store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return loaded;
    }

    Plan mutated;
    try
    {
      mutated = loaded.Value.ClaimStep(position, sessionId, now);
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> saved = await store.SaveAsync(mutated, expectedVersion, ct).ConfigureAwait(false);
    if (saved.IsSuccess)
    {
      StepChanged?.Invoke(new PlanStepChanged(id, position, "claimed", now));
    }

    return saved;
  }

  public async Task<Result<Plan>> RemoveStepAsync(int id, int position, int expectedVersion,
    DateTimeOffset now, CancellationToken ct = default)
  {
    Result<Plan> loaded = await store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return loaded;
    }

    Plan mutated;
    try
    {
      mutated = loaded.Value.RemoveStep(position);
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> saved = await store.SaveAsync(mutated with { UpdatedAt = now }, expectedVersion, ct).ConfigureAwait(false);
    if (saved.IsSuccess)
    {
      StepChanged?.Invoke(new PlanStepChanged(id, position, "removed", now));
    }

    return saved;
  }

  /// <summary>Starts the plan: the act that hands the work to the harness, which launches a
  ///     session per step from here on.
  ///     <para>STARTING IS A CLAIM, so it is gated like one. A plan with no steps has nothing to
  ///     launch, and a plan that is not Active is frozen - both are refused by name rather than
  ///     recorded as a start that can never produce a session.</para></summary>
  /// <param name="id">The plan to start.</param>
  /// <param name="expectedVersion">The version the caller loaded.</param>
  /// <param name="now">The clock.</param>
  /// <param name="ct">Cancellation.</param>
  public async Task<Result<Plan>> StartAsync(int id, int expectedVersion, DateTimeOffset now,
    CancellationToken ct = default)
  {
    Result<Plan> loaded = await store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return loaded;
    }

    if (loaded.Value.Steps.Count == 0)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition",
          $"plan #{id} has no steps, so starting it would launch nothing; add a step first."));
    }

    Plan mutated;
    try
    {
      mutated = loaded.Value.Start(now);
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> saved = await store.SaveAsync(mutated, expectedVersion, ct).ConfigureAwait(false);
    if (saved.IsSuccess)
    {
      Started?.Invoke(new PlanStarted(id, now));
    }

    return saved;
  }

  /// <summary>Transitions the plan and returns the saved record. The former
  ///     linked-todo cleanup is gone with the todo list itself (issue #310), so this is
  ///     a plain load-mutate-save - there is no second store to reconcile.</summary>
  public async Task<Result<Plan>> SetStatusAsync(int id, PlanStatus target, int expectedVersion,
    DateTimeOffset now, CancellationToken ct = default)
  {
    Result<Plan> loaded = await store.GetAsync(id, ct).ConfigureAwait(false);
    if (!loaded.IsSuccess)
    {
      return loaded;
    }

    Plan current = loaded.Value;
    Plan mutated;
    try
    {
      mutated = current.SetStatus(target, now);
    }
    catch (PlanInputException ex)
    {
      return Result.Failure<Plan>(new DomainError("InvalidTransition", ex.Message));
    }

    Result<Plan> saved = await store.SaveAsync(mutated with { UpdatedAt = now }, expectedVersion, ct).ConfigureAwait(false);
    if (saved.IsSuccess)
    {
      StatusChanged?.Invoke(new PlanStatusChanged(id, current.Status, target, now));
    }

    return saved;
  }
}
