using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Views;

/// <summary>One cell's whole value in its own window: a read-only editor carrying the text,
///     the grammar for the language the view-model read out of it, a word-wrap toggle, and
///     a copy action. Escape closes the window.</summary>
internal partial class CellValueWindow : Window
{
  private readonly TextEditor? _editor;
  private readonly CellValueViewModel? _model;
  private TextMate.Installation? _highlighting;

  public CellValueWindow() => InitializeComponent();

  public CellValueWindow(CellValueViewModel vm) : this()
  {
    ArgumentNullException.ThrowIfNull(vm);
    _model = vm;
    DataContext = vm;
    _editor = this.FindControl<TextEditor>("ValueEditor");
    if (_editor is not null)
    {
      EditorPresentation.Apply(_editor);
      _highlighting = ScriptHighlighting.InstallForExtension(_editor, vm.LanguageExtension);
      _editor.Text = vm.Text;
    }

    KeyDown += OnWindowKeyDown;
    Closed += OnWindowClosed;
  }

  /// <summary>Escape dismisses the window.</summary>
  private void OnWindowKeyDown(object? sender, KeyEventArgs e)
  {
    if (e.Key == Key.Escape)
    {
      e.Handled = true;
      Close();
    }
  }

  /// <summary>Switches the editor between wrapped and horizontally scrolling text.</summary>
  private void OnWrapClick(object? sender, RoutedEventArgs e)
  {
    if (_editor is not null && sender is CheckBox box)
    {
      _editor.WordWrap = box.IsChecked == true;
    }
  }

  /// <summary>Copies the whole value to the clipboard.</summary>
  private void OnCopyClick(object? sender, RoutedEventArgs e)
  {
    if (_model is { } model && GetTopLevel(this)?.Clipboard is { } clipboard)
    {
      _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, model.Text);
    }
  }

  private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

  /// <summary>Releases the highlighting when the window closes.</summary>
  private void OnWindowClosed(object? sender, EventArgs e)
  {
    _highlighting?.Dispose();
    _highlighting = null;
  }
}
