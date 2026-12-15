using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace eThangAgent.Desktop.Views;

/// <summary>Installs TextMate syntax highlighting on a read-only script editor.
///     <para>ONE GRAMMAR REGISTRY FOR THE WHOLE APP: the grammar set loads once and every
///     editor shares it, so opening a script costs no grammar load.</para></summary>
internal static class ScriptHighlighting
{
  /// <summary>The C# language id in the TextMate grammar set.</summary>
  private const string CSharpLanguageId = "csharp";

  private static readonly Lazy<RegistryOptions> Options =
      new(() => new RegistryOptions(ThemeName.DarkPlus));

  /// <summary>Installs TextMate highlighting on one editor with the C# grammar.
  ///     <para>THE GRAMMAR IS THE TEXTMATE BUNDLE'S OWN C# GRAMMAR, so a script is coloured
  ///     by the same rules an editor colours C# with rather than by a local tokenizer.</para>
  ///     </summary>
  /// <param name="editor">The editor to colour.</param>
  public static TextMate.Installation Install(TextEditor editor)
  {
    ArgumentNullException.ThrowIfNull(editor);
    RegistryOptions options = Options.Value;
    TextMate.Installation installation = editor.InstallTextMate(options);
    installation.SetGrammar(options.GetScopeByLanguageId(CSharpLanguageId));
    return installation;
  }
}
