using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;
using eThangAgent.StateDomain;
using eThangAgent.Storage.ACL;
using eThangAgent.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using HandoffLines = eThangAgent.AgentDomain.Agent;

namespace eThangAgent.Desktop.Tests;

/// <summary>THE WHOLE PATH, END TO END, AGAINST THE REAL COMPOSITION. At the context ceiling the
///     agent either hands the work to a successor it starts itself or the harness prunes the
///     middle of the conversation; both outcomes are read from the surfaces a user reads - the
///     tab's cells, a cell's transcript, and the chain record - rather than from a domain
///     object graph.
///     <para>THE WINDOW IS SMALL ON PURPOSE. The ceiling is a percentage of the serving model's
///     window, so a 2,000-token model reaches it with a conversation a test can build in a few
///     turns, and the pressure arithmetic stays the production arithmetic. Nothing here
///     fabricates a utilization: every report rides a scripted provider response's
///     <c>usage</c>, which is the only input the accountant reads.</para>
///     <para>THE TWO ROUTES NEED TWO HARNESSES, and the difference is structural rather than a
///     convenience. A handoff is <c>agent.launch</c>, which rides the live root turn's
///     session-request channel - and an in-process container REMOVES the root-turn channel and
///     runs no <c>RootRunHost</c>, so <c>SessionRequestChannel.Connect</c> is never called and
///     every launch fails <c>SessionRequestUnreachable</c>. The handoff tests therefore run the
///     production shape (a real ChildHost per session, launched by the real
///     <see cref="AgentSessionFactory"/>), and the prune test - which launches nothing - runs
///     the in-process harness.</para></summary>
[Collection("Desktop E2E")]
[Trait("Category", "Process")]
public class HandoffE2ETests
{
  /// <summary>The model the pressure tests serve: a 2,000-token window, so the small-window
  ///     policy applies (ceiling 80%, soft 70%, prune target 40%) and a handful of turns
  ///     crosses it.</summary>
  private const string SmallWindowModel = "mock/handoff";

  /// <summary>A utilization above the 80% ceiling for that window.</summary>
  private const int CeilingInputTokens = 1_700;

  /// <summary>A utilization below the 70% soft level: a turn that must not be pressured.
  ///     </summary>
  private const int CalmInputTokens = 100;

  /// <summary>The catalog the pressure tests resolve their window from. The routing
  ///     pseudo-model stays listed because the session bootstrap stamps it.</summary>
  private const string PressureCatalog = /*lang=json,strict*/ """
      { "data": [
        { "id": "mock/handoff", "pricing": { "prompt": "0.000001", "completion": "0.000002" },
          "context_length": 2000, "top_provider": { "max_completion_tokens": 8192 },
          "supported_parameters": ["tools"], "architecture": { "modality": "text->text" } },
        { "id": "openrouter/auto", "pricing": { "prompt": "-1", "completion": "-1" },
          "context_length": 2000000, "supported_parameters": ["tools"],
          "architecture": { "modality": "text+image->text", "input_modalities": ["text", "image"] },
          "top_provider": { "context_length": null, "max_completion_tokens": null } }
      ] }
      """;

  /// <summary>THE HANDOFF, AS THE USER SEES IT: the ceiling is crossed, the model calls
  ///     <c>agent.launch</c> with its handoff, and TWO cells exist - the one that ran, whose
  ///     transcript ends with the handoff line, and the successor, whose first turn is the
  ///     launch prompt and whose agent is live.
  ///     <para>THE CELL COUNT IS WAITED FOR, NOT RACED (the brief's trap): the launch is
  ///     ANSWERED before the cell is appended, so a test that only awaited the turn would read
  ///     one cell and call a correct launch a missing one.</para></summary>
  [AvaloniaFact]
  public async Task CeilingCrossed_ModelLaunches_ProducesTwoCells_AndTheOldTranscriptEndsWithTheHandoffLine()
  {
#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
    await using E2E.HostHarness host = new();
#pragma warning restore CA2007
    host.ClaimHostsForCurrentTest();
    _ = await host.StartAsync().ConfigureAwait(true);
    _ = host.Mock.ReturnsCatalog(PressureCatalog);
    // THE CATALOG IS REFRESHED, NOT MERELY SCRIPTED: the container fetched and cached the
    // harness's own two-model catalog during startup, so a later script would never be read and
    // every turn would fail UnknownModelWindow.
    _ = await host.Services.GetRequiredService<IModelCatalog>()
        .RefreshAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    string workspace = TestTempRoot.CreateDirectory("ethang-handoff-e2e").FullName;
    MainViewModel? shell = null;
    try
    {
      shell = await OpenHostedShellAsync(host).ConfigureAwait(true);
      // THE OLD AGENT'S SCRIPT: one tool call to carry the turn past its first iteration (the
      // pressure phase runs BEFORE a request, so the ceiling is reached on iteration two), then
      // the launch itself. The successor's turn is served third, in arrival order.
      _ = host.Mock.ReturnsForModel(SmallWindowModel,
          ToolCallWithUsage("probe_1", "exec", E2E.ExecProgram("return \"ok\";"), CeilingInputTokens),
          ToolCallWithUsage("launch_1", "exec",
              E2E.ExecProgram(LaunchProgram("continue the migration")), CeilingInputTokens),
          AnswerWithUsage("migrated", CalmInputTokens));

      Result<AgentTabViewModel> opened = await shell.OpenAgentAsync(workspace, Providers.OpenRouter)
          .ConfigureAwait(true);
      Assert.True(opened.IsSuccess, opened.Error?.Message);
      AgentTabViewModel tab = opened.Value;
      AgentId callerId = tab.Cells[0].RootId;
      await shell.ApplyModelChoiceAsync([SmallWindowModel]).ConfigureAwait(true);

      await RunTurnAsync(tab.ViewModel, "start the migration", TestCeiling.Value).ConfigureAwait(true);

      // TWO CELLS: the caller keeps its own, and the successor arrives beside it.
      AgentCellViewModel successor = await WaitForSuccessorAsync(tab, callerId, TestCeiling.Value)
          .ConfigureAwait(true);
      Assert.Equal(2, tab.Cells.Count);
      AgentCellViewModel caller = tab.FindCell(callerId)!;
      Assert.Same(caller, tab.Cells[0]);
      Assert.NotEqual(callerId, successor.RootId);

      // THE OLD CELL'S TRANSCRIPT ENDS WITH THE HANDOFF LINE: the launch call and its result
      // stay visible above it, so the record of what happened is readable rather than replaced.
      Assert.Equal(HandoffLines.HandoffLaunchedText, LoopVoiceText(caller.ViewModel.Transcript.Entries[^1]));
      Assert.Contains(caller.ViewModel.Transcript.Entries,
          entry => LoopVoiceText(entry) == HandoffInstruction.Text);

      // THE SUCCESSOR'S FIRST TURN IS THE LAUNCH PROMPT, and its agent is live.
      Assert.Equal("continue the migration",
          Assert.Single(successor.ViewModel.Transcript.Entries.OfType<UserMessageEntry>()).Text);
      Result<AgentRecord> record = await successor.Container!.Services.GetRequiredService<IAgentStore>()
          .GetAsync(successor.RootId, TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(record.IsSuccess, record.Error?.Message);
      Assert.Equal(AgentStatus.Running, record.Value.Status);

      // NO PROVIDER CALL CAME FROM THE HARNESS. Two facts state it: no request carries a
      // summarizer contract, and the count is bounded by the iterations the two agents make -
      // the caller's two (its tool call, then its launch) and the successor's own first turn,
      // which is fired asynchronously and may not have been served yet.
      AssertNoSummarizerRequest(host.Mock.RequestBodies);
      Assert.InRange(host.Mock.RequestBodies.Count, 2, 3);
    }
    finally
    {
      await ShutdownAsync(shell, workspace).ConfigureAwait(true);
    }
  }

  /// <summary>THE FALLBACK, AS THE USER SEES IT: the ceiling is crossed, the model answers
  ///     without launching, and ONE cell remains - its transcript stating that the middle was
  ///     pruned, and the turn's next request carrying the shorter list.
  ///     <para>THE CONVERSATION IS BUILT FIRST, because a prune needs something to evict: the
  ///     eviction policy keeps at least the last three exchange groups and frees at least 15% of
  ///     the character budget, so a conversation of two groups has nothing evictable and the
  ///     prune correctly reports itself impossible. Six turns of substantial answers put the
  ///     conversation over the 40% target with groups to spare.</para></summary>
  [Fact]
  public async Task CeilingCrossed_ModelAnswersWithoutLaunching_KeepsOneCell_AndPrunesTheMiddle()
  {
#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
    await using E2E.HostHarness host = new();
#pragma warning restore CA2007
    host.ClaimHostsForCurrentTest();
    _ = await host.StartAsync().ConfigureAwait(true);
    _ = host.Mock.ReturnsCatalog(PressureCatalog);
    _ = await host.Services.GetRequiredService<IModelCatalog>()
        .RefreshAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    string bulk = new('x', 900);
    // SIX CALM TURNS BUILD THE CONVERSATION, then the ceiling turn: one tool call to reach a
    // second iteration, and an answer with no tool call on it - which is the fallback's
    // trigger. The last answer serves the iteration the prune lets the turn continue into.
    _ = host.Mock.ReturnsForModel(SmallWindowModel,
        [.. Enumerable.Range(0, 6).Select(_ => AnswerWithUsage(bulk, CalmInputTokens)),
           ToolCallWithUsage("probe_1", "exec", E2E.ExecProgram("return \"ok\";"), CeilingInputTokens),
           AnswerWithUsage("done.", CeilingInputTokens),
           AnswerWithUsage("carrying on", CalmInputTokens)]);
    await host.Shell.ApplyModelChoiceAsync([SmallWindowModel]).ConfigureAwait(true);

    for (int turn = 1; turn <= 6; turn++)
    {
      await host.Vm.RunTurnAsync("step " + turn.ToString(System.Globalization.CultureInfo.InvariantCulture))
          .ConfigureAwait(true);
    }

    await host.Vm.RunTurnAsync("finish the work").ConfigureAwait(true);

    // ONE CELL: nothing was launched, so nothing arrived beside the agent that ran.
    _ = Assert.Single(host.Shell.Tabs[0].Cells);

    // THE TRANSCRIPT STATES THE MIDDLE WAS PRUNED.
    Assert.Contains(host.Vm.Transcript.Entries,
        entry => LoopVoiceText(entry).StartsWith(HandoffLines.PruneNoticePrefix, StringComparison.Ordinal));

    // AND THE TURN'S NEXT REQUEST CARRIES THE SHORTER LIST. The last two requests are the one
    // that carried the answer (still holding the whole history) and the one the prune let the
    // turn continue into - so the second is shorter by exactly what the prune evicted.
    IReadOnlyList<string> bodies = host.Mock.RequestBodies;
    Assert.True(bodies.Count >= 2,
        "the mock served " + bodies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " request(s)");
    int beforePrune = InputItemCount(bodies[^2]);
    int afterPrune = InputItemCount(bodies[^1]);
    Assert.True(afterPrune < beforePrune,
        $"the request after the prune carried {afterPrune} input item(s), not fewer than the {beforePrune} before it");

    // NO PROVIDER CALL CAME FROM THE HARNESS: every request is one turn iteration, and none
    // carries a summarizer contract.
    Assert.Equal(9, bodies.Count);
    AssertNoSummarizerRequest(bodies);
  }

  /// <summary>A CHAIN STEP'S CLAIM FOLLOWS ITS HANDOFF, END TO END. The session holding a live
  ///     claim reaches the ceiling and launches; the durable record then names the SUCCESSOR on
  ///     the same position, still Running, with the attempt count untouched - a handoff is the
  ///     same attempt continuing, so spending one would let a long step exhaust its bound by
  ///     handing off.
  ///     <para>THE RECORD IS READ THROUGH A FRESH STORE over the same database, so the assertion
  ///     describes what was persisted rather than a live object graph. That is the same record
  ///     <c>chain.show</c> renders.</para></summary>
  [AvaloniaFact]
  public async Task AChainStepsAgentHandsOff_TheClaimMovesToTheSuccessor_KeepingTheAttemptCount()
  {
#pragma warning disable CA2007 // 'await using' cannot carry ConfigureAwait.
    await using E2E.HostHarness host = new();
#pragma warning restore CA2007
    host.ClaimHostsForCurrentTest();
    _ = await host.StartAsync().ConfigureAwait(true);
    _ = host.Mock.ReturnsCatalog(PressureCatalog);
    _ = await host.Services.GetRequiredService<IModelCatalog>()
        .RefreshAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
    string workspace = TestTempRoot.CreateDirectory("ethang-handoff-chain-e2e").FullName;
    MainViewModel? shell = null;
    try
    {
      shell = await OpenHostedShellAsync(host).ConfigureAwait(true);
      _ = host.Mock.ReturnsForModel(SmallWindowModel,
          ToolCallWithUsage("probe_1", "exec", E2E.ExecProgram("return \"ok\";"), CeilingInputTokens),
          ToolCallWithUsage("launch_1", "exec",
              E2E.ExecProgram(LaunchProgram("continue the step")), CeilingInputTokens),
          AnswerWithUsage("continued", CalmInputTokens));

      Result<AgentTabViewModel> opened = await shell.OpenAgentAsync(workspace, Providers.OpenRouter)
          .ConfigureAwait(true);
      Assert.True(opened.IsSuccess, opened.Error?.Message);
      AgentTabViewModel tab = opened.Value;
      AgentId stepSession = tab.Cells[0].RootId;
      await shell.ApplyModelChoiceAsync([SmallWindowModel]).ConfigureAwait(true);

      // THE CLAIM, TAKEN THE WAY THE HARNESS TAKES IT: a chain record and a Running step whose
      // session id is this session's.
      string workspaceId = tab.Cells[0].Container!.Services
          .GetRequiredService<IWorkspaceContext>().WorkspaceId;
      ChainService chains = tab.Cells[0].Container!.Services.GetRequiredService<ChainService>();
      Result<Chain> created = await chains.CreateAsync(
          ChainCreation.Implementing(workspaceId, planId: 1, planVersion: 1, "Handoff E2E",
              stepSession.ToString(), [1]),
          DateTimeOffset.UtcNow, TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(created.IsSuccess, created.Error?.Message);
      Result<Chain> claimed = await chains.ClaimStepAsync(created.Value.Id, 1, stepSession.ToString(),
          DateTimeOffset.UtcNow, TestContext.Current.CancellationToken).ConfigureAwait(true);
      Assert.True(claimed.IsSuccess, claimed.Error?.Message);

      await RunTurnAsync(tab.ViewModel, "begin the step", TestCeiling.Value).ConfigureAwait(true);
      AgentCellViewModel successor = await WaitForSuccessorAsync(tab, stepSession, TestCeiling.Value)
          .ConfigureAwait(true);

      Chain after = await ReadChainAsync(host.DatabasePath, workspaceId, created.Value.Id)
          .ConfigureAwait(true);
      ChainStep step = Assert.Single(after.Steps);
      Assert.Equal(ChainStepStatus.Running, step.Status);
      Assert.Equal(successor.RootId.ToString(), step.SessionId);
      Assert.Equal(1, step.Attempts);
    }
    finally
    {
      await ShutdownAsync(shell, workspace).ConfigureAwait(true);
    }
  }

  /// <summary>The program a handoff turn runs: the one act the narrowed surface exposes.
  ///     </summary>
  private static string LaunchProgram(string prompt) =>
      "var launched = Tools.Invoke(\"launch\", new { timeoutSeconds = 120, prompt = \"" + prompt + "\" });\n"
      + "return launched;";

  /// <summary>A scripted tool call carrying a token report, so the next iteration's pressure
  ///     phase reads the utilization the test chose.</summary>
  private static string ToolCallWithUsage(string id, string toolName, string arguments, int inputTokens) =>
      JsonSerializer.Serialize(new
      {
        output = new object[]
        {
          new { type = "function_call", call_id = id, name = toolName, arguments },
        },
        status = "completed",
        usage = new { input_tokens = inputTokens, output_tokens = 5 },
      });

  /// <summary>A scripted text answer carrying a token report.</summary>
  private static string AnswerWithUsage(string content, int inputTokens) =>
      JsonSerializer.Serialize(new
      {
        output = new object[]
        {
          new
          {
            type = "message",
            role = "assistant",
            content = new object[] { new { type = "output_text", text = content } },
          },
        },
        status = "completed",
        usage = new { input_tokens = inputTokens, output_tokens = 5 },
      });

  /// <summary>Asserts that no request the provider served was a summarizer call: the retired
  ///     contract's wording appears in no request's system prompt, and no request's message list
  ///     carries the summarizer's own section headings.</summary>
  private static void AssertNoSummarizerRequest(IReadOnlyList<string> bodies)
  {
    string[] forbidden =
    [
      "Produce a dense " + "handoff summary",
      "compacting an agent conversation",
      "Evicted messages (to summarize)",
    ];
    List<string> violations = [.. bodies
        .SelectMany(body => forbidden.Where(fragment => body.Contains(fragment, StringComparison.Ordinal)))
        .Distinct(StringComparer.Ordinal)];
    Assert.True(violations.Count == 0,
        "a provider request carried a summarizer contract (" + string.Join(", ", violations)
        + "), which the harness must never send: every call is a turn's own iteration");
  }

  /// <summary>The text of one of the LOOP'S OWN lines, whichever entry kind carries it.
  ///     <para>THE KIND IS THE HARNESS'S, NOT THE BEHAVIOUR'S. A host-run turn forwards the
  ///     loop's System lines over the wire's <c>notice</c> kind, so they render as
  ///     <see cref="NoticeEntry"/>; the in-process harness applies the same lines as
  ///     <see cref="SystemMessageEntry"/>. Reading the text rather than the type is what makes
  ///     an assertion describe what the user sees instead of which harness produced it.</para></summary>
  private static string LoopVoiceText(TranscriptEntry entry) => entry switch
  {
    SystemMessageEntry system => system.Text,
    NoticeEntry notice => notice.Text,
    _ => string.Empty,
  };

  /// <summary>How many items one request body's <c>input</c> array carries.</summary>
  private static int InputItemCount(string requestBody)
  {
    using JsonDocument document = JsonDocument.Parse(requestBody);
    return document.RootElement.GetProperty("input").GetArrayLength();
  }

  /// <summary>The shell in its PRODUCTION shape: the real factory supplies session creation, so
  ///     every session - the caller's and the successor's - runs in its own conversation host and
  ///     the launch rides the real <c>session-request</c> wire.</summary>
  private static Task<MainViewModel> OpenHostedShellAsync(E2E.HostHarness host)
  {
    AgentSettings settings = host.BuildSettings();
    AgentSessionFactory factory = new(settings, new AppDatabase(host.DatabasePath));
    return Task.FromResult(new MainViewModel(createSession: null, new MainViewModelOptions
    {
      PreferredProviderId = Providers.OpenRouter,
      Settings = settings,
      SessionFactory = factory,
    }));
  }

  /// <summary>Runs one turn and waits for it, bounded so a wedged turn fails the test instead of
  ///     hanging the suite.</summary>
  private static async Task RunTurnAsync(AgentSessionViewModel cell, string input, TimeSpan limit)
  {
    await cell.SubmitAsync(input).WaitAsync(limit, TestContext.Current.CancellationToken).ConfigureAwait(true);
    await cell.WaitForTurnAsync().WaitAsync(limit, TestContext.Current.CancellationToken).ConfigureAwait(true);
  }

  /// <summary>Waits for the tab to gain a cell for a session that is not the caller's - the
  ///     append a launch performs. Bounded, and it pumps the dispatcher because the
  ///     session-request handler is posted onto the UI thread by the session view-model.
  ///     <para>WHY NOT 'THE TURN SETTLED': the launch is ANSWERED before the cell is appended, so
  ///     the turn can be over while the cell is still on its way. Waiting on the cell is what
  ///     makes a count assertion describe the launch rather than the race.</para></summary>
  private static async Task<AgentCellViewModel> WaitForSuccessorAsync(AgentTabViewModel tab,
      AgentId callerId, TimeSpan limit)
  {
    DateTimeOffset deadline = DateTimeOffset.UtcNow + limit;
    while (DateTimeOffset.UtcNow < deadline)
    {
      Dispatcher.UIThread.RunJobs();
      AgentCellViewModel? added = tab.Cells.FirstOrDefault(cell => cell.RootId != callerId);
      if (added is not null)
      {
        return added;
      }

      await Task.Delay(50, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    // A timeout must say what the APP said: a refused launch is the interesting failure here,
    // and its reason lands in the transcript as a notice.
    string said = string.Join(" / ", tab.Cells.SelectMany(c => c.ViewModel.Transcript.Entries)
        .OfType<NoticeEntry>()
        .Select(n => n.Text));
    throw new TimeoutException(
        $"the tab never gained a successor cell within {limit}. The transcript said: {said}");
  }

  /// <summary>The chain record as the SAME workspace store holds it, read over the harness's
  ///     database - so the assertion describes the durable record, not a live object graph.
  ///     </summary>
  private static async Task<Chain> ReadChainAsync(string databasePath, string workspaceId, int chainId)
  {
    SqliteChainStore store = new(new AppDatabase(databasePath), workspaceId);
    Result<Chain> chain = await store.GetAsync(chainId, TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.True(chain.IsSuccess, chain.Error?.Message);
    return chain.Value;
  }

  /// <summary>Closes the shell (which reaps every host process) and the temp workspace.</summary>
  private static async Task ShutdownAsync(MainViewModel? shell, string workspace)
  {
    if (shell is not null)
    {
      await shell.ShutdownAllAsync().ConfigureAwait(true);
    }

    try
    {
      Directory.Delete(workspace, recursive: true);
    }
    catch (IOException)
    {
      // best effort: a still-draining host process may pin the directory
    }
  }
}
