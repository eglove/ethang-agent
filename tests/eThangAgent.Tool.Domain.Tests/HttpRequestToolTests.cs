using eThangAgent.SharedKernel;

namespace eThangAgent.ToolDomain.Tests;

public class HttpRequestToolTests
{
  private static readonly Uri Target = new("https://example.com/api");

  private static Task<ToolResult> Call(HttpRequestTool tool, string args) =>
      tool.ExecuteAsync(new RawToolInput("http_request", args), ct: TestContext.Current.CancellationToken);

  private static FakeHttpRequestAccess Serving(
      int status = 200, string reason = "OK", string contentType = "application/json",
      string body = /*lang=json,strict*/ "{\"ok\":true}", IReadOnlyDictionary<string, string>? headers = null) =>
      new(Result.Success(new HttpResponse(
          Target, status, reason, contentType,
          headers ?? new Dictionary<string, string> { ["content-type"] = contentType },
          body, body.Length)));

  private const string Args = /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"method\":\"GET\",\"url\":\"https://example.com/api\"}";

  [Fact]
  public async Task MissingMethod_ReturnsError()
  {
    ToolResult result = await Call(new HttpRequestTool(new FakeHttpRequestAccess()),
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"url\":\"https://example.com/api\"}");
    Assert.True(result.IsError);
    Assert.Contains("method", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task MissingUrl_ReturnsError()
  {
    ToolResult result = await Call(new HttpRequestTool(new FakeHttpRequestAccess()),
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"method\":\"GET\"}");
    Assert.True(result.IsError);
    Assert.Contains("url", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownMethod_Rejected()
  {
    ToolResult result = await Call(new HttpRequestTool(new FakeHttpRequestAccess()),
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"method\":\"TRACE\",\"url\":\"https://example.com/api\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidParameterValue]", result.Content, StringComparison.Ordinal);
    Assert.Contains("TRACE", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RelativeUrl_RejectedAtToolSurface()
  {
    ToolResult result = await Call(new HttpRequestTool(new FakeHttpRequestAccess()),
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"method\":\"GET\",\"url\":\"api/items\"}");
    Assert.True(result.IsError);
    Assert.Contains("Error [InvalidParameterValue]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task UnknownParameter_Rejected()
  {
    ToolResult result = await Call(new HttpRequestTool(new FakeHttpRequestAccess()),
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"method\":\"GET\",\"url\":\"https://example.com/api\",\"retries\":3}");
    Assert.True(result.IsError);
    Assert.Contains("Unknown parameter", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task Success_RendersAnnotationHeadersAndBody()
  {
    FakeHttpRequestAccess fake = Serving(headers: new Dictionary<string, string>
    {
      ["x-request-id"] = "abc",
      ["content-type"] = "application/json",
    });
    ToolResult result = await Call(new HttpRequestTool(fake), Args);
    Assert.False(result.IsError);
    const string body = /*lang=json,strict*/ "{\"ok\":true}";
    Assert.Equal(
        "[http_request GET https://example.com/api — 200 OK, application/json, 11 B]\n" +
        "response headers:\n" +
        "content-type: application/json\n" +
        "x-request-id: abc\n" +
        "body:\n" +
        body,
        result.Content);
  }

  [Fact]
  public async Task EmptyBody_OmitsBodySection()
  {
    FakeHttpRequestAccess fake = Serving(contentType: "application/json", body: string.Empty);
    ToolResult result = await Call(new HttpRequestTool(fake), Args);
    Assert.False(result.IsError);
    Assert.DoesNotContain("body:", result.Content, StringComparison.Ordinal);
    Assert.StartsWith("[http_request GET https://example.com/api — 200 OK, application/json, 0 B]", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task TransportError_SurfacesVerbatim()
  {
    FakeHttpRequestAccess fake = new(Result.Failure<HttpResponse>(
        new DomainError("FetchFailed", "no such host: nosuchhost.invalid")));
    ToolResult result = await Call(new HttpRequestTool(fake), Args);
    Assert.True(result.IsError);
    Assert.Contains("Error [FetchFailed]: no such host", result.Content, StringComparison.Ordinal);
  }

  [Fact]
  public async Task RequestSpec_CarriesMethodHeadersAndBody()
  {
    FakeHttpRequestAccess fake = Serving();
    ToolResult result = await Call(new HttpRequestTool(fake),
        /*lang=json,strict*/ "{\"timeoutSeconds\":60,\"method\":\"POST\",\"url\":\"https://example.com/api\",\"headers\":{\"x-token\":\"t\"},\"body\":\"payload\"}");
    Assert.False(result.IsError);
    Assert.Equal("POST", fake.Sent!.Method);
    Assert.Equal("payload", fake.Sent.Body);
    Assert.Equal("t", fake.Sent.Headers["x-token"]);
  }

  [Fact]
  public async Task MissingTimeout_RejectedAtDispatch()
  {
    ToolResult result = await Call(new HttpRequestTool(new FakeHttpRequestAccess()),
        /*lang=json,strict*/ "{\"method\":\"GET\",\"url\":\"https://example.com/api\"}");
    Assert.True(result.IsError);
    Assert.Contains("timeoutSeconds", result.Content, StringComparison.Ordinal);
  }

  private sealed class FakeHttpRequestAccess(Result<HttpResponse>? outcome = null) : IHttpRequestAccess
  {
    private readonly Result<HttpResponse> _outcome = outcome
        ?? Result.Failure<HttpResponse>(new DomainError("Unused", "no outcome configured"));

    public HttpRequestSpec? Sent { get; private set; }

    public Task<Result<HttpResponse>> SendAsync(HttpRequestSpec spec, CancellationToken ct = default)
    {
      Sent = spec;
      return Task.FromResult(_outcome);
    }
  }
}
