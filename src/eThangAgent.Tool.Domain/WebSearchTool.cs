using System.Globalization;
using System.Text;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>web_search: searches the web through free engines (DuckDuckGo first, then Bing,
///     then Brave) and renders the results for the model. Output begins with an annotation
///     line naming the query, the engine that answered, and the result count; each result
///     is a numbered title, its URL on the next line, and its snippet on the line after.
///     </summary>
public sealed class WebSearchTool(IWebSearchAccess search) : ITool
{
  private const string ToolName = "web_search";

  private readonly IWebSearchAccess _search = search ?? throw new ArgumentNullException(nameof(search));

  public ToolDefinition Definition { get; } = new(
      ToolName,
      "Search the web and return ranked results: title, URL, and snippet for each. " +
      "timeoutSeconds and query are mandatory; optional maxResults (default 10, cap 20) bounds the count. " +
      "Engines are queried in order (duckduckgo, then bing, then brave) and the first that answers wins. " +
      "The FIRST line is always an annotation: [web-search \"<query>\" — <engine>, <n> results]; " +
      "a fallback names the engines it passed over and why: " +
      "[web-search \"<query>\" — bing (duckduckgo: rate-limited (HTTP 202)), <n> results]. " +
      "Each result is one numbered block: '<n>. <title>', then the URL on its own line, then the snippet. " +
      "Errors begin with Error [Code]:.",
      [
          new ToolParameter("query", ToolParameterType.Text,
              "The search query text. Must not be blank."),
          new ToolParameter("maxResults", ToolParameterType.WholeNumber,
              "Optional cap on returned results (default 10, maximum 20).", Minimum: 1),
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber,
              ToolTimeout.ParameterDescription, Minimum: 1),
      ],
      Keywords: ["web search", "internet search", "google", "lookup", "search web", "online"]
      );

  public async Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<WebSearchInput> args = WebSearchInput.Create(input.JsonArguments);
    if (!args.IsSuccess)
    {
      return Err(args.Error);
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Err(budget.Error)
      : await ToolExecution.RunAsync(input.Name, budget.Value.Timeout,
          token => SearchAndRenderAsync(args.Value, token), ct).ConfigureAwait(false);
  }

  private async Task<ToolResult> SearchAndRenderAsync(WebSearchInput args, CancellationToken ct)
  {
    Result<WebSearchResponse> found = await _search.SearchAsync(args.Query, args.MaxResults, ct).ConfigureAwait(false);
    if (!found.IsSuccess)
    {
      return Err(found.Error);
    }

    WebSearchResponse response = found.Value;
    string provider = response.SkippedProviders.Count == 0
        ? response.Provider
        : $"{response.Provider} ({string.Join("; ", response.SkippedProviders)})";
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[web-search \"{args.Query}\" — {provider}, {response.Results.Count} results]");
    if (response.Results.Count == 0)
    {
      _ = sb.Append("\nThe engine returned no results for this query.");
      return new ToolResult(sb.ToString(), false);
    }

    int number = 0;
    foreach (WebSearchResult result in response.Results)
    {
      number++;
      _ = sb.Append(CultureInfo.InvariantCulture, $"\n{number}. {result.Title}\n   {result.Url}");
      if (result.Snippet.Length > 0)
      {
        _ = sb.Append(CultureInfo.InvariantCulture, $"\n   {result.Snippet}");
      }
    }

    return new ToolResult(sb.ToString(), false);
  }

  private static ToolResult Err(DomainError error) => new($"Error [{error.Code}]: {error.Message}", true);
}
