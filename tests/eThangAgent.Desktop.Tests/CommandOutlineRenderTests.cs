using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Desktop.Views;
using eThangAgent.ToolDomain;

namespace eThangAgent.Desktop.Tests;

/// <summary>A ! command in the chat is marked the way the input box marks command mode: the
///     same amber outline, so a shell command reads as a shell command and not as a turn.
///     <para>THE VISUAL TREE IS THE ASSERTION: a style class alone is invisible when no style
///     matches it, and the border brush is what the user actually sees.</para></summary>
[Trait("Category", "Process")]
public class CommandOutlineRenderTests
{
  private static readonly Color Amber = Color.Parse("#FFB454");

  private static Window Show(AgentSessionViewModel vm)
  {
    Window window = new() { Width = 900, Height = 600, Content = new AgentView { DataContext = vm } };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    return window;
  }

  private static List<Border> CommandFrames(Window window)
      => [.. window.GetVisualDescendants().OfType<Border>().Where(border => border.Name == "CommandFrame")];

  [AvaloniaFact]
  public void CommandEchoAndItsOutput_AreOutlinedInAmber()
  {
    AgentSessionViewModel vm = TestFixtures.CreateViewModel(marshalToUIThread: true);
    vm.Transcript.AddCommandRun("git status");
    vm.Transcript.AddCommandResult(new CommandRun(1, "git status", 0, false, "clean", DateTimeOffset.UtcNow));

    Window window = Show(vm);

    List<Border> frames = CommandFrames(window);
    Assert.Equal(2, frames.Count);
    Assert.All(frames, frame => Assert.Equal(Amber, ((ISolidColorBrush)frame.BorderBrush!).Color));
    window.Close();
  }

  [AvaloniaFact]
  public void AnOrdinaryMessage_IsNotOutlinedInAmber()
  {
    AgentSessionViewModel vm = TestFixtures.CreateViewModel(marshalToUIThread: true);
    vm.Transcript.AddUser("hello");

    Window window = Show(vm);

    Assert.Empty(CommandFrames(window));
    window.Close();
  }
}
