namespace eThangAgent.ToolDomain;

/// <summary>One HTTP response: the final URL after redirects, status, reason phrase,
///     content type, response headers, decoded body text, and the transferred byte count.</summary>
public sealed record HttpResponse(
    Uri Url,
    int StatusCode,
    string ReasonPhrase,
    string ContentType,
    IReadOnlyDictionary<string, string> Headers,
    string Body,
    long ByteCount);
