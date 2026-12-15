using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace eThangAgent.Desktop.Views;

/// <summary>Installs TextMate syntax highlighting on a read-only editor.
///     <para>ONE GRAMMAR REGISTRY FOR THE WHOLE APP: the grammar set loads once and every
///     editor shares it, so opening a file costs no grammar load.</para></summary>
internal static class ScriptHighlighting
{
  /// <summary>The C# language id in the TextMate grammar set.</summary>
  private const string CSharpLanguageId = "csharp";

  private static readonly Lazy<RegistryOptions> Options =
      new(() => new RegistryOptions(ThemeName.DarkPlus));

  /// <summary>Installs TextMate highlighting on one editor with the C# grammar.</summary>
  /// <param name="editor">The editor to colour.</param>
  public static TextMate.Installation Install(TextEditor editor)
  {
    ArgumentNullException.ThrowIfNull(editor);
    RegistryOptions options = Options.Value;
    TextMate.Installation installation = editor.InstallTextMate(options);
    installation.SetGrammar(options.GetScopeByLanguageId(CSharpLanguageId));
    return installation;
  }

  /// <summary>Installs TextMate highlighting on one editor and selects the grammar for a file
  ///     extension.</summary>
  /// <param name="editor">The editor to colour.</param>
  /// <param name="extension">The file extension without the dot, or null when the file has none.</param>
  public static TextMate.Installation InstallForExtension(TextEditor editor, string? extension)
  {
    ArgumentNullException.ThrowIfNull(editor);
    TextMate.Installation installation = editor.InstallTextMate(Options.Value);
    SetGrammar(installation, extension);
    return installation;
  }

  /// <summary>Selects the grammar for a file extension on an installed editor. An extension the
  ///     grammar set does not know clears the grammar rather than leaving the last file's
  ///     colouring on the new one.</summary>
  /// <param name="installation">The editor's TextMate installation.</param>
  /// <param name="extension">The file extension without the dot, or null when the file has none.</param>
  public static void SetGrammar(TextMate.Installation installation, string? extension)
  {
    ArgumentNullException.ThrowIfNull(installation);
    string scope = extension is { Length: > 0 } ? Options.Value.GetScopeByExtension(extension) : string.Empty;
    installation.SetGrammar(scope ?? string.Empty);
  }
}
