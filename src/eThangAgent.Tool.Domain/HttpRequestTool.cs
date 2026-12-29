using System.Globalization;
using System.Text;
using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain;

/// <summary>Send one HTTP(S) request with an explicit method, headers, and optional body.
///     The response is rendered as an annotation line, the response headers, and the body
///     text; binary bodies are refused by the seam.</summary>
public sealed class HttpRequestTool(IHttpRequestAccess http) : ITool
{
  private readonly IHttpRequestAccess _http = http ?? throw new ArgumentNullException(nameof(http));

  public ToolDefinition Definition { get; } = new(
      "http_request",
      "Send one HTTP(S) request with an explicit method, headers, and optional body. timeoutSeconds, method, and url " +
      "are mandatory; headers and body are optional. method is one of GET, POST, PUT, PATCH, DELETE, HEAD (uppercase); " +
      "url must be absolute http/https; headers is an object mapping header names to string values; body is UTF-8 text. " +
      "Redirects are followed and the annotation reports the final URL. Output begins with an annotation line " +
      "[http_request METHOD final-url — status reason, content-type, size], followed by a 'response headers:' section " +
      "(one 'name: value' line per header, sorted by name) and, when the body is non-empty, a 'body:' line and the body " +
      "text verbatim. Binary response bodies are refused with Error [UnsupportedMediaType]. Errors begin with " +
      "Error [Code]:. Error codes: InvalidParameterType, InvalidParameterValue, MissingParameter, UnknownParameter, " +
      "FetchFailed (transport failure), BodyTooLarge, UnsupportedMediaType.",
      [
          new ToolParameter(ToolTimeout.ParameterName, ToolParameterType.WholeNumber, ToolTimeout.ParameterDescription, Minimum: 1),
          new ToolParameter("method", ToolParameterType.Text,
              "Required. One of: GET, POST, PUT, PATCH, DELETE, HEAD (uppercase)."),
          new ToolParameter("url", ToolParameterType.Text,
              "Required. Absolute http/https URL."),
          new ToolParameter("headers", ToolParameterType.ObjectValue,
              "Optional. An object mapping header names to string values."),
          new ToolParameter("body", ToolParameterType.Text,
              "Optional. Request body text (UTF-8)."),
      ],
      [ToolTimeout.ParameterName, "method", "url"],
      Keywords: ["http", "api call", "post", "put", "rest", "request url"]
      );

  public Task<ToolResult> ExecuteAsync(RawToolInput input, CancellationToken ct = default)
  {
    ArgumentNullException.ThrowIfNull(input);
    Result<HttpRequestToolInput> parsed = HttpRequestToolInput.Create(input.JsonArguments);
    if (!parsed.IsSuccess)
    {
      return Task.FromResult(Err(parsed.Error));
    }

    Result<ToolCallEnvelope> budget = ToolCallEnvelopeParser.Parse(input.Name, input.JsonArguments);
    return !budget.IsSuccess
      ? Task.FromResult(Err(budget.Error))
      : ToolExecution.RunAsync(input.Name, budget.Value.Timeout, token => SendAsync(parsed.Value, token), ct);
  }

  private async Task<ToolResult> SendAsync(HttpRequestToolInput args, CancellationToken ct)
  {
    HttpRequestSpec spec = new(args.Method, args.Url, args.Headers, args.Body);
    Result<HttpResponse> response = await _http.SendAsync(spec, ct).ConfigureAwait(false);
    if (!response.IsSuccess)
    {
      return Err(response.Error);
    }

    HttpResponse r = response.Value;
    StringBuilder sb = new();
    _ = sb.Append(CultureInfo.InvariantCulture,
        $"[http_request {args.Method} {r.Url} — {r.StatusCode} {r.ReasonPhrase}, {r.ContentType}, {Size(r.ByteCount)}]");
    AppendHeaders(sb, r.Headers);
    if (r.Body.Length > 0)
    {
      _ = sb.Append("\nbody:\n").Append(r.Body);
    }

    return new ToolResult(sb.ToString(), false);
  }

  private static void AppendHeaders(StringBuilder sb, IReadOnlyDictionary<string, string> headers)
  {
    if (headers.Count == 0)
    {
      return;
    }

    _ = sb.Append("\nresponse headers:");
    foreach (KeyValuePair<string, string> header in headers
        .OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
        .ThenBy(h => h.Value, StringComparer.Ordinal))
    {
      _ = sb.Append('\n').Append(header.Key).Append(": ").Append(header.Value);
    }
  }

  private static string Size(long bytes) => bytes switch
  {
    < 1024 => $"{bytes.ToString(CultureInfo.InvariantCulture)} B",
    < 1024 * 1024 => $"{(double)bytes / 1024:0.#} KB",
    _ => $"{(double)bytes / (1024 * 1024):0.#} MB",
  };

  private static ToolResult Err(DomainError error) => new(
      $"Error [{error.Code}]: {error.Message}", true);
}
