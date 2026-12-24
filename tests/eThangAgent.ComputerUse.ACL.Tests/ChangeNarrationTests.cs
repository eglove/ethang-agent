using eThangAgent.ToolDomain;

namespace eThangAgent.ComputerUse.ACL.Tests;

/// <summary>Narration: the watcher's change gate asks the narration seam to put one
///     recorded change into words, and the words are stored on the entry the change
///     summary renders.</summary>
public class ChangeNarrationTests
{
  private static readonly DateTimeOffset At = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

  private static LedgerElementRef El(string role, string title) => new(role, title, [0, 0, 10, 10], null);

  private static (WindowChangeLog Log, ChangeEntry Entry) OneChange()
  {
    WindowChangeLog log = new();
    _ = log.Observe([El("Button", "OK")], At);
    ChangeEntry entry = log.Observe([El("Button", "OK"), El("Text", "Saved")], At.AddSeconds(1))!;
    return (log, entry);
  }

  [Fact]
  public void AttachNarration_StoresTheWordsOnTheEntry()
  {
    (WindowChangeLog log, ChangeEntry entry) = OneChange();
    log.AttachNarration(entry.Sequence, "a Saved label appeared");
    Assert.Equal("a Saved label appeared", log.Snapshot()[0].Narration);
  }

  [Fact]
  public void AttachNarration_UnknownSequence_ChangesNothing()
  {
    (WindowChangeLog log, _) = OneChange();
    log.AttachNarration(99, "text");
    Assert.Null(log.Snapshot()[0].Narration);
  }

  [Fact]
  public void Renderer_ShowsTheNarrationLine()
  {
    ChangeEntry entry = new(At, "w-1", 1, [El("Text", "Saved")], [], false, "a Saved label appeared");
    string text = ChangeSummaryRenderer.Render([entry]);
    Assert.Contains("what changed: a Saved label appeared", text, StringComparison.Ordinal);
  }

  [Fact]
  public void Renderer_OmitsTheNarrationLine_WhenTheChangeHasNoWords()
  {
    ChangeEntry entry = new(At, "w-1", 1, [El("Text", "Saved")], [], false);
    Assert.DoesNotContain("what changed:", ChangeSummaryRenderer.Render([entry]), StringComparison.Ordinal);
  }

  [Fact]
  public async Task Narrate_StoresTheSeamsWordsOnTheChange()
  {
    (WindowChangeLog log, ChangeEntry entry) = OneChange();
    ChangeNarration narration = new(new ScriptedNarrator("a Saved label appeared"), "app pid=1234");
    await narration.NarrateAsync(log, entry, TestContext.Current.CancellationToken);
    Assert.Equal("a Saved label appeared", log.Snapshot()[0].Narration);
  }

  [Fact]
  public async Task Narrate_SeamWithNothingToSay_LeavesTheEntryUnnarrated()
  {
    (WindowChangeLog log, ChangeEntry entry) = OneChange();
    ChangeNarration narration = new(new ScriptedNarrator(null), "app pid=1234");
    await narration.NarrateAsync(log, entry, TestContext.Current.CancellationToken);
    Assert.Null(log.Snapshot()[0].Narration);
  }

  [Fact]
  public async Task Narrate_SeamThatFails_LeavesTheEntryUnnarrated()
  {
    (WindowChangeLog log, ChangeEntry entry) = OneChange();
    ChangeNarration narration = new(new ThrowingNarrator(), "app pid=1234");
    await narration.NarrateAsync(log, entry, TestContext.Current.CancellationToken);
    Assert.Null(log.Snapshot()[0].Narration);
  }

  [Fact]
  public async Task Narrate_OneAtATime_SkipsAChangeThatArrivesWhileOneIsInFlight()
  {
    (WindowChangeLog log, ChangeEntry first) = OneChange();
    ChangeEntry second = log.Observe([El("Button", "OK")], At.AddSeconds(2))!;
    GatedNarrator seam = new();
    ChangeNarration narration = new(seam, "app pid=1234");
    Task inFlight = narration.NarrateAsync(log, first, TestContext.Current.CancellationToken);
    await narration.NarrateAsync(log, second, TestContext.Current.CancellationToken);
    seam.Release("the first change");
    await inFlight.ConfigureAwait(true);
    Assert.Equal("the first change", log.Snapshot()[0].Narration);
    Assert.Null(log.Snapshot()[1].Narration);
  }

  [Fact]
  public async Task Narrate_AsksTheSeamAboutWhatTheChangeAddedAndRemoved()
  {
    WindowChangeLog log = new();
    _ = log.Observe([El("Button", "OK"), El("Text", "Saving...")], At);
    ChangeEntry entry = log.Observe([El("Button", "OK"), El("Text", "Saved")], At.AddSeconds(1))!;
    CapturingNarrator seam = new();
    ChangeNarration narration = new(seam, "app pid=1234");
    await narration.NarrateAsync(log, entry, TestContext.Current.CancellationToken);
    Assert.Equal("app pid=1234", seam.Request!.Window);
    Assert.Equal("w-1", seam.Request.StateId);
    Assert.Equal("Saved", Assert.Single(seam.Request.Added).Title);
    Assert.Equal("Saving...", Assert.Single(seam.Request.Removed).Title);
  }

  [Fact]
  public async Task Narrate_AsksTheSeamAboutThePixelChange()
  {
    WindowChangeLog log = new();
    _ = log.ObserveRaster(new RasterSample(40, 40, 4, 4, [.. Enumerable.Repeat((byte)10, 4 * 4 * 3)]), At);
    ChangeEntry entry = log.ObserveRaster(
        new RasterSample(40, 40, 4, 4, [.. Enumerable.Repeat((byte)200, 4 * 4 * 3)]), At.AddSeconds(1))!;
    CapturingNarrator seam = new();
    ChangeNarration narration = new(seam, "app pid=1234");
    await narration.NarrateAsync(log, entry, TestContext.Current.CancellationToken);
    Assert.Equal(1.0, seam.Request!.RasterChangedFraction);
    Assert.Empty(seam.Request.Added);
  }

  [Fact]
  public async Task Narrate_SeamReportingNoSentence_StoresTheReasonOnTheChange()
  {
    (WindowChangeLog log, ChangeEntry entry) = OneChange();
    ChangeNarration narration = new(new NoSentenceNarrator("the model answered with reasoning only"), "app pid=1234");
    await narration.NarrateAsync(log, entry, TestContext.Current.CancellationToken);
    Assert.Null(log.Snapshot()[0].Narration);
    Assert.Equal("the model answered with reasoning only", log.Snapshot()[0].NarrationProblem);
  }

  [Fact]
  public void AttachNarrationProblem_UnknownSequence_ChangesNothing()
  {
    (WindowChangeLog log, _) = OneChange();
    log.AttachNarrationProblem(99, "no sentence");
    Assert.Null(log.Snapshot()[0].NarrationProblem);
  }

  [Fact]
  public void Renderer_ShowsTheNoSentenceLine_WhenTheModelWroteNone()
  {
    ChangeEntry entry = new(At, "w-1", 1, [El("Text", "Saved")], [], false)
    {
      NarrationProblem = "the model answered with reasoning only",
    };
    string text = ChangeSummaryRenderer.Render([entry]);
    Assert.Contains("what changed: (no sentence: the model answered with reasoning only)", text,
        StringComparison.Ordinal);
  }

  private sealed class ScriptedNarrator(string? words) : IChangeNarrator
  {
    public Task<NarrationOutcome> NarrateAsync(ChangeNarrationRequest request, CancellationToken ct = default)
        => Task.FromResult(words is null ? NarrationOutcome.Nothing : NarrationOutcome.Said(words));
  }

  private sealed class NoSentenceNarrator(string problem) : IChangeNarrator
  {
    public Task<NarrationOutcome> NarrateAsync(ChangeNarrationRequest request, CancellationToken ct = default)
        => Task.FromResult(NarrationOutcome.NoSentence(problem));
  }

  private sealed class ThrowingNarrator : IChangeNarrator
  {
    public Task<NarrationOutcome> NarrateAsync(ChangeNarrationRequest request, CancellationToken ct = default)
        => throw new InvalidOperationException("the seam is unavailable");
  }

  private sealed class CapturingNarrator : IChangeNarrator
  {
    public ChangeNarrationRequest? Request { get; private set; }

    public Task<NarrationOutcome> NarrateAsync(ChangeNarrationRequest request, CancellationToken ct = default)
    {
      Request = request;
      return Task.FromResult(NarrationOutcome.Said("words"));
    }
  }

  private sealed class GatedNarrator : IChangeNarrator
  {
    private readonly TaskCompletionSource<NarrationOutcome> _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release(string words) => _gate.TrySetResult(NarrationOutcome.Said(words));

    public Task<NarrationOutcome> NarrateAsync(ChangeNarrationRequest request, CancellationToken ct = default) => _gate.Task;
  }
}
