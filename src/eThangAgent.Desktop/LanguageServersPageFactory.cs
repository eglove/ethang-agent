using eThangAgent.Composition;
using eThangAgent.Desktop.ViewModels;
using eThangAgent.Lsp.ACL;
using eThangAgent.Storage.ACL;

namespace eThangAgent.Desktop;

/// <summary>Builds the language-servers page over the app's own seams: the immutable catalog,
///     the installer over the app preference store and the app's cache root, and workspace
///     detection. None of the three belongs to a session, so the settings window lists every
///     language with no agent open; the workspace root is carried only for the missing-language
///     answer. Returns null when the host wired no preference store, and the page then says so.
///     </summary>
internal static class LanguageServersPageFactory
{
  /// <summary>The page builder for one settings open, or null when no preference store was
  ///     wired.</summary>
  /// <param name="preferences">The app-scoped preference store the installed state lives in.</param>
  /// <param name="workspaceRoot">The workspace the window is bound to, or null when none is open.</param>
  public static Func<LanguageServersViewModel>? Create(IAppPreferenceStore? preferences,
      string? workspaceRoot)
  {
    if (preferences is null)
    {
      return null;
    }

    ILanguageServerCatalog catalog = LanguageServerCatalog.Default;
    IWorkspaceLanguageDetector detector = WorkspaceLanguageDetector.Default;
    ILanguageServerInstaller installer = new LanguageServerInstaller(
        catalog, preferences, LspServerInstaller.DefaultRoot);
    return () => new LanguageServersViewModel(catalog, installer, detector, workspaceRoot);
  }
}
