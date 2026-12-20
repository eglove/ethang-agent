using eThangAgent.AgentDomain;
using eThangAgent.Composition;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.ModelDomain;
using eThangAgent.SharedKernel;

namespace eThangAgent.Desktop.Tests;

/// <summary>
/// Recording subclass — overrides AppendExchangeAsync to count calls
/// without executing real persistence (the conversation in these tests
/// has no messages, so calling base would throw an index-out-of-range).
/// RootSessionLifecycle persistence semantics are covered in
/// eThangAgent.Composition.Tests.
/// </summary>
internal sealed class RecordingLifecycle(IAgentStore store) : RootSessionLifecycle(store)
{
  public int _exchanges;
  public int _replacements;

  public override Task AppendExchangeAsync(
      AgentId rootId, Conversation conversation, int alreadyPersisted, string assistantText,
      Action<string> reportError)
  {
    _exchanges++;
    return Task.CompletedTask;
  }

  public override Task ReplaceTranscriptAsync(AgentId rootId, Conversation conversation, Action<string> reportError)
  {
    _replacements++;
    return Task.CompletedTask;
  }
}

/// <summary>
/// Lifecycle override whose persistence step fails through the reportError
/// callback — mirroring how RootSessionLifecycle surfaces store failures —
/// while still recording that the exchange was booked.
/// </summary>
internal sealed class PersistenceErroringLifecycle(IAgentStore store)
    : RootSessionLifecycle(store)
{
  public int _exchanges;

  public override Task AppendExchangeAsync(
      AgentId rootId, Conversation conversation, int alreadyPersisted, string assistantText,
      Action<string> reportError)
  {
    ArgumentNullException.ThrowIfNull(reportError);
    _exchanges++;
    reportError("Error [DbDown]: nope");
    return Task.CompletedTask;
  }
}

public class AgentSessionViewModelTests
{
  private static (AgentSessionViewModel Vm, List<string> Errors, RecordingLifecycle Lifecycle)
      Build(TurnRunner runner)
  {
    StubStore store = new();
    RecordingLifecycle lifecycle = new(store);
    List<string> errors = [];
    AgentSessionViewModel vm = new(
        runner, lifecycle, AgentId.NewId(), new Conversation(),
        "test/model",
        new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo" });
    return (vm, errors, lifecycle);
  }

  // ── 1. Normal turn ────────────────────────────────────────────────────────

  [Fact]
  public async Task Normal_Turn_Appends_User_Entry_Disables_Input_And_Books_Exchange()
  {
    (AgentSessionViewModel? vm, List<string> _, RecordingLifecycle? lifecycle) = Build(async (_, _, callbacks, _) =>
    {
      callbacks?.OnContentDelta?.Invoke("hel");
      callbacks?.OnContentDelta?.Invoke("lo");
      await Task.Yield();
      return Result.Success("hello");
    });

    Task turnTask = vm.SubmitAsync("hi");
    await turnTask.ConfigureAwait(true);
    await vm.WaitForTurnAsync();

    _ = Assert.IsType<BootstrapEntry>(vm.Transcript.Entries[0]);
    _ = Assert.IsType<UserMessageEntry>(vm.Transcript.Entries[1]);
    AssistantTextEntry last = Assert.IsType<AssistantTextEntry>(vm.Transcript.Entries[^1]);
    Assert.Equal("hello", last.Text);
    Assert.False(vm.IsBusy);
    Assert.Equal(1, lifecycle._exchanges);
    Assert.Equal(1, vm.MessageCount);
  }

  // ── 1a. Failure produces error notice ─────────────────────────────────────

  [Fact]
  public async Task Failure_Produces_Error_Notice_With_Code()
  {
    (AgentSessionViewModel? vm, List<string> _, RecordingLifecycle _) = Build((_, _, _, _) =>
        Task.FromResult(Result.Failure<string>(new DomainError("RateLimited", "slow down"))));

    await vm.SubmitAsync("go");
    await vm.WaitForTurnAsync();

    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("Error [RateLimited]: slow down", notice.Text, StringComparison.Ordinal);
  }

  // ── 1b. Success with no deltas falls back to notice ───────────────────────

  [Fact]
  public async Task Success_Without_Streamed_Deltas_Falls_Back_To_Final_Text_Notice()
  {
    (AgentSessionViewModel? vm, List<string> _, RecordingLifecycle _) = Build((_, _, _, _) =>
        Task.FromResult(Result.Success("plain answer")));

    await vm.SubmitAsync("q");
    await vm.WaitForTurnAsync();

    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("plain answer", notice.Text, StringComparison.Ordinal);
  }

  // ── 1c. A context-shrunk turn replaces the transcript instead of appending ──

  [Fact]
  public async Task Context_Shrunk_Turn_Replaces_Transcript_Instead_Of_Appending()
  {
    (AgentSessionViewModel? vm, List<string> _, RecordingLifecycle lifecycle) = Build((_, _, callbacks, _) =>
    {
      callbacks?.OnContextShrunk?.Invoke();
      return Task.FromResult(Result.Success("done"));
    });

    await vm.SubmitAsync("q");
    await vm.WaitForTurnAsync();

    Assert.Equal(1, lifecycle._replacements);
    Assert.Equal(0, lifecycle._exchanges);
  }

  // ── 2. Busy submissions ignored ───────────────────────────────────────────

  [Fact]
  public async Task Submission_While_Busy_Is_Ignored()
  {
    TaskCompletionSource release = new();
    (AgentSessionViewModel? vm, List<string> _, RecordingLifecycle _) = Build((_, _, _, _) =>
        release.Task.ContinueWith(_ => Result.Success("done"),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));

    Task first = vm.SubmitAsync("one");
    Assert.True(vm.IsBusy);

    await vm.SubmitAsync("two"); // ignored — no second user entry

    release.SetResult();
    await first.ConfigureAwait(true);
    await vm.WaitForTurnAsync();

    _ = Assert.Single(vm.Transcript.Entries.OfType<UserMessageEntry>());
  }

  // ── 3. Persistence errors route through reportError → notice entries ─────

  [Fact]
  public async Task Persistence_Error_Routes_Through_ReportError_To_Notice_Entry()
  {
    PersistenceErroringLifecycle lifecycle = new(new StubStore());
    AgentSessionViewModel vm = new(
        (_, _, _, _) =>
            Task.FromResult(Result.Success("answer")),
        lifecycle, AgentId.NewId(), new Conversation(), "test/model",
        new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo" });

    await vm.SubmitAsync("hi");
    await vm.WaitForTurnAsync();

    Assert.Contains(vm.Transcript.Entries.OfType<NoticeEntry>(),
        n => n.Text.Contains("Error [DbDown]", StringComparison.Ordinal));
    Assert.Equal(1, lifecycle._exchanges);
  }

  // ── 4. Blank input ignored ────────────────────────────────────────────────

  [Fact]
  public async Task Blank_Input_Is_Ignored()
  {
    (AgentSessionViewModel? vm, List<string> _, RecordingLifecycle _) = Build((_, _, _, _) =>
        Task.FromResult(Result.Success("x")));

    await vm.SubmitAsync("   ");

    // Blank input adds nothing beyond the construction-time bootstrap line.
    TranscriptEntry entry = Assert.Single(vm.Transcript.Entries);
    _ = Assert.IsType<BootstrapEntry>(entry);
  }

  // ── 5. Model picker choice ────────────────────────────────────────────────
  [Fact]
  public void ApplyModelChoice_Pins_Session_Model_Updates_Status_And_Announces()
  {
    SessionModelPreferences preferences = new();
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "openrouter/auto", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyModelChoice(["anthropic/claude"]);

    Assert.Equal(["anthropic/claude"], preferences.ModelIds);
    Assert.Equal("anthropic/claude", vm.Status.ModelId);
    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("anthropic/claude", notice.Text, StringComparison.Ordinal);
    Assert.Contains("next turn", notice.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void ApplyModelChoice_Default_Names_The_Session_Default_Explicitly()
  {
    // 2026-10-22: the default is an EXPLICIT choice, not "no model". The resolver never
    // substitutes a model the session did not name - an unnamed session fails every turn
    // with "no model is selected" - and the status bar would name a model that never
    // serves. So the default lands in the live preferences like any other pick.
    SessionModelPreferences preferences = new() { ModelIds = ["anthropic/claude"] };
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "openrouter/auto", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyModelChoice(["openrouter/auto"]);

    Assert.Equal(["openrouter/auto"], preferences.ModelIds); // the session's bootstrap model, named
    Assert.Equal("openrouter/auto", vm.Status.ModelId);
    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("openrouter/auto", notice.Text, StringComparison.Ordinal);
    Assert.Contains("next turn", notice.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void A_Session_Without_A_Pick_Names_Its_Default_Model()
  {
    // The same rule at session open: the shell states the session's default up front, so
    // the status bar and the model that serves are always the same model.
    SessionModelPreferences preferences = new();
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "openrouter/auto", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    Assert.Equal(["openrouter/auto"], preferences.ModelIds);
    Assert.Equal("openrouter/auto", vm.Status.ModelId);
  }

  [Theory]
  [InlineData(1, "")]
  [InlineData(2, "· 1 backup")]
  [InlineData(3, "· 2 backups")]
  public void TheStatusBarsBackupCount_NamesTheFailoverOnlyWhenThereIsOne(
      int modelCount, string expected)
      => Assert.Equal(expected, AgentSessionViewModel.BackupCountText(modelCount));

  [Fact]
  public void ApplyingAnOrderedList_NamesTheHeadAndCountsTheBackups()
  {
    SessionModelPreferences preferences = new();
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "test/model", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyModelChoice(["alpha/model", "beta/other"]);

    Assert.Equal(["alpha/model", "beta/other"], preferences.ModelIds);
    Assert.Equal("alpha/model", vm.Status.ModelId); // entry 1 is the model that runs
    Assert.Equal("· 1 backup", vm.Status.BackupCountText);
  }

  [Fact]
  public void ACheapestSession_NamesTheVariantOnTheStatusLineAndInTheNotice()
  {
    // B3: the status line and the transcript notice already render Describe(served), so a session
    // committed to Cheapest reads 'with Cheapest' with no new string - and the bar names the same
    // tradeoff the dropdown offered, which is what lets the user tell what the turn carries.
    SessionModelPreferences preferences = new();
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "test/model", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyModelChoice(["alpha/model"], ModelVariant.Cheapest);

    Assert.Equal("Cheapest", vm.Status.ServingVariant);
    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Equal("Model set to alpha/model with Cheapest; applies from the next turn.", notice.Text);
  }

  [Fact]
  public void AnEmptyList_IsRefused_AndLeavesTheSelectionAlone()
  {
    // There is no 'no model' state to return to: the picker cannot empty the list and the domain
    // refuses an empty selection, so an empty list arriving here is a caller fault the session
    // reports rather than a state it adopts.
    SessionModelPreferences preferences = new() { ModelIds = ["alpha/model"] };
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "test/model", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyModelChoice(Array.Empty<ModelSelectionEntry>());

    Assert.Equal(["alpha/model"], preferences.ModelIds);
    Assert.Equal("alpha/model", vm.Status.ModelId);
    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("at least one model", notice.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void ALongList_IsAdoptedWhole_InTheOrderItWasGiven()
  {
    // A turn walks the list one model at a time, so a long list is a long walk rather than a
    // caller fault: the session adopts every entry and reports nothing.
    SessionModelPreferences preferences = new() { ModelIds = ["alpha/model"] };
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "test/model", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyModelChoice(["alpha/model", "beta/other", "gamma/third", "delta/fourth"]);

    Assert.Equal(["alpha/model", "beta/other", "gamma/third", "delta/fourth"], preferences.ModelIds);
    Assert.Equal("alpha/model", vm.Status.ModelId);
    Assert.DoesNotContain(vm.Transcript.Entries, entry => entry is NoticeEntry notice
        && notice.Text.Contains("At most", StringComparison.Ordinal));
  }

  [Fact]
  public void A_Session_With_A_Pick_Keeps_It()
  {
    // The restored per-workspace pick is the user's choice and is never overwritten.
    SessionModelPreferences preferences = new() { ModelIds = ["minimax/minimax-m3.1-flash:free"] };
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "openrouter/auto", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    Assert.Equal(["minimax/minimax-m3.1-flash:free"], preferences.ModelIds);
    Assert.Equal("minimax/minimax-m3.1-flash:free", vm.Status.ModelId);
  }

  /// <summary>A choice stated as one value changes only the members it states: a launch that
  ///     names only a model keeps the workspace's routing variant, retention tier, effort, and
  ///     sampling knobs instead of silently dropping them.</summary>
  [Fact]
  public void ApplyModelChoice_WithAChoice_KeepsEveryMemberItDoesNotState()
  {
    SessionModelPreferences preferences = new()
    {
      Entries = [new ModelSelectionEntry("stored/model")],
      ModelVariant = ModelVariant.Nitro,
      Retention = RetentionPolicy.SafetyRetention,
      ReasoningEffort = ReasoningEffort.High,
      Temperature = 0.4f,
    };
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "openrouter/auto", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyModelChoice(ModelChoice.For("named/model"));

    Assert.Equal(["named/model"], preferences.ModelIds);
    Assert.Equal(ModelVariant.Nitro, preferences.ModelVariant);
    Assert.Equal(RetentionPolicy.SafetyRetention, preferences.Retention);
    Assert.Equal(ReasoningEffort.High, preferences.ReasoningEffort);
    Assert.Equal(0.4f, preferences.Temperature);
    Assert.Equal("named/model", vm.Status.ModelId);
    Assert.Equal(ModelVariants.Describe(ModelVariant.Nitro), vm.Status.ServingVariant);
    Assert.Equal("safety retention only", vm.Status.ServingRetention);
    Assert.Equal("High", vm.Status.Effort);
  }

  /// <summary>A choice that states the variant and tier changes them too, and the status bar
  ///     names the tier in force.</summary>
  [Fact]
  public void ApplyModelChoice_WithAChoice_SetsEveryMemberItStates()
  {
    SessionModelPreferences preferences = new() { ModelVariant = ModelVariant.Nitro };
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "openrouter/auto", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyModelChoice(ModelChoice.Create(
        entries: [new ModelSelectionEntry("named/model")],
        variant: ModelVariant.Cheapest,
        retention: RetentionPolicy.RetentionAndTraining).Value!);

    Assert.Equal(ModelVariant.Cheapest, preferences.ModelVariant);
    Assert.Equal(RetentionPolicy.RetentionAndTraining, preferences.Retention);
    Assert.Equal(ModelVariants.Describe(ModelVariant.Cheapest), vm.Status.ServingVariant);
    Assert.Equal("retention and training allowed", vm.Status.ServingRetention);
  }

  [Fact]
  public void ApplyModelChoice_Without_Preferences_Notices_Unavailable()
  {
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "test/model", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo" });

    vm.ApplyModelChoice(["anthropic/claude"]);

    Assert.Equal("test/model", vm.Status.ModelId); // untouched
    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("unavailable", notice.Text, StringComparison.Ordinal);
  }


  // ── 6. Effort picker choice ───────────────────────────────────────────────

  [Fact]
  public void ApplyEffortChoice_Sets_Preference_And_Announces()
  {
    SessionModelPreferences preferences = new();
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "test/model", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    vm.ApplyEffortChoice(ReasoningEffort.ExtraHigh);

    Assert.Equal(ReasoningEffort.ExtraHigh, preferences.ReasoningEffort);
    Assert.Equal("Extra High", vm.Status.Effort);
    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("Extra High", notice.Text, StringComparison.Ordinal);
    Assert.Contains("next turn", notice.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void ApplyEffortChoice_Default_Clears_Preference_And_Announces()
  {
    SessionModelPreferences preferences = new() { ReasoningEffort = ReasoningEffort.High };
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "test/model", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo", ModelPreferences = preferences });

    Assert.Equal("High", vm.Status.Effort); // the seeded preference drives the initial status

    vm.ApplyEffortChoice(null);

    Assert.Null(preferences.ReasoningEffort);
    Assert.Equal("Model default", vm.Status.Effort);
    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("model default", notice.Text, StringComparison.Ordinal);
  }

  [Fact]
  public void ApplyEffortChoice_Without_Preferences_Notices_Unavailable()
  {
    AgentSessionViewModel vm = new(
        (_, _, _, _) => Task.FromResult(Result.Success("")),
        new RecordingLifecycle(new StubStore()), AgentId.NewId(), new Conversation(),
        "test/model", new AgentSessionViewModelOptions { WorkspaceRoot = @"C:\work\demo" });

    vm.ApplyEffortChoice(ReasoningEffort.High);

    NoticeEntry notice = Assert.IsType<NoticeEntry>(vm.Transcript.Entries[^1]);
    Assert.Contains("unavailable", notice.Text, StringComparison.Ordinal);
  }
}
