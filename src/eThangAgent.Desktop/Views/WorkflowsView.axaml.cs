using Avalonia.Controls;
using Avalonia.Interactivity;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The workbench's Workflows pane (D5): the workspace's workflow definitions, the
///     selected one's runs, the selected run's graph, and the script the graph renders.
///     <para>THE ONLY ACTIONS HERE ARE SELECTIONS. Opening a workflow and opening a run change
///     what the pane shows and nothing else; there is no handler that edits, adds or deletes a
///     step, because the script is the artifact and a second editable representation would drift
///     from it.</para>
///     <para>FIRE-AND-FORGET BY DESIGN: each click is a store read, and blocking the click
///     handler on it would freeze the shell for the read's duration.</para></summary>
internal partial class WorkflowsView : UserControl
{
  private WorkflowsViewViewModel? Vm => DataContext as WorkflowsViewViewModel;

  public WorkflowsView() => InitializeComponent();

  /// <summary>Opens one workflow: its runs, its script and its graph.</summary>
  private void OnWorkflowOpenClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: int workflowId } && Vm is { } vm)
    {
      _ = vm.SelectAsync(workflowId, CancellationToken.None);
    }
  }

  /// <summary>Draws one run's graph.</summary>
  private void OnRunOpenClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: int runId } && Vm is { } vm)
    {
      _ = vm.SelectRunAsync(runId, CancellationToken.None);
    }
  }
}
