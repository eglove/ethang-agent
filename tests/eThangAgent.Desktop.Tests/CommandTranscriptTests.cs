using eThangAgent.Desktop.ViewModels;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

public class CommandTranscriptTests
{
  [Fact]
  public void AddCommandResult_ShowsTailAndStatus()
  {
    TranscriptViewModel transcript = new();
    CommandRun run = new(7, "git status", 0, false, "line1\nline2\nline3", DateTimeOffset.UtcNow);

    transcript.AddCommandResult(run);

    CommandResultEntry entry = Assert.IsType<CommandResultEntry>(transcript.Entries[^1]);
    Assert.Equal(7, entry.RunId);
    Assert.Equal(0, entry.ExitCode);
    Assert.False(entry.TimedOut);
    Assert.False(entry.Truncated);
    Assert.Contains("line3", entry.OutputDisplay, StringComparison.Ordinal);
  }

  [Fact]
  public void AddCommandResult_TruncatesLongOutputToTail()
  {
    TranscriptViewModel transcript = new();
    string[] lines = [.. Enumerable.Range(1, 50).Select(i => $"line {i}")];
    CommandRun run = new(8, "big", 0, false, string.Join("\n", lines), DateTimeOffset.UtcNow);

    transcript.AddCommandResult(run, tailLines: 10);

    CommandResultEntry entry = Assert.IsType<CommandResultEntry>(transcript.Entries[^1]);
    Assert.True(entry.Truncated);
    Assert.Contains("line 50", entry.OutputDisplay, StringComparison.Ordinal);
    Assert.DoesNotContain("line 40\n", entry.OutputDisplay, StringComparison.Ordinal);
  }

  [Fact]
  public void EmptyOutput_DisplaysNoOutputPlaceholder()
  {
    TranscriptViewModel transcript = new();
    CommandRun run = new(9, "silent", 0, false, "", DateTimeOffset.UtcNow);

    transcript.AddCommandResult(run);

    CommandResultEntry entry = Assert.IsType<CommandResultEntry>(transcript.Entries[^1]);
    Assert.Equal("(no output)", entry.OutputDisplay);
  }

  [Theory]
  [InlineData(0, false)]
  [InlineData(3, true)]
  [InlineData(-1, true)]
  public void StatusLine_ReflectsOutcome(int exitCode, bool timedOut)
  {
    CommandRun run = new(2, "x", exitCode, timedOut, "", DateTimeOffset.UtcNow);
    TranscriptViewModel transcript = new();

    transcript.AddCommandResult(run);

    CommandResultEntry entry = Assert.IsType<CommandResultEntry>(transcript.Entries[^1]);
    Assert.Equal(timedOut || exitCode != 0, entry.TimedOut || entry.ExitCode != 0);
  }

  /// <summary>The card lands when the command STARTS and grows as the process writes: the
  ///     lines are in the card while the run is still going, and the exit code lands when it
  ///     ends.</summary>
  [Fact]
  public void LiveCommandCard_ShowsLinesAsTheyArrive_ThenTheExitCode()
  {
    TranscriptViewModel transcript = new();
    CommandRunHandle handle = transcript.BeginCommandResult("dotnet build");

    transcript.AppendCommandOutput(handle, "restore done");
    transcript.AppendCommandOutput(handle, "build failed");

    CommandResultEntry live = Assert.IsType<CommandResultEntry>(transcript.Entries[^1]);
    Assert.Contains("restore done", live.OutputDisplay, StringComparison.Ordinal);
    Assert.Contains("build failed", live.OutputDisplay, StringComparison.Ordinal);
    Assert.True(live.Running);

    transcript.CompleteCommandResult(handle, new CommandRun(4, "dotnet build", 1, false,
        "restore done\nbuild failed", DateTimeOffset.UtcNow));

    CommandResultEntry done = Assert.IsType<CommandResultEntry>(transcript.Entries[^1]);
    Assert.False(done.Running);
    Assert.Equal(4, done.RunId);
    Assert.Equal(1, done.ExitCode);
    Assert.Contains("build failed", done.OutputDisplay, StringComparison.Ordinal);
  }

  [Fact]
  public void LiveCommandCard_BoundsTheDisplayedTail_AndSaysItTruncated()
  {
    TranscriptViewModel transcript = new();
    CommandRunHandle handle = transcript.BeginCommandResult("big", tailLines: 3);

    foreach (string line in new[] { "one", "two", "three", "four", "five" })
    {
      transcript.AppendCommandOutput(handle, line);
    }

    CommandResultEntry live = Assert.IsType<CommandResultEntry>(transcript.Entries[^1]);
    Assert.True(live.Truncated);
    Assert.Contains("five", live.OutputDisplay, StringComparison.Ordinal);
    Assert.DoesNotContain("one", live.OutputDisplay, StringComparison.Ordinal);
  }

  [Fact]
  public void FailedCommandCard_StatesTheFailure()
  {
    TranscriptViewModel transcript = new();
    CommandRunHandle handle = transcript.BeginCommandResult("boom");

    transcript.FailCommandResult(handle, "no shell on this machine");

    CommandResultEntry failed = Assert.IsType<CommandResultEntry>(transcript.Entries[^1]);
    Assert.False(failed.Running);
    Assert.Contains("no shell on this machine", failed.StatusLine, StringComparison.Ordinal);
  }
}
