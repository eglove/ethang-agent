namespace eThangAgent.TestSupport;

/// <summary>Waits for a condition the code under test establishes on its own schedule.
///     <para>BOUNDED BY <see cref="TestCeiling.Value"/>, NEVER BY A DURATION CHOSEN FOR THE
///     ASSERTION: a condition that never holds fails the test with the reason it was waiting
///     for, so a broken subject is reported instead of hanging the run. The poll interval only
///     schedules the next attempt.</para></summary>
public static class WaitUntil
{
  /// <summary>The interval between attempts.</summary>
  private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

  /// <summary>Returns once <paramref name="condition"/> holds, and fails the test with
  ///     <paramref name="because"/> once the ceiling expires without it holding.</summary>
  public static async Task Async(Func<bool> condition, string because)
  {
    ArgumentNullException.ThrowIfNull(condition);
    ArgumentException.ThrowIfNullOrWhiteSpace(because);
    DateTimeOffset deadline = DateTimeOffset.UtcNow + TestCeiling.Value;
    while (!condition())
    {
      if (DateTimeOffset.UtcNow > deadline)
      {
        Xunit.Assert.Fail(because + " (waited " + TestCeiling.Value + ")");
      }

      await Task.Delay(PollInterval, Xunit.TestContext.Current.CancellationToken)
          .ConfigureAwait(false);
    }
  }
}
