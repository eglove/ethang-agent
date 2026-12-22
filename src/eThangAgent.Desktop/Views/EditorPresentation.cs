using Avalonia.Media;
using AvaloniaEdit;

namespace eThangAgent.Desktop.Views;

/// <summary>Applies the app's presentation to an AvaloniaEdit editor: the brush a link in the
///     text is drawn with, in place of the control's own pure blue, which does not read on the
///     dark editor background.</summary>
internal static class EditorPresentation
{
  /// <summary>The brush an editor draws a recognised link with.</summary>
  internal static readonly IBrush LinkForeground = Brush.Parse("#7AA2FF");

  /// <summary>Sets the link brush on one editor.</summary>
  /// <param name="editor">The editor to style.</param>
  public static void Apply(TextEditor editor)
  {
    ArgumentNullException.ThrowIfNull(editor);
    editor.TextArea.TextView.LinkTextForegroundBrush = LinkForeground;
  }
}
