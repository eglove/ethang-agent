using System.Text.Json;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Roslyn.ACL;

/// <summary>The <c>Workflow</c> object a workflow script calls: every public member is a
///     checkpoint boundary, and every one takes an explicit id.
///     <para>THE ID IS THE CALL'S IDENTITY, so a duplicate id is refused here as well as at
///     validation: two calls sharing an id would make a replay's answer depend on which one ran
///     first, and a replay that answered the wrong call would silently skip real work.</para>
///     <para>THE OBJECT DECIDES NOTHING. It records what the script asked for and hands it to
///     <see cref="IWorkflowCallContext"/>, which is the host's replay engine. That is what lets
///     the engine be tested without compiling a script, and what keeps the script-facing surface
///     stable while the engine underneath changes.</para>
///     <para>IT IS SYNCHRONOUS ON PURPOSE. A script author writes top-to-bottom code; the
///     harness awaits what the script asks for. A script that had to await would be writing
///     async plumbing instead of the work.</para></summary>
/// <param name="context">The host's replay engine.</param>
/// <param name="ct">The run's cancellation token.</param>
public sealed class WorkflowScriptApi(IWorkflowCallContext context, CancellationToken ct)
{
  private readonly IWorkflowCallContext _context =
      context ?? throw new ArgumentNullException(nameof(context));
  private readonly CancellationToken _ct = ct;
  private readonly HashSet<string> _claimed = [with(StringComparer.Ordinal)];

  /// <summary>Runs <paramref name="body"/> as the step <paramref name="id"/>, answering the
  ///     value the journal holds for it or the value the body produced.
  ///     <para>ON A REPLAY THE BODY DOES NOT RUN. That is the whole contract: a step that already
  ///     succeeded returns its recorded value, so a resumed run does not repeat work it already
  ///     did.</para></summary>
  /// <typeparam name="T">The value's type.</typeparam>
  /// <param name="id">The call's id.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  public T Step<T>(string id, Func<T> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    string stepId = Claim(id);
    object? value = Run(() => _context.StepAsync(stepId, () => Task.FromResult<object?>(body()), _ct));
    return Convert<T>(value, stepId);
  }

  /// <summary>Runs <paramref name="body"/> as the step <paramref name="id"/>, handing it the
  ///     run's cancellation token so a body that waits can end when the run is cancelled.
  ///     <para>A STEP BODY IS THE ONE PLACE A WAIT CAN LIVE: the token fires when the run is
  ///     cancelled, so a wait that honors it ends with the run rather than outliving it. Pause
  ///     is not delivered here - it lands at the next call boundary, never mid-call.</para></summary>
  /// <typeparam name="T">The value's type.</typeparam>
  /// <param name="id">The call's id.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  public T Step<T>(string id, Func<CancellationToken, T> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    string stepId = Claim(id);
    object? value = Run(() => _context.StepAsync(stepId,
        () => Task.FromResult<object?>(body(_ct)), _ct));
    return Convert<T>(value, stepId);
  }

  /// <summary>The asynchronous form of <c>Step&lt;T&gt;</c> that hands the body the run's
  ///     cancellation token.</summary>
  /// <typeparam name="T">The value's type.</typeparam>
  /// <param name="id">The call's id.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  public T Step<T>(string id, Func<CancellationToken, Task<T>> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    string stepId = Claim(id);
    object? value = Run(() => _context.StepAsync(stepId,
        async () => await body(_ct).ConfigureAwait(false), _ct));
    return Convert<T>(value, stepId);
  }

  /// <summary>The asynchronous form of <c>Step&lt;T&gt;</c>, for a body that awaits.
  ///     <para>IT IS THE SAME CHECKPOINT. The script-facing surface stays synchronous - the
  ///     harness awaits what the script asked for - so a body that awaits simply returns its task
  ///     and this call waits for it.</para></summary>
  /// <typeparam name="T">The value's type.</typeparam>
  /// <param name="id">The call's id.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  public T Step<T>(string id, Func<Task<T>> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    string stepId = Claim(id);
    object? value = Run(() => _context.StepAsync(stepId,
        async () => await body().ConfigureAwait(false), _ct));
    return Convert<T>(value, stepId);
  }

  /// <summary>The void form of <c>Step&lt;T&gt;</c>.</summary>
  /// <param name="id">The call's id.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  public void Step(string id, Action body)
  {
    ArgumentNullException.ThrowIfNull(body);
    string stepId = Claim(id);
    _ = Run(() => _context.StepAsync(stepId, () =>
    {
      body();
      return Task.FromResult<object?>(null);
    }, _ct));
  }

  /// <summary>The asynchronous void form of <c>Step&lt;T&gt;</c>.</summary>
  /// <param name="id">The call's id.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  public void Step(string id, Func<Task> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    string stepId = Claim(id);
    _ = Run(() => _context.StepAsync(stepId, async () =>
    {
      await body().ConfigureAwait(false);
      return null;
    }, _ct));
  }

  /// <summary>The void form of <c>Step&lt;T&gt;</c> that hands the body the run's cancellation
  ///     token.</summary>
  /// <param name="id">The call's id.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  public void Step(string id, Action<CancellationToken> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    string stepId = Claim(id);
    _ = Run(() => _context.StepAsync(stepId, () =>
    {
      body(_ct);
      return Task.FromResult<object?>(null);
    }, _ct));
  }

  /// <summary>The asynchronous void form of <c>Step&lt;T&gt;</c> that hands the body the run's
  ///     cancellation token.</summary>
  /// <param name="id">The call's id.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  public void Step(string id, Func<CancellationToken, Task> body)
  {
    ArgumentNullException.ThrowIfNull(body);
    string stepId = Claim(id);
    _ = Run(() => _context.StepAsync(stepId, async () =>
    {
      await body(_ct).ConfigureAwait(false);
      return null;
    }, _ct));
  }

  /// <summary>Launches a harness session and answers its report.
  ///     <para>ON A REPLAY NO SECOND SESSION IS LAUNCHED. The report the first session produced
  ///     is what the journal holds, so a resumed run does not spend money twice on one step.
  ///     </para></summary>
  /// <param name="id">The call's id.</param>
  /// <param name="prompt">What the session is asked to do.</param>
  /// <param name="label">The cell label, or null for the step id.</param>
  /// <param name="model">The model to serve the session, or null to inherit the
  ///     workspace's stored choice in full.</param>
  public string Agent(string id, string prompt, string? label = null, string? model = null)
      => Agent(id, prompt, label, model is null ? null : ModelChoiceOf(model));

  /// <summary>Launches a harness session served by <paramref name="choice"/> and answers its
  ///     report: the same call with the whole model choice - the ordered model list, the
  ///     routing variant, the retention tier, effort, and the sampling knobs - stated
  ///     explicitly. A member the choice leaves unstated keeps the workspace's stored
  ///     choice.</summary>
  /// <param name="id">The call's id.</param>
  /// <param name="prompt">What the session is asked to do.</param>
  /// <param name="label">The cell label, or null for the step id.</param>
  /// <param name="choice">The model choice to serve the session, or null to inherit.</param>
  public string Agent(string id, string prompt, string? label, ModelChoice? choice)
  {
    string stepId = Claim(id);
    string report = _context.AgentAsync(stepId, prompt, label, choice, _ct).GetAwaiter().GetResult();
    return report;
  }

  /// <summary>The choice a bare model id names, refused when the id is blank.</summary>
  private static ModelChoice ModelChoiceOf(string model)
  {
    Result<ModelChoice> created = ModelChoice.Create(
        entries: [new ModelSelectionEntry(model)]);
    return created.IsSuccess
        ? created.Value
        : throw new InvalidOperationException(created.Error.Message);
  }

  /// <summary>Runs <paramref name="body"/> over <paramref name="items"/> concurrently and
  ///     answers the results in INPUT order.
  ///     <para>THE FIRST ITEM THAT FAILS FAILS THE RUN, after the items already in flight settle.
  ///     A fan-out that abandoned them would leave sessions running that nothing is waiting for.
  ///     </para></summary>
  /// <typeparam name="T">The item type.</typeparam>
  /// <typeparam name="TResult">The result type.</typeparam>
  /// <param name="id">The call's id.</param>
  /// <param name="items">The items to fan out over.</param>
  /// <param name="body">What each item does.</param>
  /// <param name="maxConcurrency">How many items may be in flight at once.</param>
  public IReadOnlyList<TResult> Parallel<T, TResult>(string id, IEnumerable<T> items,
      Func<T, int, Task<TResult>> body, int maxConcurrency)
  {
    string stepId = Claim(id);
    return Run(() => _context.ParallelAsync(stepId, items, body, maxConcurrency, _ct));
  }

  /// <summary>Runs <paramref name="body"/> over <paramref name="items"/> concurrently and
  ///     answers one outcome per item, in INPUT order, each carrying a value or its error.
  ///     <para>AN ITEM'S FAILURE IS CAPTURED, NOT PROPAGATED. Every item runs to completion or
  ///     failure and the fan-out itself completes, which is what a script wants when it intends
  ///     to report which items failed rather than abandon the batch.</para></summary>
  /// <typeparam name="T">The item type.</typeparam>
  /// <typeparam name="TResult">The result type.</typeparam>
  /// <param name="id">The call's id.</param>
  /// <param name="items">The items to fan out over.</param>
  /// <param name="body">What each item does.</param>
  /// <param name="maxConcurrency">How many items may be in flight at once.</param>
  public IReadOnlyList<WorkflowItemOutcome<TResult>> ParallelSettled<T, TResult>(string id,
      IEnumerable<T> items, Func<T, int, Task<TResult>> body, int maxConcurrency)
  {
    string stepId = Claim(id);
    return Run(() => _context.ParallelSettledAsync(stepId, items, body, maxConcurrency, _ct));
  }

  /// <summary>Reads the value an earlier step recorded, for use in a later step's body.
  ///     <para>IT IS NOT A CHECKPOINT: it reads a record that already exists, so it has nothing
  ///     to replay and takes no id of its own beyond the one it names.</para></summary>
  /// <typeparam name="T">The type the script expects.</typeparam>
  /// <param name="id">The call whose value to read.</param>
  public T Value<T>(string id) => _context.Value<T>(id);

  /// <summary>Publishes a progress line that reaches the run's record and the UI.</summary>
  /// <param name="message">The line.</param>
  public void Log(string message) => _context.Log(message);

  /// <summary>Fails the run with a named reason.</summary>
  /// <param name="reason">Why the run cannot continue.</param>
  public void Fail(string reason) => _context.Fail(reason);

  /// <summary>Takes <paramref name="id"/> as this call's identity, refusing a blank id and an
  ///     id another call already claimed.</summary>
  /// <param name="id">The id the script supplied.</param>
  private string Claim(string id)
  {
    string stepId = string.IsNullOrWhiteSpace(id)
        ? throw new InvalidOperationException(
            "every Workflow call needs an id; the id was blank.")
        : id.Trim();
    return _claimed.Add(stepId)
        ? stepId
        : throw new InvalidOperationException(
            $"the workflow call id '{stepId}' is used twice; an id names one call.");
  }

  /// <summary>Waits for the host's answer, unwrapping the aggregate a faulted task carries so
  ///     the script sees the failure the body raised rather than a wrapper.</summary>
  /// <param name="call">The host call to await.</param>
  private static T Run<T>(Func<Task<T>> call) =>
      call().GetAwaiter().GetResult();

  /// <summary>Projects a recorded value onto the type the script asked for.
  ///     <para>A RECORDED VALUE IS JSON, so it comes back as the projected shape rather than as
  ///     the type the script declared - the serializer cannot be handed a script-declared type
  ///     without pinning the submission assembly for the process lifetime. A value already of the
  ///     requested type passes through; anything else is read out of its JSON form.</para>
  ///     <para>A VALUE THAT CANNOT BE READ AS THE REQUESTED TYPE IS A NAMED FAILURE, not a
  ///     silent default: a step whose recorded value cannot be restored has lost work, and a
  ///     script that carried on with null would report success over it.</para></summary>
  /// <param name="value">The value the host answered with.</param>
  /// <param name="stepId">The call's id, for the failure message.</param>
  private static T Convert<T>(object? value, string stepId)
  {
    if (value is RecordedValue recorded)
    {
      try
      {
        return JsonSerializer.Deserialize<T>(recorded.Json)!;
      }
      catch (JsonException ex)
      {
        throw new InvalidOperationException(
            $"the value recorded for step '{stepId}' cannot be read back as {typeof(T).Name}: {ex.Message}",
            ex);
      }
    }

    return value is T typed ? typed : default!;
  }
}
