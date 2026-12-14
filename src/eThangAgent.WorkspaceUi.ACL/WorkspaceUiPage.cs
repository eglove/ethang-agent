using System.Text;
using System.Text.Json;
using eThangAgent.SharedKernel;
using eThangAgent.WorkspaceUiDomain;

namespace eThangAgent.WorkspaceUi.ACL;

/// <summary>The HTML shell a workspace UI is served inside.
///     <para>THE SHELL HANDS THE PAGE ITS OWN ORIGIN AND CREDENTIAL and nothing else. The
///     page is a plain HTTP client of the harness: it calls the same <c>/v1</c> surface any
///     other client calls, so a UI that works in the panel works unchanged in a browser.
///     </para>
///     <para>THE ASSET URLS CARRY THE TOKEN. A browser navigation cannot present an
///     Authorization header, so the shell and the module it loads are fetched with the token
///     in the query string. The token is minted per run and written nowhere, so it is a
///     credential a local process cannot read off disk.</para></summary>
public static class WorkspaceUiPage
{
  /// <summary>The path the shell is served on.</summary>
  public const string IndexPath = "/ui/";

  /// <summary>The path the compiled module is served on.</summary>
  public const string JavaScriptPath = "/ui/main.js";

  /// <summary>The path the compiled stylesheet is served on.</summary>
  public const string CssPath = "/ui/main.css";

  /// <summary>The path a rebuild is requested on.</summary>
  public const string RebuildPath = "/ui/rebuild";

  /// <summary>The path a directory listing is read from.</summary>
  public const string TreePath = "/ui/tree";

  /// <summary>The path one file's text is read from.</summary>
  public const string FilePath = "/ui/file";

  /// <summary>The query parameter a browser navigation carries the token in.</summary>
  public const string TokenParameter = "token";

  /// <summary>Renders the shell for one compiled bundle.</summary>
  /// <param name="bundle">The bundle the shell loads.</param>
  /// <param name="bearerToken">The token the page presents to the API, or null when the
  ///     server demands none.</param>
  /// <returns>The HTML document.</returns>
  public static string Render(WorkspaceUiBundle bundle, string? bearerToken)
  {
    ArgumentNullException.ThrowIfNull(bundle);

    StringBuilder html = new();
    _ = html.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n");
    _ = html.Append("<meta charset=\"utf-8\">\n");
    _ = html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");

    if (bundle.Css is not null)
    {
      _ = html.Append("<link rel=\"stylesheet\" href=\"")
          .Append(AssetUrl(CssPath, bearerToken)).Append("\">\n");
    }

    _ = html.Append("</head>\n<body>\n<div id=\"app\"></div>\n");

    // THE PAGE'S OWN ORIGIN AND CREDENTIAL, AS DATA. A UI never hardcodes a port: the
    // harness picks one per run, so the shell is the only place that knows it.
    _ = html.Append("<script>window.ethang = ")
        .Append(JsonSerializer.Serialize(Context(bearerToken)))
        .Append(";</script>\n");

    _ = html.Append("<script type=\"module\" src=\"")
        .Append(AssetUrl(JavaScriptPath, bearerToken))
        .Append("\"></script>\n</body>\n</html>\n");
    return html.ToString();
  }

  /// <summary>Renders the page shown when the source does not compile.
  ///     <para>A BROKEN UI IS STILL A UI TAB. The alternative is a blank pane that reads as a
  ///     harness failure, and the author needs the compiler's own words to fix the source.
  ///     </para></summary>
  /// <param name="error">The compiler's complaint.</param>
  /// <returns>The HTML document.</returns>
  public static string RenderFailure(DomainError error)
  {
    ArgumentNullException.ThrowIfNull(error);

    StringBuilder html = new();
    _ = html.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n");
    _ = html.Append("<meta charset=\"utf-8\">\n<style>\n");
    _ = html.Append("body { font-family: ui-monospace, monospace; background: #14141c; color: #e8e8f0;");
    _ = html.Append(" margin: 0; padding: 20px; }\nh1 { font-size: 14px; color: #ff8a65; margin: 0 0 12px; }\n");
    _ = html.Append("pre { white-space: pre-wrap; font-size: 12.5px; line-height: 1.5; margin: 0; }\n");
    _ = html.Append("</style>\n</head>\n<body>\n");
    _ = html.Append("<h1>").Append(Escape(error.Code)).Append("</h1>\n");
    _ = html.Append("<pre>").Append(Escape(error.Message)).Append("</pre>\n");
    _ = html.Append("</body>\n</html>\n");
    return html.ToString();
  }

  /// <summary>An asset's URL, carrying the token when the server demands one.</summary>
  /// <param name="path">The asset's path.</param>
  /// <param name="bearerToken">The token, or null when none is demanded.</param>
  /// <returns>The URL the shell references.</returns>
  private static string AssetUrl(string path, string? bearerToken) =>
      bearerToken is null
          ? path
          : path + "?" + TokenParameter + "=" + Uri.EscapeDataString(bearerToken);

  /// <summary>What the shell hands the page: where the API is, and what to present to it.
  ///     </summary>
  /// <param name="bearerToken">The token the page presents, or null when none is demanded.
  ///     </param>
  /// <returns>The object serialized into the page.</returns>
  private static Dictionary<string, string?> Context(string? bearerToken) =>
      new(StringComparer.Ordinal)
      {
        ["api"] = "/v1",
        ["token"] = bearerToken,
      };

  /// <summary>Escapes text for an HTML text node.</summary>
  /// <param name="text">The text to escape.</param>
  /// <returns>The escaped text.</returns>
  private static string Escape(string text) => text
      .Replace("&", "&amp;", StringComparison.Ordinal)
      .Replace("<", "&lt;", StringComparison.Ordinal)
      .Replace(">", "&gt;", StringComparison.Ordinal);
}
