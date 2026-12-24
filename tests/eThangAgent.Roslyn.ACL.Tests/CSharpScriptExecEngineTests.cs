using eThangAgent.CapabilityDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.TestSupport;
using eThangAgent.ToolDomain;

namespace eThangAgent.Roslyn.ACL.Tests;

public class CSharpScriptExecEngineTests
{
  /// <summary>Tests exercise engine semantics against a fixed workspace root — the
  ///     same contract the composition supplies per session (IWorkspaceContext).</summary>
  private static CSharpScriptExecEngine CreateEngine()
      => new(CapabilityRegistry.Create([]),
          workspaceRoot: () => AppContext.BaseDirectory);

  [Fact]
  public async Task StringReturnValue_BecomesOutput()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    ExecRunResult run = await engine.ExecuteAsync(new ExecProgram("\"hello from csharp\""), ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Equal("hello from csharp", run.Output);
    Assert.Empty(run.ErrorLines);
  }

  [Fact]
  public async Task IntReturnValue_SerializedToJson()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    ExecRunResult run = await engine.ExecuteAsync(new ExecProgram("42"), ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Equal("42", run.Output);
  }

  [Fact]
  public async Task VoidScript_ReturnsEmptyOutput()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    ExecRunResult run = await engine.ExecuteAsync(new ExecProgram("var x = 1 + 1;"), ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Equal("", run.Output);
  }

  [Fact]
  public async Task Output_CapturesLinesDuringExecution()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    ExecRunResult run = await engine.ExecuteAsync(new ExecProgram("Output(\"line1\"); Output(\"line2\"); 0"), ct: TestContext.Current.CancellationToken);

    Assert.Contains("line1", run.Output, StringComparison.Ordinal);
    Assert.Contains("line2", run.Output, StringComparison.Ordinal);
  }

  [Fact]
  public async Task CompileError_ReturnsInValidate()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    Result<IReadOnlyList<ExecParseError>> errors = await engine.ValidateAsync(new ExecProgram("this is not valid csharp ??!!"), ct: TestContext.Current.CancellationToken);

    Assert.True(errors.IsSuccess);
    Assert.NotEmpty(errors.Value);
  }

  [Fact]
  public async Task RuntimeException_BecomesError()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    ExecRunResult run = await engine.ExecuteAsync(new ExecProgram("throw new System.Exception(\"boom\");"), ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status); // completed with error lines
    Assert.NotEmpty(run.ErrorLines);
    Assert.Contains("boom", run.ErrorLines[0], StringComparison.Ordinal);
    // The engine does NOT pre-tag the message: the result formatter owns the
    // "exec error [ScriptError]:" gutter — tagging here too would double-wrap.
    Assert.DoesNotContain("[ScriptError]", run.ErrorLines[0], StringComparison.Ordinal);
  }

  [Fact]
  public async Task FileNotFound_NamesTheWorkspacePathsThatExist()
  {
    // A raw File.* read of a guessed directory names where the file actually is.
    string root = TestTempRoot.CreateDirectory("exec-suggest").FullName;
    string real = Path.Combine(root, "src", "ChildHost");
    _ = Directory.CreateDirectory(real);
    await File.WriteAllTextAsync(Path.Combine(real, "RootRunHost.cs"), "// body",
        TestContext.Current.CancellationToken);
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([]), workspaceRoot: () => root);

    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram("System.IO.File.ReadAllText(System.IO.Path.Combine(Workspace, \"src/Desktop/RootRunHost.cs\"));"),
        ct: TestContext.Current.CancellationToken);

    Assert.NotEmpty(run.ErrorLines);
    Assert.Contains("src/ChildHost/RootRunHost.cs", run.ErrorLines[0], StringComparison.Ordinal);
  }

  [Fact]
  public async Task FileNotFound_InAnExistingDirectory_NamesTheWorkspacePathsThatExist()
  {
    // The directory exists and the file does not: the fault is FileNotFoundException, and the
    // error still names the same-named file elsewhere in the workspace.
    string root = TestTempRoot.CreateDirectory("exec-suggest-file").FullName;
    string here = Path.Combine(root, "src", "Here");
    string there = Path.Combine(root, "src", "There");
    _ = Directory.CreateDirectory(here);
    _ = Directory.CreateDirectory(there);
    await File.WriteAllTextAsync(Path.Combine(there, "RootRunHost.cs"), "// body",
        TestContext.Current.CancellationToken);
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([]), workspaceRoot: () => root);

    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram("System.IO.File.ReadAllText(System.IO.Path.Combine(Workspace, \"src/Here/RootRunHost.cs\"));"),
        ct: TestContext.Current.CancellationToken);

    Assert.NotEmpty(run.ErrorLines);
    Assert.Contains("src/There/RootRunHost.cs", run.ErrorLines[0], StringComparison.Ordinal);
  }

  [Fact]
  public async Task NestedToolMissingBudget_BudgetlessGlobals_CarriesAttribution()
  {
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([new BareActionProvider()]),
        workspaceRoot: () => AppContext.BaseDirectory);
    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram("Tools.read(new { path = \"grand-plan.md\" });"),
        ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.NotEmpty(run.ErrorLines);
    Assert.Contains("Error [MissingParameter]: nested call 'read':", run.ErrorLines[0], StringComparison.Ordinal);
    Assert.Contains("(no enclosing exec budget to inherit)", run.ErrorLines[0], StringComparison.Ordinal);
  }

  [Fact]
  public async Task NestedCallWithoutBudget_InheritsExecBudget()
  {
    BareActionProvider provider = new();
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([provider]),
        workspaceRoot: () => AppContext.BaseDirectory);
    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram("return Tools.read(new { path = \"grand-plan.md\" });", TestCeiling.Value),
        ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Empty(run.ErrorLines);
    Assert.Equal("ok", run.Output);
    // The nested call stated no timeoutSeconds; the exec budget was inherited and,
    // because the action's contract declares the parameter, injected into the dispatch.
    Assert.Contains("\"timeoutSeconds\":" + (int)TestCeiling.Value.TotalSeconds, provider.LastJson!, StringComparison.Ordinal);
    Assert.Contains("\"path\":\"grand-plan.md\"", provider.LastJson!, StringComparison.Ordinal);
  }

  [Fact]
  public async Task NestedCall_FormattedSurface_IsSingleWrapped_NoLeadingNewline()
  {
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([new BareActionProvider()]),
        workspaceRoot: () => AppContext.BaseDirectory);
    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram("Tools.read(new { path = \"grand-plan.md\" });"),
        ct: TestContext.Current.CancellationToken);

    ToolResult result = ExecResultFormatter.Format(run);

    Assert.True(result.IsError);
    Assert.StartsWith("exec error [ScriptError]: Error [MissingParameter]: nested call 'read':",
        result.Content, StringComparison.Ordinal);
    Assert.Equal(1, CountOccurrences(result.Content, "[ScriptError]"));
    Assert.DoesNotContain("\r", result.Content, StringComparison.Ordinal);
  }

  /// <summary>A provider exposing one action ("read") whose contract declares
  ///     timeoutSeconds — the ITool-backed shape — recording its dispatched JSON.</summary>
  private sealed class BareActionProvider : ICapabilityProvider
  {
    public string Id => "bare";
    public string? LastJson { get; private set; }
    public IReadOnlyList<ActionDescriptor> Actions { get; } =
    [
        new ActionDescriptor("read", "Reads a file.", "Contract text.",
                [new ActionParameter("path", "String", "File path."),
                 new ActionParameter(ToolTimeout.ParameterName, "WholeNumber", "Budget.")]),
        ];
    public Task<CapabilityInvocationResult> InvokeAsync(string actionName,
        string jsonArguments, CancellationToken ct = default)
    {
      LastJson = jsonArguments;
      return Task.FromResult(CapabilityInvocationResult.Ok("ok"));
    }
  }

  private static int CountOccurrences(string text, string needle)
  {
    int count = 0;
    int index = 0;
    while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
    {
      count++;
      index += needle.Length;
    }

    return count;
  }

  [Fact]
  [Trait("Category", "Process")]
  public async Task Shell_RunsCommand()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    ExecRunResult run = await engine.ExecuteAsync(new ExecProgram("var r = Shell(\"cmd\", \"/c\", \"echo hello\"); return r.Stdout;"), ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Contains("hello", run.Output, StringComparison.Ordinal);
  }

  /// <summary>Hang primitive for the kill-tree regressions: waitfor blocks for its whole
  ///     duration and resolves directly from System32, so it hangs on every Windows machine
  ///     regardless of PATH.</summary>
  private const string HungCommand =
      "var r = Shell(\"waitfor\", \"/t\", \"60\", \"never\"); return r.ExitCode;";

  /// <summary>Stop-button and budget regression: the caller's token is the only bound an exec
  ///     run has, and expiring it — by a stop or by a spent budget — must kill the hung child
  ///     process tree so the turn actually ends, not just the token firing. Previously Shell
  ///     blocked forever past its own WaitForExit cap.</summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task CallerCancellation_KillsHungShellProcessTree()
  {
    // The cancel is the STIMULUS, not a bound: it is issued explicitly once the run is under
    // way, so no duration decides when the token fires. The ceiling only bounds the wait for
    // the run to settle.
    using CancellationTokenSource cts = new();
    CSharpScriptExecEngine engine = CreateEngine();
    Task<ExecRunResult> run = engine.ExecuteAsync(new ExecProgram(HungCommand), cts.Token);

    // Cancellation propagates for classification at the tool layer.
    await cts.CancelAsync().ConfigureAwait(true);
    _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
        () => run.WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken)).ConfigureAwait(true);
  }

  /// <summary>Pipe-deadlock regression: chatty stderr under quiet stdout must not block a
  ///     sequential stdout ReadToEnd — both pipes now drain concurrently.</summary>
  [Fact]
  [Trait("Category", "Process")]
  public async Task ChattyStderr_DoesNotDeadlockShell()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    string program = "var r = Shell(\"cmd\", \"/c\", \"for /L %i in (1,1,500) do @echo stderr-line-%i 1>&2\"); return r.Stderr.Length;";
    ExecRunResult run = await engine.ExecuteAsync(new ExecProgram(program), ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.True(int.Parse(run.Output, System.Globalization.CultureInfo.InvariantCulture) > 4096, $"stderr drained: {run.Output}");
  }

  /// <summary>Stop-button wedge shape 1: a script spinning in pure synchronous IL
  ///     (no OCE, no Shell) is invisible to Roslyn's cooperative cancelOnError —
  ///     previously ExecuteAsync awaited the abandoned Roslyn submission forever,
  ///     wedging the turn busy despite Stop. Cancellation must settle the run even
  ///     though the script itself cannot be interrupted.</summary>
  [Fact]
  public async Task CallerCancellation_Returns_Promptly_Despite_Stuck_Synchronous_Script()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    using CancellationTokenSource cts = new();
    Task<ExecRunResult> run = engine.ExecuteAsync(
        new ExecProgram("while (true) { }"), cts.Token);

    // Give the script a moment to actually enter the spin, then stop.
    await Task.Delay(200, TestContext.Current.CancellationToken);
    await cts.CancelAsync();

    // The settled run surfaces as canceled (the engine propagates the OCE for
    // classification at the tool layer); WhenAny observes completion without throwing.
    Task done = await Task.WhenAny(run, Task.Delay(TestCeiling.Value, TestContext.Current.CancellationToken));
    Assert.Same(run, done);
    Assert.True(run.IsCompleted, "ExecuteAsync must settle on cancellation even when the script cannot observe the token");
  }

  /// <summary>An elapsed budget abandons the program where it stands, so the printed-output
  ///     record is the only account of how far it got. The lines are published as they are
  ///     printed — not assembled at the end of a run that never reaches its end.
  ///     <para>The program prints with Output() only: Console capture swaps a PROCESS-WIDE
  ///     writer, so a script that writes to Console while other tests run in parallel lands
  ///     in their output too.</para></summary>
  [Fact]
  public async Task Cancelled_Run_Publishes_What_It_Printed_Before_Stopping()
  {
    CSharpScriptExecEngine engine = CreateEngine();
    ExecOutputProgress progress = new();
    using CancellationTokenSource cts = new();
    Task<ExecRunResult> run = engine.ExecuteAsync(
        new ExecProgram(
            "Output(\"first line\"); Output(\"second line\"); while (true) { }",
            Progress: progress),
        cts.Token);

    // The cancel is the STIMULUS: it is issued once the script has demonstrably printed, so
    // no duration decides whether the lines made it into the record.
    await WaitForPrintedAsync(progress, "second line").ConfigureAwait(true);
    await cts.CancelAsync().ConfigureAwait(true);

    _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
        () => run.WaitAsync(TestCeiling.Value, TestContext.Current.CancellationToken));

    string printed = progress.Render();
    Assert.Contains("first line", printed, StringComparison.Ordinal);
    Assert.Contains("second line", printed, StringComparison.Ordinal);
  }

  /// <summary>Waits until the run published <paramref name="expected"/>. The ceiling bounds
  ///     the wait so a broken publish fails with its own message instead of hanging; it is
  ///     not a latency contract — the wait ends as soon as the line arrives.</summary>
  private static async Task WaitForPrintedAsync(ExecOutputProgress progress, string expected)
  {
    DateTime deadline = DateTime.UtcNow + TestCeiling.Value;
    while (DateTime.UtcNow < deadline)
    {
      if (progress.Lines().Any(line => line.Contains(expected, StringComparison.Ordinal)))
      {
        return;
      }

      await Task.Delay(20, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    Assert.Fail($"the run never published '{expected}'; printed so far: {progress.Render()}");
  }

  [Fact]
  public async Task Workspace_Global_Reflects_Injected_Resolver_PerExecution()
  {
    string current = AppContext.BaseDirectory;
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([]),
        workspaceRoot: () => current);
    ExecRunResult first = await engine.ExecuteAsync(new ExecProgram("return Workspace;"), ct: TestContext.Current.CancellationToken);
    Assert.Equal(current, first.Output);

    // A second execution sees the resolver's NEW value — the construction-time
    // capture that pinned multi-session hosts to one root is gone.
    current = TestTempRoot.Root;
    ExecRunResult second = await engine.ExecuteAsync(new ExecProgram("return Workspace;"), ct: TestContext.Current.CancellationToken);
    Assert.Equal(TestTempRoot.Root, second.Output);
  }

  // ---- empty-output attribution: discarded nested-call results (two real
  // sessions hit this: Tools.Invoke(...) as a bare statement, empty output) ----

  [Fact]
  public async Task BareStatementNestedCall_CountsDispatchAndEmptyOutput()
  {
    BareActionProvider provider = new();
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([provider]),
        workspaceRoot: () => AppContext.BaseDirectory);
    // Exactly the session-851d pattern: invoke as a statement, discard the result.
    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram("Tools.read(new { path = \"grand-plan.md\" });", TestCeiling.Value),
        ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Equal("", run.Output);
    Assert.Equal(1, run.NestedDispatchCount);
  }

  [Fact]
  public async Task CapturedNestedCalls_CountEveryDispatch()
  {
    BareActionProvider provider = new();
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([provider]),
        workspaceRoot: () => AppContext.BaseDirectory);
    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram(
            "var a = Tools.read(new { path = \"a.md\" });\n" +
            "var b = Tools.read(new { path = \"b.md\" });\n" +
            "return a + b;", TestCeiling.Value),
        ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Equal("okok", run.Output);
    Assert.Equal(2, run.NestedDispatchCount);
  }

  [Fact]
  public async Task ScriptWithoutNestedCalls_ReportsZeroDispatches()
  {
    BareActionProvider provider = new();
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([provider]),
        workspaceRoot: () => AppContext.BaseDirectory);
    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram("\"plain\"", TestCeiling.Value),
        ct: TestContext.Current.CancellationToken);

    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Equal(0, run.NestedDispatchCount);
  }

  [Fact]
  public async Task FailedNestedCall_StillCountsDispatch()
  {
    ThrowingProvider throwing = new();
    CSharpScriptExecEngine engine = new(CapabilityRegistry.Create([throwing]),
        workspaceRoot: () => AppContext.BaseDirectory);
    ExecRunResult run = await engine.ExecuteAsync(
        new ExecProgram("Tools.Invoke(\"read\", new { path = \"x\" });", TestCeiling.Value),
        ct: TestContext.Current.CancellationToken);

    // An in-band environmental error does not throw: the run completes, the
    // discarded error text reads as empty output — and the dispatch still counts,
    // which is exactly the state the formatter's empty-output hint keys off.
    Assert.Equal(ExecRunStatus.Completed, run.Status);
    Assert.Empty(run.ErrorLines);
    Assert.Equal("", run.Output);
    Assert.Equal(1, run.NestedDispatchCount);
  }

  /// <summary>A provider that records a dispatched action and then fails —
  /// proving the counter increments before outcome classification.</summary>
  private sealed class ThrowingProvider : ICapabilityProvider
  {
    public string Id => "thrower";
    public IReadOnlyList<ActionDescriptor> Actions { get; } =
    [
        new ActionDescriptor("read", "Reads a file.", "Contract text.",
                [new ActionParameter("path", "String", "File path.")]),
    ];
    public Task<CapabilityInvocationResult> InvokeAsync(string actionName,
        string jsonArguments, CancellationToken ct = default)
      => Task.FromResult(CapabilityInvocationResult.Fail("Error [FileNotFound]: no such file."));
  }
}

public class CSharpEvidenceRunnerTests
{
  [Fact]
  public async Task TrueExpression_ReturnsConfirmed()
  {
    CSharpEvidenceRunner runner = new(EvidenceOptions.Default);
    EvidenceResult r = await runner.RunAsync("1 + 1 == 2", TestContext.Current.CancellationToken);

    Assert.True(r.Confirmed);
    Assert.Empty(r.Detail);
  }

  [Fact]
  public async Task FalseExpression_ReturnsNotConfirmed()
  {
    CSharpEvidenceRunner runner = new(EvidenceOptions.Default);
    EvidenceResult r = await runner.RunAsync("1 == 2", TestContext.Current.CancellationToken);

    Assert.False(r.Confirmed);
    Assert.NotEmpty(r.Detail);
  }

  [Fact]
  public async Task Exception_ReturnsNotConfirmed()
  {
    CSharpEvidenceRunner runner = new(EvidenceOptions.Default);
    EvidenceResult r = await runner.RunAsync("throw new System.Exception(\"fail\")", TestContext.Current.CancellationToken);

    Assert.False(r.Confirmed);
    Assert.Contains("fail", r.Detail, StringComparison.Ordinal);
  }

  [Fact]
  public async Task FileExists_Evidence_Works()
  {
    string tmp = Path.GetTempFileName();
    try
    {
      CSharpEvidenceRunner runner = new(EvidenceOptions.Default);
      EvidenceResult r = await runner.RunAsync($"System.IO.File.Exists(@\"{tmp.Replace("\\", "\\\\", StringComparison.Ordinal)}\")", TestContext.Current.CancellationToken);
      Assert.True(r.Confirmed);
    }
    finally
    {
      File.Delete(tmp);
    }
  }
}
