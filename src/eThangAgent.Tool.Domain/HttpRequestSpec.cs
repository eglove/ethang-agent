namespace eThangAgent.ToolDomain;

/// <summary>One outgoing HTTP request: method, absolute URL, headers, and optional body text.
///     The method is one of the uppercase verbs the tool admits; the URL is absolute http/https.</summary>
public sealed record HttpRequestSpec(
    string Method,
    Uri Url,
    IReadOnlyDictionary<string, string> Headers,
    string? Body);
