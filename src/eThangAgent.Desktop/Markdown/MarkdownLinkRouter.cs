using Avalonia;
using Avalonia.Controls;
using eThangAgent.Desktop.ViewModels;

namespace eThangAgent.Desktop.Markdown;

/// <summary>Routes one rendered markdown link: a target that names a file inside the window's
///     workspace opens it in the Files tab, an http(s) target goes to the OS browser, and
///     nothing else reaches the OS.
///     <para>ONE GATE FOR EVERY MARKDOWN SURFACE. The transcript blocks, a markdown file shown
///     in the Files tab, and any markdown a workspace UI renders all raise the same link
///     event, so the rule is decided here once.</para></summary>
internal static class MarkdownLinkRouter
{
  /// <summary>Routes a link raised by a markdown viewer.
  ///     <para>A LINK THAT IS NOT WEB AND NOT A WORKSPACE FILE IS REFUSED, which is what keeps
  ///     every scheme but http(s) from reaching the OS launcher.</para></summary>
  /// <param name="source">The viewer that raised the link.</param>
  /// <param name="url">The link target as the markdown carried it.</param>
  /// <returns>True when the link was handled here and must not reach the OS launcher.</returns>
  public static bool TryRoute(Visual? source, string url)
  {
    if (string.IsNullOrWhiteSpace(url))
    {
      return false;
    }

    if (IsWebLink(url))
    {
      return MarkdownLinkLauncher.TryOpen(url);
    }

    if (TopLevel.GetTopLevel(source)?.DataContext is not MainViewModel shell
        || shell.WorkspaceRoot is not { } root
        || !WorkspaceFileLink.TryParse(url, root, out WorkspaceFileLink link))
    {
      return true;
    }

    _ = shell.OpenFileAsync(link.FullPath, link.Line);
    return true;
  }

  /// <summary>True when the target is an http(s) URL, the only kind the OS browser opens.
  ///     </summary>
  /// <param name="url">The link target.</param>
  private static bool IsWebLink(string url) =>
      Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https";
}
