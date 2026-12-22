using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The workbench's Workflows pane: the workspace's workflow definitions and scripts, the
///     selected workflow's runs, the selected run's graph and log, and the script the graph
///     renders.
///     <para>THE ONLY ACTIONS HERE ARE SELECTIONS. Opening a workflow and opening a run change
///     what the pane shows and nothing else; the script is the artifact and is never edited
///     here.</para>
///     <para>FIRE-AND-FORGET BY DESIGN: each click is a store read, and blocking the click
///     handler on it would freeze the shell for the read's duration.</para></summary>
internal partial class WorkflowsView : UserControl
{
  private readonly TextEditor? _scriptEditor;
  private TextMate.Installation? _highlighting;
  private WorkflowsViewViewModel? _bound;

  private WorkflowsViewViewModel? Vm => DataContext as WorkflowsViewViewModel;

  public WorkflowsView()
  {
    InitializeComponent();
    _scriptEditor = this.FindControl<TextEditor>("WorkflowScriptEditor");
    if (_scriptEditor is not null)
    {
      EditorPresentation.Apply(_scriptEditor);
      _highlighting = ScriptHighlighting.Install(_scriptEditor);
    }

    DataContextChanged += OnDataContextChanged;
    DetachedFromVisualTree += OnDetachedFromVisualTree;
  }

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

  /// <summary>Follows the view-model the view is bound to, so the script editor shows the open
  ///     workflow's script.</summary>
  private void OnDataContextChanged(object? sender, EventArgs e)
  {
    _bound?.PropertyChanged -= OnViewModelPropertyChanged;
    _bound = DataContext as WorkflowsViewViewModel;
    _bound?.PropertyChanged += OnViewModelPropertyChanged;
    RenderScript();
  }

  /// <summary>Re-renders the script when the open workflow's script changes.</summary>
  private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
  {
    if (e.PropertyName == nameof(WorkflowsViewViewModel.Script))
    {
      RenderScript();
    }
  }

  /// <summary>Copies the view-model's script into the editor's document, verbatim.</summary>
  private void RenderScript()
  {
    if (_scriptEditor is null)
    {
      return;
    }

    string text = _bound?.Script ?? string.Empty;
    if (!string.Equals(_scriptEditor.Text, text, StringComparison.Ordinal))
    {
      _scriptEditor.Text = text;
    }
  }

  /// <summary>Releases the highlighting and the view-model subscription when the view leaves
  ///     the tree.</summary>
  private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
  {
    _bound?.PropertyChanged -= OnViewModelPropertyChanged;
    _bound = null;
    _highlighting?.Dispose();
    _highlighting = null;
  }
}
