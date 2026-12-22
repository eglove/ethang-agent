using System.Text;

namespace eThangAgent.Web.ACL.Tests;

[Trait("Category", "Process")]
public sealed class HttpRequestAccessTests : IDisposable
{
  private readonly List<TestServer> _servers = [];

  private TestServer Start(TestServer server)
  {
    _servers.Add(server);
    return server;
  }

  public void Dispose()
  {
    foreach (TestServer s in _servers)
    {
      s.Dispose();
    }

    _servers.Clear();
    GC.SuppressFinalize(this);
  }

  [Fact]
  public async Task Post_EchoesMethodHeaderAndBody()
  {
    TestServer server = Start(new TestServer(Echo));

    using HttpRequestAccess access = new();
    HttpRequestSpec spec = new(
        "POST",
        new Uri(server.BaseUrl, "/api"),
        new Dictionary<string, string> { ["x-token"] = "t" },
        "payload");
    Result<HttpResponse> result = await access.SendAsync(spec, TestContext.Current.CancellationToken).ConfigureAwait(true);

    Assert.True(result.IsSuccess);
    Assert.Equal(201, result.Value.StatusCode);
    Assert.Equal("POST|t|payload", result.Value.Body);
    Assert.Equal("yes", result.Value.Headers["x-echo"]);
    Assert.Equal("text/plain", result.Value.ContentType);
  }

  [Fact]
  public async Task BinaryContentType_IsTypedError()
  {
    TestServer server = Start(TestServer.Serving("image/png", "raw"));
    using HttpRequestAccess access = new();
    Result<HttpResponse> result = await access.SendAsync(
        new HttpRequestSpec("GET", new Uri(server.BaseUrl, "/img.png"), new Dictionary<string, string>(), null),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(result.IsSuccess);
    Assert.Equal("UnsupportedMediaType", result.Error?.Code);
  }

  [Fact]
  public async Task UnknownHost_IsTypedTransportError()
  {
    using HttpRequestAccess access = new();
    Result<HttpResponse> result = await access.SendAsync(
        new HttpRequestSpec("GET", new Uri("http://eThangInvalidHost.invalid/"), new Dictionary<string, string>(), null),
        TestContext.Current.CancellationToken).ConfigureAwait(true);
    Assert.False(result.IsSuccess);
    Assert.Equal("FetchFailed", result.Error?.Code);
  }

  private static void Echo(HttpListenerContext ctx)
  {
    using StreamReader reader = new(ctx.Request.InputStream, Encoding.UTF8);
    string body = reader.ReadToEnd();
    string payload = $"{ctx.Request.HttpMethod}|{ctx.Request.Headers["x-token"]}|{body}";
    byte[] bytes = Encoding.UTF8.GetBytes(payload);
    ctx.Response.StatusCode = 201;
    ctx.Response.ContentType = "text/plain";
    ctx.Response.Headers["x-echo"] = "yes";
    ctx.Response.ContentLength64 = bytes.Length;
    ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
  }
}
