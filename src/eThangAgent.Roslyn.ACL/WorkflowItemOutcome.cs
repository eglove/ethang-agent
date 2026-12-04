namespace eThangAgent.Roslyn.ACL;

/// <summary>What one item of a <c>ParallelSettled</c> fan-out produced: either its value or the
///     error that stopped it.
///     <para>IT IS THE ITEM'S OUTCOME, NOT A FAILED STEP. A fan-out that captures failures
///     completes, so the error travels as data the script can read and act on - which is the
///     whole difference between <c>ParallelSettled</c> and <c>Parallel</c>.</para>
///     <para>IT CARRIES THE ITEM'S INDEX, because the result list is in input order and a script
///     that reports which item failed needs to say which one it was.</para></summary>
/// <param name="Index">The item's position in the input sequence.</param>
/// <param name="Value">The item's value, or default when it failed.</param>
/// <param name="Error">Why the item failed, or null when it produced a value.</param>
public sealed record WorkflowItemOutcome<T>(int Index, T? Value, string? Error)
{
  /// <summary>True when the item produced a value.</summary>
  public bool IsSuccess => Error is null;
}

/// <summary>Builders for <see cref="WorkflowItemOutcome{T}"/>, which cannot carry its own static
///     factories without each call site naming the type twice.</summary>
public static class WorkflowItemOutcomes
{
  /// <summary>Builds a successful outcome.</summary>
  /// <typeparam name="T">The item's value type.</typeparam>
  /// <param name="index">The item's position.</param>
  /// <param name="value">The item's value.</param>
  public static WorkflowItemOutcome<T> Success<T>(int index, T value) => new(index, value, null);

  /// <summary>Builds a failed outcome.</summary>
  /// <typeparam name="T">The item's value type.</typeparam>
  /// <param name="index">The item's position.</param>
  /// <param name="error">Why it failed.</param>
  public static WorkflowItemOutcome<T> Failure<T>(int index, string error) =>
      new(index, default, error ?? throw new ArgumentNullException(nameof(error)));
}
