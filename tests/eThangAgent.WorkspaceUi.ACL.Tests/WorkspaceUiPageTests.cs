using eThangAgent.WorkspaceUiDomain;
using Xunit;

namespace eThangAgent.WorkspaceUi.ACL.Tests;

/// <summary>The shell a workspace UI is served inside.</summary>
public sealed class WorkspaceUiPageTests
{
  /// <summary>The page loads the module, and is told its own API and credential.</summary>
  [Fact]
  public void Render_HandsThePageItsOriginAndToken()
  {
    string html = WorkspaceUiPage.Render(new WorkspaceUiBundle("export {}", null), "secret-token");

    // A navigation cannot present a header, so the module's URL carries the token.
    Assert.Contains("src=\"/ui/main.js?token=secret-token\"", html, StringComparison.Ordinal);
    Assert.Contains("\"api\":\"/v1\"", html, StringComparison.Ordinal);
    Assert.Contains("\"token\":\"secret-token\"", html, StringComparison.Ordinal);
    Assert.Contains("<div id=\"app\"></div>", html, StringComparison.Ordinal);
  }

  /// <summary>A bundle with no stylesheet links none.</summary>
  [Fact]
  public void Render_WhenTheBundleHasNoCss_LinksNoStylesheet()
  {
    string html = WorkspaceUiPage.Render(new WorkspaceUiBundle("export {}", null), null);

    Assert.DoesNotContain("stylesheet", html, StringComparison.Ordinal);
  }

  /// <summary>A bundle with a stylesheet links it.</summary>
  [Fact]
  public void Render_WhenTheBundleHasCss_LinksIt()
  {
    string html = WorkspaceUiPage.Render(new WorkspaceUiBundle("export {}", "h1 { color: red; }"),
        null);

    Assert.Contains("href=\"/ui/main.css\"", html, StringComparison.Ordinal);
  }

  /// <summary>A token carrying quotes cannot break out of the script it is written into.
  ///     </summary>
  [Fact]
  public void Render_WhenTheTokenCarriesQuotes_EscapesIt()
  {
    string html = WorkspaceUiPage.Render(new WorkspaceUiBundle("export {}", null),
        "a\"; alert(1); //");

    // The quote is JSON-escaped, so the value cannot terminate the string it is written into.
    Assert.Contains("token\":\"a\\u0022;", html, StringComparison.Ordinal);
    Assert.DoesNotContain("token\":\"a\";", html, StringComparison.Ordinal);
  }
}
