using eThangAgent.ModelDomain;

namespace eThangAgent.Roslyn.ACL;

/// <summary>What one call of a workflow script asks the harness to do.
///     <para>IT IS A REQUEST, NOT A DECISION. The <c>Workflow</c> object a script calls records
///     what the script asked for and hands it here; whether that call replays from the journal,
///     runs for real, launches a session, or fails the run is the host's answer. Keeping the two
///     apart is what lets the replay engine be tested without compiling anything.</para>
///     <para>EVERY CALL CARRIES ITS ID. The id is the call's identity in the journal, so a call
///     that cannot name itself cannot be replayed.</para></summary>
public interface IWorkflowCallContext
{
  /// <summary>Runs <paramref name="body"/> as the step <paramref name="stepId"/>, answering the
  ///     value the journal holds for it or the value the body produced.
  ///     <para>A REPLAYED VALUE COMES BACK WRAPPED IN <see cref="RecordedValue"/>, because it is
  ///     JSON rather than the object the body would have produced. A live value crosses unwrapped.
  ///     The two must stay distinguishable: the serializer may never be handed a script-declared
  ///     type, so a recorded value can only be read back through its JSON form.</para></summary>
  /// <param name="stepId">The call's id, as the script spells it.</param>
  /// <param name="body">What the call does when it does not replay.</param>
  /// <param name="ct">Cancellation.</param>
  Task<object?> StepAsync(string stepId, Func<Task<object?>> body, CancellationToken ct);

  /// <summary>Launches the session <paramref name="stepId"/> names and answers its report, or
  ///     the report the journal holds for it.
  ///     <para>A REPLAYED REPORT COMES BACK WRAPPED IN <see cref="RecordedValue"/>.</para></summary>
  /// <param name="stepId">The call's id.</param>
  /// <param name="prompt">What the session is asked to do.</param>
  /// <param name="label">The cell label, or null for the step id.</param>
  /// <param name="choice">The model choice to serve the session, or null to inherit the
  ///     workspace's stored choice in full.</param>
  /// <param name="ct">Cancellation.</param>
  Task<string> AgentAsync(string stepId, string prompt, string? label, ModelChoice? choice,
      CancellationToken ct);

  /// <summary>Runs <paramref name="body"/> over <paramref name="items"/> concurrently, failing
  ///     the run on the first item that fails after the in-flight items settle.</summary>
  /// <typeparam name="T">The item type.</typeparam>
  /// <typeparam name="TResult">The result type.</typeparam>
  /// <param name="stepId">The call's id.</param>
  /// <param name="items">The items to fan out over.</param>
  /// <param name="body">What each item does.</param>
  /// <param name="maxConcurrency">How many items may be in flight at once.</param>
  /// <param name="ct">Cancellation.</param>
  Task<IReadOnlyList<TResult>> ParallelAsync<T, TResult>(string stepId, IEnumerable<T> items,
      Func<T, int, Task<TResult>> body, int maxConcurrency, CancellationToken ct);

  /// <summary>Runs <paramref name="body"/> over <paramref name="items"/> concurrently, capturing
  ///     each item's failure as that item's outcome.</summary>
  /// <typeparam name="T">The item type.</typeparam>
  /// <typeparam name="TResult">The result type.</typeparam>
  /// <param name="stepId">The call's id.</param>
  /// <param name="items">The items to fan out over.</param>
  /// <param name="body">What each item does.</param>
  /// <param name="maxConcurrency">How many items may be in flight at once.</param>
  /// <param name="ct">Cancellation.</param>
  Task<IReadOnlyList<WorkflowItemOutcome<TResult>>> ParallelSettledAsync<T, TResult>(string stepId,
      IEnumerable<T> items, Func<T, int, Task<TResult>> body, int maxConcurrency, CancellationToken ct);

  /// <summary>Reads the value an earlier call recorded.</summary>
  /// <typeparam name="T">The type the script expects.</typeparam>
  /// <param name="stepId">The call whose value to read.</param>
  T Value<T>(string stepId);

  /// <summary>Publishes a progress line for the run.</summary>
  /// <param name="message">The line.</param>
  void Log(string message);

  /// <summary>Fails the run with <paramref name="reason"/>.</summary>
  /// <param name="reason">Why the run cannot continue.</param>
  void Fail(string reason);
}
