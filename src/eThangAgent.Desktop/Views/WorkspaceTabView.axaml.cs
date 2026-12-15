using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>A workspace tab: the selected workspace view filling it.
///     <para>THE VIEW STRIP IS THE WINDOW'S, not the tab's: it sits on the window's top strip
///     beside the '+' that starts an agent, so the tab itself is the view and nothing else.</para>
///     <para>The agent grid's geometry comes from <see cref="AgentGridLayout"/> - a pure
///     function - and is applied on every layout pass, so the view never re-derives it and the
///     arithmetic is testable without a window.</para>
///     <para>Each cell hosts an unchanged <see cref="AgentView"/>, so every agent renders
///     live (D3) and carries its own chat input (D4) with no per-cell special casing.</para></summary>
internal partial class WorkspaceTabView : UserControl
{
  private AgentTabViewModel? Vm => DataContext as AgentTabViewModel;

  public WorkspaceTabView() => InitializeComponent();

  /// <summary>Closes one agent card through the grid's close seam: the shell stops the agent
  ///     and releases its host, then removes the card. A grid hosted with no shell renders no
  ///     close control, so an absent seam is a no-op rather than a half-close.</summary>
  private void OnDismissCellClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: AgentCellViewModel cell } && Vm?.CloseCellRequested is { } request)
    {
      _ = request(cell);
    }
  }
}
