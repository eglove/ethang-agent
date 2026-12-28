using Avalonia.Controls;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The Running Agents window: a non-modal list of every live agent in this window,
///     so the user can watch them, open one in a cell, move one to the background, or stop
///     one while the main window stays usable.</summary>
internal partial class RunningAgentsWindow : Window
{
  public RunningAgentsWindow() => InitializeComponent();

  public RunningAgentsWindow(RunningAgentsViewModel vm) : this()
  {
    ArgumentNullException.ThrowIfNull(vm);
    DataContext = vm;
  }
}
