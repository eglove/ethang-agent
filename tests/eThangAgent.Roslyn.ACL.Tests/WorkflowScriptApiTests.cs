using eThangAgent.ModelDomain;
namespace eThangAgent.Roslyn.ACL.Tests;

/// <summary>Proves the script-facing surface's own contract: every call takes an id, and an id
///     used twice in one script is refused.
///     <para>THE REFUSAL IS THE POINT. A duplicate id would make a replay's answer depend on which
///     call ran first, so a script that reused an id would silently skip real work on resume -
///     which is the one failure a journal cannot detect after the fact.</para></summary>
public class WorkflowScriptApiTests
{
  [Fact]
  public void DuplicateStepId_IsRefused()
  {
    WorkflowScriptApi api = new(new StubContext(), CancellationToken.None);
    _ = api.Step("same", () => 1);

    InvalidOperationException refused = Assert.Throws<InvalidOperationException>(
        () => api.Step("same", () => 2));
    Assert.Contains("used twice", refused.Message, StringComparison.Ordinal);
  }

  [Fact]
  public void DuplicateId_AcrossDifferentCallKinds_IsRefused()
  {
    WorkflowScriptApi api = new(new StubContext(), CancellationToken.None);
    _ = api.Step("same", () => 1);

    _ = Assert.Throws<InvalidOperationException>(() => api.Agent("same", "do it"));
  }

  [Fact]
  public void BlankId_IsRefused()
  {
    WorkflowScriptApi api = new(new StubContext(), CancellationToken.None);
    _ = Assert.Throws<InvalidOperationException>(() => api.Step("  ", () => 1));
  }

  [Fact]
  public void Step_ReturnsTheValueTheHostAnswered()
  {
    WorkflowScriptApi api = new(new StubContext(), CancellationToken.None);
    Assert.Equal(7, api.Step("one", () => 7));
  }

  [Fact]
  public void Step_OnReplay_ReadsTheRecordedJsonBackAsTheRequestedType()
  {
    StubContext context = new();
    WorkflowScriptApi first = new(context, CancellationToken.None);
    Assert.Equal(42, first.Step("one", () => 42));

    // A SECOND SURFACE OVER THE SAME HOST is a resume: the body must not run, and the value must
    // come back as the integer the script asked for rather than as the JSON text that holds it.
    WorkflowScriptApi resumed = new(context, CancellationToken.None);
    Assert.Equal(42, resumed.Step("one", () => 1));
  }

  [Fact]
  public void AsyncStep_ReturnsTheValueItsBodyAwaited()
  {
    WorkflowScriptApi api = new(new StubContext(), CancellationToken.None);
    Assert.Equal(9, api.Step("one", async () =>
    {
      await Task.Yield();
      return 9;
    }));
  }

  [Fact]
  public void AsyncVoidStep_RunsItsBody()
  {
    WorkflowScriptApi api = new(new StubContext(), CancellationToken.None);
    bool ran = false;
    api.Step("one", async () =>
    {
      await Task.Yield();
      ran = true;
    });

    Assert.True(ran);
  }

  [Fact]
  public void Step_HandsTheRunsTokenToItsBody()
  {
    using CancellationTokenSource run = new();
    WorkflowScriptApi api = new(new StubContext(), run.Token);
    CancellationToken seen = default;

    _ = api.Step("one", token =>
    {
      seen = token;
      return 1;
    });

    Assert.Equal(run.Token, seen);
  }

  [Fact]
  public void AsyncStep_HandsTheRunsTokenToItsBody()
  {
    using CancellationTokenSource run = new();
    WorkflowScriptApi api = new(new StubContext(), run.Token);
    CancellationToken seen = default;

    _ = api.Step("one", async token =>
    {
      await Task.Yield();
      seen = token;
      return 1;
    });

    Assert.Equal(run.Token, seen);
  }

  [Fact]
  public void VoidStep_HandsTheRunsTokenToItsBody()
  {
    using CancellationTokenSource run = new();
    WorkflowScriptApi api = new(new StubContext(), run.Token);
    CancellationToken seen = default;

    api.Step("one", token =>
    {
      seen = token;
    });

    Assert.Equal(run.Token, seen);
  }

  [Fact]
  public void AsyncVoidStep_HandsTheRunsTokenToItsBody()
  {
    using CancellationTokenSource run = new();
    WorkflowScriptApi api = new(new StubContext(), run.Token);
    CancellationToken seen = default;

    api.Step("one", async token =>
    {
      await Task.Yield();
      seen = token;
    });

    Assert.Equal(run.Token, seen);
  }

  [Fact]
  public void StepToken_CancelledByTheRun_IsObservedByTheBody()
  {
    using CancellationTokenSource run = new();
    WorkflowScriptApi api = new(new StubContext(), run.Token);
    bool cancelled = false;

    api.Step("one", token =>
    {
      run.Cancel();
      cancelled = token.IsCancellationRequested;
    });

    Assert.True(cancelled);
  }

  /// <summary>A host that answers every call from the journal, so the surface's own contract is
  ///     what the test observes.</summary>
  private sealed class StubContext : IWorkflowCallContext
  {
    private readonly Dictionary<string, string> _recorded = [with(StringComparer.Ordinal)];

    public Task<object?> StepAsync(string stepId, Func<Task<object?>> body, CancellationToken ct)
    {
      if (_recorded.TryGetValue(stepId, out string? json))
      {
        return Task.FromResult<object?>(new RecordedValue(json));
      }

      object? value = body().GetAwaiter().GetResult();
      _recorded[stepId] = System.Text.Json.JsonSerializer.Serialize(value);
      return Task.FromResult(value);
    }

    public Task<string> AgentAsync(string stepId, string prompt, string? label,
        ModelChoice? choice, CancellationToken ct) => Task.FromResult("report");

    public Task<IReadOnlyList<TResult>> ParallelAsync<T, TResult>(string stepId,
        IEnumerable<T> items, Func<T, int, Task<TResult>> body, int maxConcurrency,
        CancellationToken ct) => throw new NotSupportedException();

    public Task<IReadOnlyList<WorkflowItemOutcome<TResult>>> ParallelSettledAsync<T, TResult>(
        string stepId, IEnumerable<T> items, Func<T, int, Task<TResult>> body, int maxConcurrency,
        CancellationToken ct) => throw new NotSupportedException();

    public T Value<T>(string stepId) => throw new NotSupportedException();

    public void Log(string message) => throw new NotSupportedException();

    public void Fail(string reason) => throw new NotSupportedException();
  }
}
