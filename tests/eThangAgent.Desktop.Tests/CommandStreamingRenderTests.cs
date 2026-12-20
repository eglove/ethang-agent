using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using eThangAgent.Agent.Application;
using eThangAgent.AgentDomain;
using eThangAgent.ConversationDomain;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.SharedKernel;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>A ! command's output card lives in a view that is already on screen, so the lines
///     a running command writes reach the view's tail-follow path while the card grows.
///     <para>THE VIEW MUST BE ATTACHED FIRST: the tail-follow handler is subscribed when the
///     view enters the tree, so a card built before the view exists exercises none of it.</para></summary>
[Trait("Category", "Process")]
public class CommandStreamingRenderTests
{
  /// <summary>Writes its output the way a real shell run does — one line per callback, before
  ///     the run returns — so the card's stream path is exercised end to end.</summary>
  private sealed class LineByLineCommandRunner(params string[] lines) : IUserCommandRunner
  {
    public Task<Result<CommandRun>> RunAsync(string command, Action<string>? onOutputLine = null,
        CancellationToken ct = default)
    {
      _ = ct;
      foreach (string line in lines)
      {
        onOutputLine?.Invoke(line);
      }

      return Task.FromResult(Result.Success(new CommandRun(7, command, 0, false,
          string.Join("\n", lines), DateTimeOffset.UtcNow)));
    }
  }

  private static AgentSessionViewModel BuildStreamingViewModel()
  {
    RecordingLifecycle lifecycle = new(new StubStore());
    return new AgentSessionViewModel(
        (_, _, _, _) => Task.FromResult(Result.Success("ok")),
        lifecycle, AgentId.NewId(), new Conversation(),
        "test/model",
        new AgentSessionViewModelOptions
        {
          WorkspaceRoot = @"C:\work\demo",
          CommandRunner = new LineByLineCommandRunner("first line", "second line"),
        });
  }

  private static Window Show(AgentSessionViewModel vm)
  {
    Window window = new() { Width = 900, Height = 600, Content = new AgentView { DataContext = vm } };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return window;
  }

  [AvaloniaFact]
  public async Task ACommandThatStreamsOutput_LandsEveryLineInItsCard_AndTheViewSurvives()
  {
    AgentSessionViewModel vm = BuildStreamingViewModel();
    Window window = Show(vm);

    await vm.SubmitAsync("! git status").ConfigureAwait(true);
    Dispatcher.UIThread.RunJobs();

    CommandResultEntry card = Assert.Single(vm.Transcript.Entries.OfType<CommandResultEntry>());
    Assert.False(card.Running);
    Assert.Equal(0, card.ExitCode);
    Assert.Contains("first line", card.OutputDisplay, StringComparison.Ordinal);
    Assert.Contains("second line", card.OutputDisplay, StringComparison.Ordinal);
    window.Close();
  }

  [AvaloniaFact]
  public void ACommandCardThatGrows_WhileTheReaderIsStuckToTheBottom_StaysOnScreen()
  {
    AgentSessionViewModel vm = BuildStreamingViewModel();
    Window window = Show(vm);

    vm.Transcript.AddCommandRun("git status");
    CommandRunHandle card = vm.Transcript.BeginCommandResult("git status");
    vm.Transcript.AppendCommandOutput(card, "first line");
    vm.Transcript.AppendCommandOutput(card, "second line");
    vm.Transcript.CompleteCommandResult(card, new CommandRun(7, "git status", 0, false,
        "first line\nsecond line", DateTimeOffset.UtcNow));
    Dispatcher.UIThread.RunJobs();

    CommandResultEntry entry = Assert.Single(vm.Transcript.Entries.OfType<CommandResultEntry>());
    Assert.Contains("second line", entry.OutputDisplay, StringComparison.Ordinal);
    window.Close();
  }
}
