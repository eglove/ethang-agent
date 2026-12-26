using System.Net;
using System.Text;
using eThangAgent.ToolDomain;
using HtmlAgilityPack;

namespace eThangAgent.Web.ACL;

/// <summary>Structural parsers for the three engines' HTML result pages. Each parser reads
///     the engine's result blocks, decodes its redirect wrappers to the destination URL, and
///     drops anything that is not an absolute http/https link or has no title. Parsing is
///     defensive: a page whose markup does not match yields an empty list, never an
///     exception.</summary>
internal static class SearchResultParser
{
  public static IReadOnlyList<WebSearchResult> ParseDuckDuckGo(string html)
  {
    HtmlDocument doc = Load(html);
    List<WebSearchResult> results = [];
    HtmlNodeCollection? blocks = doc.DocumentNode.SelectNodes(
        "//div[contains(concat(' ', normalize-space(@class), ' '), ' result ') and not(contains(@class, 'result--ad'))]");
    if (blocks is null)
    {
      return results;
    }

    foreach (HtmlNode block in blocks)
    {
      HtmlNode? anchor = block.SelectSingleNode(".//a[contains(@class, 'result__a')]");
      if (anchor is null)
      {
        continue;
      }

      Uri? url = ToHttpUri(ResolveDuckDuckGoHref(anchor.GetAttributeValue("href", string.Empty)));
      string title = Clean(anchor.InnerText);
      if (url is null || title.Length == 0)
      {
        continue;
      }

      HtmlNode? snippetNode = block.SelectSingleNode(".//*[contains(@class, 'result__snippet')]");
      string snippet = snippetNode is null ? string.Empty : Clean(snippetNode.InnerText);
      results.Add(new WebSearchResult(title, url, snippet));
    }

    return results;
  }

  public static IReadOnlyList<WebSearchResult> ParseBing(string html)
  {
    HtmlDocument doc = Load(html);
    List<WebSearchResult> results = [];
    HtmlNodeCollection? blocks = doc.DocumentNode.SelectNodes("//li[contains(@class, 'b_algo')]");
    if (blocks is null)
    {
      return results;
    }

    foreach (HtmlNode block in blocks)
    {
      HtmlNode? anchor = block.SelectSingleNode(".//h2//a");
      if (anchor is null)
      {
        continue;
      }

      Uri? url = ToHttpUri(ResolveBingHref(anchor.GetAttributeValue("href", string.Empty)));
      string title = Clean(anchor.InnerText);
      if (url is null || title.Length == 0)
      {
        continue;
      }

      HtmlNode? snippetNode = block.SelectSingleNode(".//p[contains(@class, 'b_lineclamp')]")
          ?? block.SelectSingleNode(".//div[contains(@class, 'b_caption')]//p");
      string snippet = snippetNode is null ? string.Empty : Clean(snippetNode.InnerText);
      results.Add(new WebSearchResult(title, url, snippet));
    }

    return results;
  }

  public static IReadOnlyList<WebSearchResult> ParseBrave(string html)
  {
    HtmlDocument doc = Load(html);
    List<WebSearchResult> results = [];
    HtmlNodeCollection? anchors = doc.DocumentNode.SelectNodes(
        "//a[@href][.//div[contains(@class, 'search-snippet-title')]]");
    if (anchors is null)
    {
      return results;
    }

    foreach (HtmlNode anchor in anchors)
    {
      Uri? url = ToHttpUri(anchor.GetAttributeValue("href", string.Empty));
      HtmlNode? titleNode = anchor.SelectSingleNode(".//div[contains(@class, 'search-snippet-title')]");
      string title = titleNode is null ? string.Empty : Clean(titleNode.InnerText);
      if (url is null || title.Length == 0)
      {
        continue;
      }

      results.Add(new WebSearchResult(title, url, BraveSnippet(anchor)));
    }

    return results;
  }

  /// <summary>Decodes a DuckDuckGo result href: a direct URL passes through, and the
  ///     duckduckgo.com/l/?uddg=... wrapper yields the percent-encoded destination.</summary>
  public static string? ResolveDuckDuckGoHref(string href)
  {
    string text = href.Trim();
    if (text.StartsWith("//", StringComparison.Ordinal))
    {
      text = "https:" + text;
    }

    if (Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)
        && uri.Host.EndsWith("duckduckgo.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith("/l/", StringComparison.Ordinal))
    {
      string? target = QueryValue(uri, "uddg");
      return target is null ? null : Uri.UnescapeDataString(target);
    }

    return text;
  }

  /// <summary>Decodes a Bing result href: a direct URL passes through, and the
  ///     www.bing.com/ck/a?...&amp;u=a1&lt;base64url&gt; wrapper yields the destination.</summary>
  public static string? ResolveBingHref(string href)
  {
    string text = WebUtility.HtmlDecode(href).Trim();
    if (Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)
        && uri.Host.EndsWith("bing.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith("/ck/", StringComparison.Ordinal))
    {
      string? encoded = QueryValue(uri, "u");
      return encoded is not null && encoded.StartsWith("a1", StringComparison.Ordinal)
          ? DecodeBase64Url(encoded[2..])
          : null;
    }

    return text;
  }

  private static string BraveSnippet(HtmlNode anchor)
  {
    HtmlNode? sibling = NextElement(anchor);
    if (sibling is null || !sibling.GetAttributeValue("class", string.Empty).Contains("generic-snippet", StringComparison.Ordinal))
    {
      return string.Empty;
    }

    HtmlNode content = sibling.SelectSingleNode(".//div[contains(@class, 'content')]") ?? sibling;
    return Clean(content.InnerText);
  }

  private static HtmlNode? NextElement(HtmlNode node)
  {
    HtmlNode? next = node.NextSibling;
    while (next is not null && next.NodeType != HtmlNodeType.Element)
    {
      next = next.NextSibling;
    }

    return next;
  }

  private static HtmlDocument Load(string html)
  {
    HtmlDocument doc = new();
    doc.LoadHtml(html);
    return doc;
  }

  /// <summary>Decoded text with runs of whitespace collapsed to single spaces and the ends
  ///     trimmed.</summary>
  private static string Clean(string text)
  {
    string decoded = HtmlEntity.DeEntitize(text);
    StringBuilder sb = new(decoded.Length);
    bool pendingSpace = false;
    foreach (char c in decoded)
    {
      if (char.IsWhiteSpace(c))
      {
        pendingSpace = sb.Length > 0;
        continue;
      }

      if (pendingSpace)
      {
        _ = sb.Append(' ');
        pendingSpace = false;
      }

      _ = sb.Append(c);
    }

    return sb.ToString();
  }

  private static string? QueryValue(Uri uri, string name)
  {
    string query = uri.Query.TrimStart('?');
    foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
    {
      int equals = pair.IndexOf('=', StringComparison.Ordinal);
      if (equals > 0 && string.Equals(pair[..equals], name, StringComparison.Ordinal))
      {
        return Uri.UnescapeDataString(pair[(equals + 1)..]);
      }
    }

    return null;
  }

  private static string? DecodeBase64Url(string value)
  {
    string padded = value.Replace('-', '+').Replace('_', '/');
    int remainder = padded.Length % 4;
    if (remainder != 0)
    {
      padded += new string('=', 4 - remainder);
    }

    try
    {
      return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
    }
    catch (FormatException)
    {
      return null;
    }
  }

  private static Uri? ToHttpUri(string? href)
  {
    if (string.IsNullOrWhiteSpace(href))
    {
      return null;
    }

    string text = href.Trim();
    if (text.StartsWith("//", StringComparison.Ordinal))
    {
      text = "https:" + text;
    }

    return Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        ? uri
        : null;
  }
}
