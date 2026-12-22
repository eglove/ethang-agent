using System.ComponentModel;
using Avalonia.Controls;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The diff pane's control: one read-only editor carrying the patch, a gutter that
///     numbers the file's own lines, a renderer that paints changed lines, and the syntax
///     grammar for the file's extension.
///     <para>THE DOCUMENT IS THE CODE, not the patch text: the sign and the line numbers live in
///     the gutter so the grammar tokenizes the code it was written for.</para></summary>
internal partial class GitDiffView : UserControl
{
  private readonly TextEditor? _editor;
  private readonly DiffGutter _gutter = new();
  private readonly DiffLineBackgroundRenderer _background = new();
  private readonly DiffHunkColorizer _colorizer = new();
  private TextMate.Installation? _highlighting;
  private GitDiffViewModel? _bound;

  public GitDiffView()
  {
    InitializeComponent();
    _editor = this.FindControl<TextEditor>("DiffEditor");
    if (_editor is not null)
    {
      EditorPresentation.Apply(_editor);
      _highlighting = ScriptHighlighting.InstallForExtension(_editor, extension: null);
      _editor.TextArea.LeftMargins.Add(_gutter);
      _editor.TextArea.TextView.BackgroundRenderers.Add(_background);
      _editor.TextArea.TextView.LineTransformers.Add(_colorizer);
    }

    DataContextChanged += OnDataContextChanged;
    DetachedFromVisualTree += OnDetachedFromVisualTree;
  }

  /// <summary>Follows the view-model the pane is bound to.</summary>
  private void OnDataContextChanged(object? sender, EventArgs e)
  {
    _bound?.PropertyChanged -= OnViewModelPropertyChanged;
    _bound = DataContext as GitDiffViewModel;
    _bound?.PropertyChanged += OnViewModelPropertyChanged;
    Render();
  }

  /// <summary>Re-renders when the patch or its grammar changes. The line model and the text are
  ///     written together by the view-model, so one of the two arriving means both have.</summary>
  private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
  {
    if (e.PropertyName is nameof(GitDiffViewModel.Text)
        or nameof(GitDiffViewModel.Lines)
        or nameof(GitDiffViewModel.LanguageExtension))
    {
      Render();
    }
  }

  /// <summary>Copies the view-model's patch into the editor and hands the line model to the
  ///     gutter, the renderer, and the colorizer.</summary>
  private void Render()
  {
    if (_editor is null)
    {
      return;
    }

    GitDiffViewModel? model = _bound;
    string text = model?.Text ?? string.Empty;
    if (!string.Equals(_editor.Text, text, StringComparison.Ordinal))
    {
      _editor.Text = text;
    }

    IReadOnlyList<ToolDomain.GitPatchLine> lines = model?.Lines ?? [];
    _gutter.SetLines(lines);
    _background.SetLines(lines);
    _colorizer.SetLines(lines);
    if (_highlighting is not null)
    {
      ScriptHighlighting.SetGrammar(_highlighting, model?.LanguageExtension);
    }

    _editor.TextArea.TextView.Redraw();
  }

  /// <summary>Releases the highlighting and the view-model subscription when the view leaves
  ///     the tree.</summary>
  private void OnDetachedFromVisualTree(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
  {
    _bound?.PropertyChanged -= OnViewModelPropertyChanged;
    _bound = null;
    _highlighting?.Dispose();
    _highlighting = null;
  }
}
