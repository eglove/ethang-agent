namespace eThangAgent.ComputerUse.Host;

/// <summary>Clipboard access from a thread that is not in single-threaded apartment mode: the
///     clipboard is an OLE call, and OLE refuses a thread that is not STA. Each call runs on a
///     short-lived STA thread and its result or failure comes back to the caller, so a broker
///     whose main thread is MTA can still read and borrow the clipboard.</summary>
internal static class StaClipboard
{
  /// <summary>The clipboard's text, or an empty string when it holds none.</summary>
  internal static string GetText() => OnStaThread(static () => Clipboard.GetText());

  /// <summary>Replaces the clipboard's text.</summary>
  internal static void SetText(string text) => _ = OnStaThread(() =>
  {
    Clipboard.SetText(text);
    return true;
  });

  /// <summary>Runs one clipboard call on a dedicated STA thread and carries its result back;
  ///     a failure is rethrown on the calling thread so the caller reports it as it would any
  ///     other clipboard failure.</summary>
  private static T OnStaThread<T>(Func<T> work)
  {
    T result = default!;
    Exception? failure = null;
    Thread thread = new(() =>
    {
      try
      {
        result = work();
      }
#pragma warning disable CA1031 // Named decision: the failure is carried back to the caller, which reports it.
      catch (Exception ex)
      {
        failure = ex;
      }
#pragma warning restore CA1031
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    return failure is null ? result : throw new InvalidOperationException(failure.Message, failure);
  }
}
