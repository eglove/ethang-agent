using CsCheck;

namespace eThangAgent.Web.ACL.Tests;

/// <summary>Parser contract for the three engines' HTML result pages: result extraction,
///     redirect decoding, ad and non-http filtering, and the property that arbitrary HTML
///     never throws and never yields a non-http result.</summary>
public class SearchResultParserTests
{
  private const string DuckDuckGoHtml = """
    <div class="result results_links results_links_deep web-result ">
      <div class="links_main links_deep result__body">
        <h2 class="result__title">
          <a rel="nofollow" class="result__a" href="https://indiankanoon.org/doc/165976746/">Section 56 in <b>The Rights of Persons with Disabilities Act, 2016</b></a>
        </h2>
        <a class="result__snippet" href="https://indiankanoon.org/doc/165976746/">Union of India - <b>Section</b> <b>56</b> in The Rights of Persons with Disabilities <b>Act</b>, <b>2016</b>.</a>
      </div>
    </div>
    <div class="result results_links_deep result--ad">
      <div class="links_main result__body">
        <h2 class="result__title"><a class="result__a" href="https://ads.example.com/">Sponsored</a></h2>
        <a class="result__snippet">Buy now</a>
      </div>
    </div>
    <div class="result results_links results_links_deep web-result">
      <div class="links_main links_deep result__body">
        <h2 class="result__title">
          <a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.org%2Fpage&amp;rut=abc">Example page</a>
        </h2>
        <a class="result__snippet">A wrapped link.</a>
      </div>
    </div>
    """;

  private const string BingHtml = """
    <ol id="b_results">
    <li class="b_algo" data-id iid=SERP.5334>
      <h2><a target="_blank" href="https://www.bing.com/ck/a?!&amp;&amp;p=63a5&amp;u=a1aHR0cHM6Ly9pbmRpYW5rYW5vb24ub3JnL2RvYy8xNjU5NzY3NDYv&amp;ntb=1" h="ID=SERP,5128.2"><strong>Section 56</strong> in The Rights of Persons with Disabilities <strong>Act</strong>, <strong>2016</strong></a></h2>
      <div class="b_caption"><p class="b_lineclamp2">Union of India - Section 56 in The Rights of Persons with Disabilities Act, 2016 56. Guidelines for assessment of specified …</p></div>
    </li>
    <li class="b_algo">
      <h2><a href="https://example.org/direct">Direct result</a></h2>
      <div class="b_caption"><p>Direct snippet</p></div>
    </li>
    </ol>
    """;

  private const string BraveHtml = """
    <a href="https://indiacode.nic.in/bitstream/123456789/15939/1/the_rights_of_persons_with_disabilities_act,_2016.pdf" class="svelte-xyz">
      <div class="site-name-content svelte-on1hvy"><div class="desktop-small-semibold t-secondary">India Code</div>
      <div class="url-wrapper svelte-on1hvy"><cite class="snippet-url">https://indiacode.nic.in</cite></div></div>
      <div class="title search-snippet-title line-clamp-1 svelte-14r20fy" title="India Code">India Code</div>
    </a>
    <div class="generic-snippet svelte-1cwdgg3"><div class="content desktop-default-regular t-primary line-clamp-dynamic svelte-1cwdgg3"><span class="svelte-1cwdgg3">We cannot provide a description for this page</span></div></div>
    <a href="https://example.org/second" class="svelte-xyz">
      <div class="title search-snippet-title svelte-14r20fy">Second result</div>
    </a>
    <div class="generic-snippet svelte-1cwdgg3"><div class="content svelte-1cwdgg3">Second snippet</div></div>
    <a href="javascript:void(0)" class="svelte-xyz"><div class="title search-snippet-title">Script link</div></a>
    """;

  [Fact]
  public void DuckDuckGo_ExtractsResults_SkipsAds_AndDecodesTheRedirect()
  {
    IReadOnlyList<WebSearchResult> results = SearchResultParser.ParseDuckDuckGo(DuckDuckGoHtml);

    Assert.Equal(2, results.Count);
    Assert.Equal("Section 56 in The Rights of Persons with Disabilities Act, 2016", results[0].Title);
    Assert.Equal(new Uri("https://indiankanoon.org/doc/165976746/"), results[0].Url);
    Assert.Equal("Union of India - Section 56 in The Rights of Persons with Disabilities Act, 2016.", results[0].Snippet);
    Assert.Equal("Example page", results[1].Title);
    Assert.Equal(new Uri("https://example.org/page"), results[1].Url);
  }

  [Fact]
  public void Bing_ExtractsResults_AndDecodesTheRedirectWrapper()
  {
    IReadOnlyList<WebSearchResult> results = SearchResultParser.ParseBing(BingHtml);

    Assert.Equal(2, results.Count);
    Assert.Equal("Section 56 in The Rights of Persons with Disabilities Act, 2016", results[0].Title);
    Assert.Equal(new Uri("https://indiankanoon.org/doc/165976746/"), results[0].Url);
    Assert.StartsWith("Union of India - Section 56", results[0].Snippet, StringComparison.Ordinal);
    Assert.Equal(new Uri("https://example.org/direct"), results[1].Url);
    Assert.Equal("Direct snippet", results[1].Snippet);
  }

  [Fact]
  public void Brave_ExtractsResults_WithFollowingSnippet_AndDropsNonHttpLinks()
  {
    IReadOnlyList<WebSearchResult> results = SearchResultParser.ParseBrave(BraveHtml);

    Assert.Equal(2, results.Count);
    Assert.Equal("India Code", results[0].Title);
    Assert.Equal(new Uri("https://indiacode.nic.in/bitstream/123456789/15939/1/the_rights_of_persons_with_disabilities_act,_2016.pdf"), results[0].Url);
    Assert.Equal("We cannot provide a description for this page", results[0].Snippet);
    Assert.Equal("Second result", results[1].Title);
    Assert.Equal("Second snippet", results[1].Snippet);
  }

  [Fact]
  public void EmptyOrGarbageHtml_YieldsNoResults()
  {
    Assert.Empty(SearchResultParser.ParseDuckDuckGo(string.Empty));
    Assert.Empty(SearchResultParser.ParseBing("<html><body>nothing</body></html>"));
    Assert.Empty(SearchResultParser.ParseBrave("<div>nothing</div>"));
  }

  [Fact]
  public void BingHref_WithoutTheA1Prefix_IsDropped() =>
      Assert.Null(SearchResultParser.ResolveBingHref("https://www.bing.com/ck/a?u=zzz"));

  [Fact]
  public void DuckDuckGoHref_WithNoUddgParam_IsDropped() =>
      Assert.Null(SearchResultParser.ResolveDuckDuckGoHref("https://duckduckgo.com/l/?rut=abc"));

  // Any HTML at all reaches the parsers from the live engines: the property is that nothing
  // throws and every result is a usable http/https link with a non-empty title.
  [Fact]
  [Trait("Category", "Property")]
  public void ArbitraryHtml_NeverThrows_AndYieldsOnlyHttpResults()
  {
    Gen.String.Sample(html =>
    {
      foreach (IReadOnlyList<WebSearchResult> results in new[]
      {
        SearchResultParser.ParseDuckDuckGo(html),
        SearchResultParser.ParseBing(html),
        SearchResultParser.ParseBrave(html),
      })
      {
        Assert.NotNull(results);
        foreach (WebSearchResult result in results)
        {
          Assert.True(result.Url.Scheme is "http" or "https");
          Assert.False(string.IsNullOrWhiteSpace(result.Title));
          Assert.NotNull(result.Snippet);
        }
      }

      _ = SearchResultParser.ResolveBingHref(html);
      _ = SearchResultParser.ResolveDuckDuckGoHref(html);
    });
  }
}
