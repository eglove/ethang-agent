using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>The Files view's right-hand panel: the read-only editor, the markdown renderer, the
///     image, the PDF pager, the Word blocks, and the PowerPoint slide list, with the grammar
///     and the line reveal installed here because each is a renderer over the editor rather
///     than a control in the tree.</summary>
internal partial class FileViewerView : UserControl
{
  private readonly TextEditor? _editor;
  private TextMate.Installation? _highlighting;
  private FileViewerViewModel? _bound;
  private string? _shownPath;

  public FileViewerView()
  {
    InitializeComponent();
    _editor = this.FindControl<TextEditor>("FileEditor");
    if (_editor is not null)
    {
      EditorPresentation.Apply(_editor);
      _highlighting = ScriptHighlighting.InstallForExtension(_editor, extension: null);
    }

    DataContextChanged += OnDataContextChanged;
    DetachedFromVisualTree += OnDetachedFromVisualTree;
  }

  /// <summary>Follows the view-model the panel is bound to.</summary>
  private void OnDataContextChanged(object? sender, EventArgs e)
  {
    _bound?.PropertyChanged -= OnViewModelPropertyChanged;
    _bound = DataContext as FileViewerViewModel;
    _bound?.PropertyChanged += OnViewModelPropertyChanged;
    Render();
  }

  /// <summary>Re-renders when the text or its grammar changes, and scrolls when a search result
  ///     asks for a line.</summary>
  private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
  {
    if (e.PropertyName is nameof(FileViewerViewModel.Text)
        or nameof(FileViewerViewModel.LanguageExtension))
    {
      Render();
    }
    else if (e.PropertyName == nameof(FileViewerViewModel.Reveal))
    {
      Reveal();
    }
  }

  /// <summary>Copies the text into the editor and installs the grammar for its extension.
  ///     <para>A RELOAD OF THE FILE ALREADY ON SCREEN KEEPS THE READER'S PLACE: the text is
  ///     replaced under them, so the scroll offset and the caret line carry across. A different
  ///     file starts at the top.</para></summary>
  private void Render()
  {
    if (_editor is null)
    {
      return;
    }

    FileViewerViewModel? model = _bound;
    string text = model?.Text ?? string.Empty;
    if (!string.Equals(_editor.Text, text, StringComparison.Ordinal))
    {
      Replace(_editor, text, model?.CurrentPath);
    }

    _shownPath = model?.CurrentPath;

    if (_highlighting is not null)
    {
      ScriptHighlighting.SetGrammar(_highlighting, model?.LanguageExtension);
    }
  }

  /// <summary>Puts new text in the editor. The file already on screen keeps the reader's place:
  ///     the scroll offset and the caret line carry across the replacement. A different file
  ///     starts at the top.</summary>
  /// <param name="editor">The editor holding the text.</param>
  /// <param name="text">The text to show.</param>
  /// <param name="path">The file the text belongs to.</param>
  private void Replace(TextEditor editor, string text, string? path)
  {
    bool sameFile = _shownPath is not null
        && string.Equals(_shownPath, path, StringComparison.OrdinalIgnoreCase);
    double offset = editor.VerticalOffset;
    int caretLine = editor.TextArea.Caret.Line;
    editor.Text = text;
    if (!sameFile)
    {
      editor.ScrollToHome();
      return;
    }

    editor.ScrollToVerticalOffset(offset);
    editor.TextArea.Caret.Line = Math.Clamp(caretLine, 1, Math.Max(1, editor.Document.LineCount));
  }

  /// <summary>Scrolls the editor to the line a search result named, clamped to the document, so
  ///     a line that no longer exists lands at the end rather than throwing.</summary>
  private void Reveal()
  {
    if (_editor is null || _bound?.Reveal is not { } reveal)
    {
      return;
    }

    int line = Math.Clamp(reveal.Line, 1, Math.Max(1, _editor.Document.LineCount));
    _editor.ScrollToLine(line);
    _editor.TextArea.Caret.Line = line;
    _editor.TextArea.Caret.Column = 0;
  }

  /// <summary>Shows the PDF page before the one on screen.</summary>
  private void OnPreviousPageClick(object? sender, RoutedEventArgs e)
  {
    if (_bound is { } vm)
    {
      _ = vm.ShowPdfPageAsync(vm.PdfPageNumber - 1);
    }
  }

  /// <summary>Shows the PDF page after the one on screen.</summary>
  private void OnNextPageClick(object? sender, RoutedEventArgs e)
  {
    if (_bound is { } vm)
    {
      _ = vm.ShowPdfPageAsync(vm.PdfPageNumber + 1);
    }
  }

  /// <summary>Shows one slide of the open deck. The row's Tag carries the row itself, so the
  ///     view never parses a slide number out of display text.</summary>
  private void OnSlideClick(object? sender, RoutedEventArgs e)
  {
    if (sender is Button { Tag: PptxSlideRowViewModel row } && _bound is { } vm)
    {
      _ = vm.ShowSlideAsync(row.Number);
    }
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
