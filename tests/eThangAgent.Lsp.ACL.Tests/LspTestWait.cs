using eThangAgent.TestSupport;

namespace eThangAgent.Lsp.ACL.Tests;

/// <summary>A bounded wait for a condition the transport reaches on its own thread. The
///     ceiling is the only wall-clock bound a test may hold: a condition that never becomes
///     true fails the test instead of hanging the module.</summary>
internal static class LspTestWait
{
  public static async Task UntilAsync(Func<bool> condition, string because)
  {
    using CancellationTokenSource deadline = new(TestCeiling.Value);
    while (!condition())
    {
      try
      {
        await Task.Delay(10, deadline.Token).ConfigureAwait(true);
      }
      catch (OperationCanceledException)
      {
        Assert.Fail("timed out waiting for " + because);
      }
    }
  }
}
